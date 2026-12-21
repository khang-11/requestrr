using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Requestrr.WebApi.RequestrrBot.Ebooks;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks
{
    /// <summary>
    /// Ebooks, backed by Prowlarr directly, with Calibre-Web as the library oracle.
    ///
    ///   search  : GET  /api/v1/search?query=…&type=search&categories=7000&categories=7020
    ///   grab    : POST /api/v1/search  (the release object we got back, verbatim)
    ///   library : GET  {calibre}/opds/search/{query}   (HTTP Basic, Atom feed)
    ///
    /// Prowlarr is not a catalogue the way AudioBookRequest is — it has no notion of
    /// "this book", only of releases — so the results *are* releases and the user
    /// picks one. Its grab endpoint takes a release guid from a short-lived in-memory
    /// cache (Prowlarr keeps releases for ~30 min), which is why the last search is
    /// cached here: the pick arrives seconds later.
    ///
    /// Notifications are library-driven on purpose: the torrent finishing only means
    /// the file reached Calibre-Web's ingest folder, and the import (or the metadata
    /// fetch) can still fail. The promise in Discord is "it's in your library", so
    /// that is what gets checked — an OPDS search for the query the user typed,
    /// whose title is compared token-wise because Calibre-Web's title comes from
    /// metadata, not from the release name.
    /// </summary>
    public class ProwlarrEbookClient : IEbookSearcher, IEbookRequester
    {
        /// <summary>Calibre's book categories in Prowlarr (7000 books, 7020 ebooks, 7030 comics).</summary>
        private static readonly int[] EbookCategories = { 7000, 7020 };

        private static readonly TimeSpan GrabCacheLifetime = TimeSpan.FromMinutes(30);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<ProwlarrEbookClient> _logger;
        private readonly ProwlarrEbookSettingsProvider _settingsProvider;

        /// <summary>release guid -> (the exact release json Prowlarr sent, the query it answered, when)</summary>
        private readonly ConcurrentDictionary<string, (JObject Release, string Query, DateTime CachedAt)> _grabCache =
            new ConcurrentDictionary<string, (JObject, string, DateTime)>();

        public ProwlarrEbookClient(
            IHttpClientFactory httpClientFactory,
            ILogger<ProwlarrEbookClient> logger,
            ProwlarrEbookSettingsProvider settingsProvider)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _settingsProvider = settingsProvider;
        }

        public async Task<IReadOnlyList<Ebook>> SearchEbooksAsync(EbookRequest request, string query)
        {
            var settings = _settingsProvider.Provider();
            var normalizedQuery = Ebook.NormalizeQuery(query);

            var inLibrary = await SearchLibraryAsync(new[] { normalizedQuery }, CancellationToken.None);

            var results = await SearchReleasesAsync(settings, query);

            return results
                .Select(release => ToEbook(release, query))
                .Select(ebook =>
                {
                    ebook.Available = inLibrary.ContainsKey(normalizedQuery);
                    return ebook;
                })
                .ToList();
        }

        public async Task<Ebook> GetEbookAsync(EbookRequest request, string id)
        {
            PruneCache();

            if (!_grabCache.TryGetValue(id, out var cached))
                return null;

            return ToEbook(cached.Release, cached.Query);
        }

        public async Task<bool> RequestEbookAsync(EbookRequest request, Ebook ebook)
        {
            var settings = _settingsProvider.Provider();

            PruneCache();

            if (ebook == null || !_grabCache.TryGetValue(ebook.Id, out var cached))
            {
                _logger.LogWarning($"Release {ebook?.Id} is no longer in the grab cache; ask for a new search.");
                return false;
            }

            using var client = CreateProwlarrClient(settings);
            using var content = new StringContent(cached.Release.ToString(), Encoding.UTF8, "application/json");

            using var response = await client.PostAsync(BuildProwlarrUri(settings, "api/v1/search"), content);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"Prowlarr refused the grab for {ebook.Title}: {(int)response.StatusCode} {body}");
                return false;
            }

            _logger.LogInformation($"Grabbed ebook release {ebook.Title} ({ebook.Seeders} seeders) for user {request?.User?.Username}");
            return true;
        }

        public async Task<Dictionary<string, string>> SearchLibraryAsync(IReadOnlyCollection<string> queries, CancellationToken token, int libraryId = 0)
        {
            var found = new Dictionary<string, string>();

            if (queries == null || !queries.Any())
                return found;

            var settings = _settingsProvider.Provider();

            if (string.IsNullOrWhiteSpace(settings.CalibreWebHostname))
                return found;

            using var client = CreateCalibreWebClient(settings);

            foreach (var query in queries.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                if (token.IsCancellationRequested)
                    return found;

                try
                {
                    var title = await SearchLibraryAsync(client, settings, query, token);

                    if (!string.IsNullOrWhiteSpace(title))
                        found[query] = title;
                }
                catch (Exception exception)
                {
                    // A broken library look-up must never kill the notification loop
                    // or the search: the next tick tries again.
                    _logger.LogWarning(exception, $"Calibre-Web library look-up failed for \"{query}\": {exception.Message}");
                }
            }

            return found;
        }

        private async Task<string> SearchLibraryAsync(HttpClient client, ProwlarrEbookSettings settings, string query, CancellationToken token)
        {
            var path = $"opds/search/{Uri.EscapeDataString(query)}";

            using var request = new HttpRequestMessage(HttpMethod.Get, BuildCalibreWebUri(settings, path));
            var credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.CalibreWebUsername}:{settings.CalibreWebPassword}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

            using var response = await client.SendAsync(request, token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"Calibre-Web OPDS answered {(int)response.StatusCode} for \"{query}\"");
                return null;
            }

            var xml = await response.Content.ReadAsStringAsync();
            var document = XDocument.Parse(xml);
            XNamespace atom = "http://www.w3.org/2005/Atom";

            foreach (var entry in document.Descendants(atom + "entry"))
            {
                var title = entry.Element(atom + "title")?.Value;

                if (!string.IsNullOrWhiteSpace(title) && TitleMatchesQuery(title, query))
                    return title;
            }

            return null;
        }

        /// <summary>
        /// Every word the user asked for has to appear in the library title. Calibre
        /// (via its metadata fetch) usually enriches the title — "The Hunger Games" ->
        /// "The Hunger Games (Hunger Games, #1)" — so an exact comparison would never
        /// fire, while a subset check still rejects a different book.
        /// </summary>
        private static bool TitleMatchesQuery(string title, string query)
        {
            var titleTokens = Ebook.NormalizeQuery(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var queryTokens = Ebook.NormalizeQuery(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);

            if (!queryTokens.Any())
                return false;

            var titleSet = new HashSet<string>(titleTokens, StringComparer.OrdinalIgnoreCase);

            return queryTokens.All(token => titleSet.Contains(token) || titleTokens.Any(x => x.Length > 3 && x.Contains(token, StringComparison.OrdinalIgnoreCase)));
        }

        private async Task<List<JObject>> SearchReleasesAsync(ProwlarrEbookSettings settings, string query)
        {
            var queryParameters = new List<string>
            {
                $"query={Uri.EscapeDataString(query)}",
                "type=search",
                "limit=100"
            };

            queryParameters.AddRange(EbookCategories.Select(category => $"categories={category}"));

            using var client = CreateProwlarrClient(settings);
            using var response = await client.GetAsync(BuildProwlarrUri(settings, $"api/v1/search?{string.Join("&", queryParameters)}"));
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"Prowlarr search for \"{query}\" failed: {(int)response.StatusCode} {body}");
                return new List<JObject>();
            }

            var releases = JArray.Parse(body);

            return releases
                .OfType<JObject>()
                .Where(release => release["guid"] != null)
                .OrderByDescending(release => (int?)release["seeders"] ?? 0)
                .Take(settings.MaxResults > 0 ? settings.MaxResults : 5)
                .ToList();
        }

        private Ebook ToEbook(JObject release, string query)
        {
            // A Torznab guid is a full download URL, and Discord caps select-option
            // values at 100 characters, so the picker carries a short digest and the
            // release itself stays in the cache.
            var ebook = new Ebook
            {
                Id = ShortId(release.Value<string>("guid")),
                Title = release.Value<string>("title"),
                Indexer = release.Value<string>("indexer"),
                SizeBytes = release.Value<long?>("size") ?? 0,
                Seeders = release.Value<int?>("seeders") ?? 0,
                Leechers = release.Value<int?>("leechers") ?? 0,
                Published = release.Value<string>("publishDate"),
                Query = Ebook.NormalizeQuery(query)
            };

            if (_grabCache.Count > 200)
                PruneCache(force: true);

            _grabCache[ebook.Id] = (release, ebook.Query, DateTime.UtcNow);

            return ebook;
        }

        /// <summary>Stable 12-character digest of a release guid (picker value).</summary>
        private static string ShortId(string guid)
        {
            using var sha1 = System.Security.Cryptography.SHA1.Create();
            var hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(guid ?? string.Empty));

            return Convert.ToHexString(hash).Substring(0, 12).ToLowerInvariant();
        }


        private void PruneCache(bool force = false)
        {
            var cutoff = DateTime.UtcNow - GrabCacheLifetime;

            foreach (var entry in _grabCache.Where(x => x.Value.CachedAt < cutoff).ToList())
                _grabCache.TryRemove(entry.Key, out _);
        }

        private HttpClient CreateProwlarrClient(ProwlarrEbookSettings settings)
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(120);
            client.DefaultRequestHeaders.Add("X-Api-Key", settings.ApiKey ?? string.Empty);

            return client;
        }

        private HttpClient CreateCalibreWebClient(ProwlarrEbookSettings settings)
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(20);

            return client;
        }

        private static Uri BuildProwlarrUri(ProwlarrEbookSettings settings, string path)
        {
            return BuildUri(settings.UseSSL, settings.Hostname, settings.Port, settings.BaseUrl, path);
        }

        private static Uri BuildCalibreWebUri(ProwlarrEbookSettings settings, string path)
        {
            return BuildUri(settings.CalibreWebUseSSL, settings.CalibreWebHostname, settings.CalibreWebPort, settings.CalibreWebBaseUrl, path);
        }

        private static Uri BuildUri(bool useSsl, string hostname, int port, string baseUrl, string path)
        {
            var scheme = useSsl ? "https" : "http";
            var prefix = string.IsNullOrWhiteSpace(baseUrl) || baseUrl == "/" ? string.Empty : $"/{baseUrl.Trim('/')}";

            return new Uri($"{scheme}://{hostname}:{port}{prefix}/{path}");
        }
    }
}
