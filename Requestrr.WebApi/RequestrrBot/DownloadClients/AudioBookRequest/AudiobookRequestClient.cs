using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.Audiobooks;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.DownloadClients.AudioBookRequest
{
    /// <summary>
    /// AudioBookRequest (https://github.com/markbeep/AudioBookRequest) client.
    ///
    /// AudioBookRequest is the audiobook analogue of Overseerr: it owns the
    /// catalogue search (Audible), the request list, and the download wiring
    /// (Prowlarr -> Jackett/AudioBookBay/MyAnonaMouse -> Transmission), and it
    /// flags books that are already in Audiobookshelf. So Requestrr only needs
    /// three of its endpoints:
    ///
    ///   GET  /api/search?q=..&amp;num_results=5   -> [{ book, requests, username }]
    ///   POST /api/requests/{asin}            -> create the request
    ///   GET  /api/requests                   -> wishlist, with book.fulfilled
    ///
    /// This is ~150 lines instead of Lidarr's 790-line DTO surface.
    /// </summary>
    public class AudiobookRequestClient : IAudiobookSearcher, IAudiobookRequester
    {
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<AudiobookRequestClient> _logger;
        private readonly AudiobookRequestSettingsProvider _settingsProvider;

        // GET /api/search is the only catalogue lookup ABR exposes, so remember the
        // last results to serve the follow-up "get by asin" calls the workflows make.
        private readonly ConcurrentDictionary<string, Audiobook> _lastSeen = new ConcurrentDictionary<string, Audiobook>();

        public AudiobookRequestClient(
            IHttpClientFactory httpClientFactory,
            ILogger<AudiobookRequestClient> logger,
            AudiobookRequestSettingsProvider settingsProvider)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _settingsProvider = settingsProvider;
        }

        public async Task<IReadOnlyList<Audiobook>> SearchAudiobooksAsync(AudiobookRequest request, string query)
        {
            var settings = _settingsProvider.Provider();
            var url = $"{GetBaseUrl(settings)}/api/search?q={Uri.EscapeDataString(query)}&num_results={settings.MaxResults}";

            using var response = await GetAsync(settings, url);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError($"AudioBookRequest search failed with status {response.StatusCode} for query \"{query}\"");
                return Array.Empty<Audiobook>();
            }

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var audiobooks = new List<Audiobook>();

            foreach (var entry in document.RootElement.EnumerateArray())
            {
                var audiobook = MapAudiobook(entry);
                if (audiobook == null || string.IsNullOrWhiteSpace(audiobook.Asin))
                    continue;

                _lastSeen[audiobook.Asin] = audiobook;
                audiobooks.Add(audiobook);
            }

            return RankByRelevance(audiobooks, query);
        }

        public async Task<Audiobook> GetAudiobookAsync(AudiobookRequest request, string asin)
        {
            // Ask AudioBookRequest first: _lastSeen holds whatever the catalogue
            // search saw, so its download_state/download_progress are stale the
            // moment a download starts (that is why progress never showed).
            Audiobook requested = null;
            try
            {
                requested = (await GetRequestsAsync(_settingsProvider.Provider()))
                    .FirstOrDefault(x => x.Asin == asin);
            }
            catch (Exception e)
            {
                // /api/requests can be busy (ABR's library sync holds the SQLite
                // write lock); never fail a user interaction over it.
                _logger.LogWarning($"Could not read live state for {asin}: {e.Message}");
            }
            if (requested != null)
            {
                _lastSeen[asin] = requested;
                return requested;
            }

            if (_lastSeen.TryGetValue(asin, out var cached))
                return cached;

            // Fall back to the wishlist: a requested-but-not-downloaded book is there,
            // and this is where the notification engine's asins come from anyway.
            var available = await SearchAvailableAudiobooksAsync(new HashSet<string> { asin }, CancellationToken.None);
            if (available.TryGetValue(asin, out var found))
                return found;

            var all = await GetRequestsAsync(_settingsProvider.Provider());
            return all.FirstOrDefault(x => x.Asin == asin) ?? new Audiobook { Asin = asin, Title = asin };
        }

        public async Task<Dictionary<string, Audiobook>> SearchAvailableAudiobooksAsync(HashSet<string> asins, CancellationToken token)
        {
            var settings = _settingsProvider.Provider();
            var available = new Dictionary<string, Audiobook>();

            foreach (var audiobook in await GetRequestsAsync(settings))
            {
                if (token.IsCancellationRequested)
                    break;

                if (audiobook.Available && asins.Contains(audiobook.Asin))
                    available[audiobook.Asin] = audiobook;
            }

            return available;
        }

        public async Task<AudiobookRequestResult> RequestAudiobookAsync(AudiobookRequest request, Audiobook audiobook)
        {
            var settings = _settingsProvider.Provider();
            var url = $"{GetBaseUrl(settings)}/api/requests/{Uri.EscapeDataString(audiobook.Asin)}";

            using var response = await PostAsync(settings, url);

            if (response.StatusCode == HttpStatusCode.Forbidden || response.StatusCode == HttpStatusCode.Unauthorized)
            {
                _logger.LogWarning($"AudioBookRequest refused the request for {audiobook.Asin} ({response.StatusCode}) - check the API key's user role");
                return new AudiobookRequestResult { WasDenied = true };
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError($"AudioBookRequest request for {audiobook.Asin} failed with status {response.StatusCode}");
                return new AudiobookRequestResult { WasDenied = true };
            }

            audiobook.Requested = true;
            return new AudiobookRequestResult { WasDenied = false };
        }

        public async Task<IReadOnlyList<AudiobookSource>> GetSourcesAsync(Audiobook audiobook)
        {
            var settings = _settingsProvider.Provider();
            var url = $"{GetBaseUrl(settings)}/api/requests/{Uri.EscapeDataString(audiobook.Asin)}/sources";

            // The first call for an uncached book answers state=querying while ABR
            // runs the Prowlarr query. A cold AudioBookBay search goes through
            // Jackett, which paces requests at 6.1s and fetches two pages before
            // scraping the trackers - measured at ~24s and up to ~90s with seeder scraping - so give it ~120s before
            // falling back to the plain request card.
            for (var attempt = 0; attempt < 48; attempt++)
            {
                using var response = await GetAsync(settings, url);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning($"AudioBookRequest sources for {audiobook.Asin} returned {response.StatusCode}");
                    return Array.Empty<AudiobookSource>();
                }

                using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var state = GetString(document.RootElement, "state");

                if (state == "ok" && document.RootElement.TryGetProperty("sources", out var sources) && sources.ValueKind == JsonValueKind.Array)
                {
                    return sources.EnumerateArray()
                        .Select(MapSource)
                        .Where(x => x != null)
                        .OrderByDescending(x => x.Seeders)
                        .ToList();
                }

                if (state == "uncached")
                    return Array.Empty<AudiobookSource>();

                await Task.Delay(TimeSpan.FromSeconds(2.5));
            }

            return Array.Empty<AudiobookSource>();
        }

        public async Task<bool> RequestSourceAsync(Audiobook audiobook, AudiobookSource source)
        {
            var settings = _settingsProvider.Provider();
            var baseUrl = GetBaseUrl(settings);
            var asin = Uri.EscapeDataString(audiobook.Asin);

            // Ensure the request exists so the book is tracked, then grab the release
            // the user picked (ABR's auto-download should be off when the bot is used).
            using (var create = await PostAsync(settings, $"{baseUrl}/api/requests/{asin}"))
            {
                if (!create.IsSuccessStatusCode && (int)create.StatusCode != 409)
                    _logger.LogWarning($"AudioBookRequest request for {audiobook.Asin} returned {create.StatusCode}");
            }

            var payload = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                { "guid", source.Guid },
                { "indexer_id", source.IndexerId },
            });

            using var response = await PostJsonAsync(settings, $"{baseUrl}/api/requests/{asin}/download", payload);

            if (response.IsSuccessStatusCode)
            {
                audiobook.Requested = true;
                return true;
            }

            _logger.LogError($"AudioBookRequest refused source {source.Title} for {audiobook.Asin}: {response.StatusCode}");
            return false;
        }

        /// <summary>
        /// Audible orders by its own relevance, which happily puts prequels and
        /// spin-offs above the thing you asked for ("the hunger games" ->
        /// "Sunrise on the Reaping"). Push books whose title/author actually
        /// contain the query terms to the top, keeping Audible's order as the
        /// tie-breaker.
        /// </summary>
        private static IReadOnlyList<Audiobook> RankByRelevance(IReadOnlyList<Audiobook> books, string query)
        {
            var terms = System.Text.RegularExpressions.Regex
                .Split(query.ToLowerInvariant(), "[^a-z0-9]+")
                .Where(t => t.Length > 1)
                .Distinct()
                .ToArray();

            if (terms.Length == 0 || books.Count < 2)
                return books;

            double Score(Audiobook book)
            {
                var title = (book.Title ?? string.Empty).ToLowerInvariant();
                var author = (book.Author ?? string.Empty).ToLowerInvariant();
                var titleHits = terms.Count(t => title.Contains(t));
                var authorHits = terms.Count(t => author.Contains(t));
                var phrase = title.Contains(string.Join(" ", terms)) ? 2 : 0;

                return titleHits * 2 + authorHits + phrase;
            }

            return books
                .Select((book, index) => new { book, score = Score(book), index })
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.index)
                .Select(x => x.book)
                .ToList();
        }

        private static AudiobookSource MapSource(JsonElement entry)
        {
            if (entry.ValueKind != JsonValueKind.Object)
                return null;

            return new AudiobookSource
            {
                Guid = GetString(entry, "guid"),
                IndexerId = GetInt(entry, "indexer_id"),
                Indexer = GetString(entry, "indexer"),
                Title = GetString(entry, "title"),
                SizeBytes = (long)(GetDouble(entry, "size") ?? 0),
                Seeders = GetInt(entry, "seeders"),
                Leechers = GetInt(entry, "leechers"),
                Published = GetString(entry, "publish_date"),
            };
        }

        private Task<HttpResponseMessage> PostJsonAsync(AudiobookRequestSettings settings, string url, string json)
        {
            return CreateClient(settings).PostAsync(url, new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        }

        private async Task<List<Audiobook>> GetRequestsAsync(AudiobookRequestSettings settings)
        {
            using var response = await GetAsync(settings, $"{GetBaseUrl(settings)}/api/requests");
            if (!response.IsSuccessStatusCode)
                return new List<Audiobook>();

            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return document.RootElement.EnumerateArray()
                .Select(MapAudiobook)
                .Where(x => x != null)
                .ToList();
        }

        private static Audiobook MapAudiobook(JsonElement entry)
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("book", out var book))
                return null;

            var audiobook = new Audiobook
            {
                Asin = GetString(book, "asin"),
                Title = GetString(book, "title"),
                Overview = null,
                CoverUrl = GetString(book, "cover_image"),
                ReleaseDate = GetString(book, "release_date"),
                Author = string.Join(", ", GetStrings(book, "authors")),
                Narrator = string.Join(", ", GetStrings(book, "narrators")),
                // `fulfilled` is set by AudioBookRequest only once Audiobookshelf
                // reports the book in the library, so it is a real "it's here" flag.
                Available = GetBool(book, "fulfilled") || GetBool(book, "downloaded"),
                RuntimeMinutes = GetInt(book, "runtime_length_min"),
                DownloadState = GetString(book, "download_state"),
                DownloadProgress = GetDouble(book, "download_progress"),
            };

            var subtitle = GetString(book, "subtitle");
            if (!string.IsNullOrWhiteSpace(subtitle))
                audiobook.Title = $"{audiobook.Title}: {subtitle}";

            if (entry.TryGetProperty("requests", out var requests) && requests.ValueKind == JsonValueKind.Array)
            {
                audiobook.Requested = requests.GetArrayLength() > 0;
                if (audiobook.Requested && requests[0].TryGetProperty("user_username", out var username))
                    audiobook.Overview = null;
            }

            return audiobook;
        }

        private HttpClient CreateClient(AudiobookRequestSettings settings)
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
            return client;
        }

        private Task<HttpResponseMessage> GetAsync(AudiobookRequestSettings settings, string url)
        {
            return CreateClient(settings).GetAsync(url);
        }

        private Task<HttpResponseMessage> PostAsync(AudiobookRequestSettings settings, string url)
        {
            return CreateClient(settings).PostAsync(url, new StringContent(string.Empty));
        }

        private static string GetBaseUrl(AudiobookRequestSettings settings)
        {
            var baseUrl = settings.BaseUrl?.TrimEnd('/') ?? string.Empty;
            return $"{(settings.UseSSL ? "https" : "http")}://{settings.Hostname}:{settings.Port}{baseUrl}";
        }

        private static string GetString(JsonElement element, string name)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
                return value.GetString();
            return null;
        }

        private static IEnumerable<string> GetStrings(JsonElement element, string name)
        {
            if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array)
                return value.EnumerateArray()
                    .Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString());
            return Array.Empty<string>();
        }

        private static bool GetBool(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        }

        private static double? GetDouble(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetDouble()
                : null;
        }

        private static int GetInt(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
                ? value.GetInt32()
                : 0;
        }
    }
}
