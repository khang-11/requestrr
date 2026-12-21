using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Requestrr.WebApi.RequestrrBot.Ebooks;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.DownloadClients.BookOrbitEbooks
{
    /// <summary>
    /// Ebooks, backed by BookOrbit (https://github.com/bookorbit/bookorbit).
    ///
    ///   search   : GET  /api/v1/metadata-fetch/stream?title=…&amp;mediaKind=ebook
    ///              (Server-Sent Events: one candidate metadata record per event)
    ///   library  : GET  /api/v1/search?q=…            (is it on the shelf already?)
    ///   request  : POST /api/v1/book-requests         (BookOrbit searches its sources —
    ///              the Z-Library plugin among them — and grabs the best release)
    ///
    /// Why BookOrbit and not Prowlarr: Z-Library serves files directly, so it cannot
    /// be a Prowlarr indexer, and BookOrbit is what hosts it. The bot therefore asks a
    /// *catalogue-backed* request service instead of picking a release itself: the
    /// candidates the user chooses from are books (title, author, year — from the
    /// metadata providers), and BookOrbit decides which release is that book. That
    /// also means the arrival promise is answered by the library, not by a torrent
    /// finishing: `GET /api/v1/search` finds the book once BookOrbit has imported it.
    ///
    /// Auth is an API key (bok_…, header `X-Api-Key`) minted by the bookorbit-init
    /// Job with exactly `book_request_access` and `book_request_auto_approve`: the
    /// second one is what makes a request go straight to searching instead of
    /// waiting for somebody to approve it in the app.
    /// </summary>
    public class BookOrbitEbookClient : IEbookSearcher, IEbookRequester, IEbookProgressSource, IEbookReleasePicker, IEbookRequestReview, IEbookLibraryCatalog
    {
        /// <summary>How long a book picker selection can be redeemed for.</summary>
        private static readonly TimeSpan CandidateCacheLifetime = TimeSpan.FromMinutes(30);
        /// <summary>How long a release picker selection can be redeemed for.</summary>
        private static readonly TimeSpan ReleaseCacheLifetime = TimeSpan.FromHours(1);
        /// <summary>How long an unresolved request id is kept for progress/review paths.</summary>
        private static readonly TimeSpan RequestIdCacheLifetime = TimeSpan.FromDays(30);
        private const int CandidateCacheLimit = 200;
        private const int ReleaseCacheLimit = 500;
        private const int RequestIdCacheLimit = 1000;

        /// <summary>Discord caps a select-option value at 100 characters; ours are digests.</summary>
        private const int CandidateIdLength = 12;

        /// <summary>
        /// How long to listen to the search stream. Providers answer in a second or
        /// two and the stream stays open until the slowest one gives up; there is no
        /// "done" event to wait for, so this is a cap on the *user's* wait.
        /// </summary>
        private static readonly TimeSpan SearchStreamTimeout = TimeSpan.FromSeconds(20);

        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<BookOrbitEbookClient> _logger;
        private readonly BookOrbitEbookSettingsProvider _settingsProvider;

        /// <summary>
        /// normalised query + library -> the BookOrbit request it became, so the live
        /// message can report progress. Keyed by library as well as query because two
        /// Discord servers with different libraries can ask for the same book.
        /// </summary>
        private readonly ConcurrentDictionary<string, (int RequestId, DateTime CachedAt)> _requestIds =
            new ConcurrentDictionary<string, (int, DateTime)>();

        /// <summary>
        /// release digest -> what the grab needs: which request it belongs to, the
        /// indexer row and the release guid. BookOrbit resolves the download link from
        /// those itself, so nothing here is a URL. CachedAt lets PruneCache drop ignored
        /// picker results instead of holding them for the life of the process.
        /// </summary>
        private readonly ConcurrentDictionary<string, (int RequestId, int IndexerId, string Guid, string Query, string Title, int LibraryId, DateTime CachedAt)> _releases =
            new ConcurrentDictionary<string, (int, int, string, string, string, int, DateTime)>();

        /// <summary>picker id -> the candidate it stands for, and the query it answered.</summary>
        private readonly ConcurrentDictionary<string, (JObject Candidate, string Query, bool Available, DateTime CachedAt)> _candidates =
            new ConcurrentDictionary<string, (JObject, string, bool, DateTime)>();

        public BookOrbitEbookClient(
            IHttpClientFactory httpClientFactory,
            ILogger<BookOrbitEbookClient> logger,
            BookOrbitEbookSettingsProvider settingsProvider)
        {
            _httpClientFactory = httpClientFactory;
            _logger = logger;
            _settingsProvider = settingsProvider;
        }

        /// <summary>The BookOrbit libraries an ebook request can be filed into.</summary>
        public async Task<IReadOnlyList<EbookLibrary>> GetLibrariesAsync()
        {
            var settings = _settingsProvider.Provider();
            if (settings == null || string.IsNullOrWhiteSpace(settings.Hostname))
                return Array.Empty<EbookLibrary>();

            try
            {
                using var client = CreateClient(settings);
                using var response = await client.GetAsync(BuildUri(settings, "api/v1/libraries"));
                var body = await response.Content.ReadAsStringAsync();

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning($"BookOrbit libraries list failed: {(int)response.StatusCode} {body}");
                    return Array.Empty<EbookLibrary>();
                }

                var libraries = JArray.Parse(body);
                return libraries
                    .OfType<JObject>()
                    .Select(library => new EbookLibrary
                    {
                        Id = library["id"]?.Value<int>() ?? 0,
                        Name = (string)library["name"] ?? string.Empty,
                    })
                    .Where(library => library.Id > 0 && !string.IsNullOrWhiteSpace(library.Name))
                    .OrderBy(library => library.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "BookOrbit libraries list failed: " + exception.Message);
                return Array.Empty<EbookLibrary>();
            }
        }

        public async Task<IReadOnlyList<Ebook>> SearchEbooksAsync(EbookRequest request, string query)
        {
            var settings = _settingsProvider.Provider();
            if (settings == null || string.IsNullOrWhiteSpace(settings.Hostname))
            {
                _logger.LogWarning("BookOrbit is the configured ebook client but has no hostname; see DownloadClients.BookOrbitEbooks.");
                return new List<Ebook>();
            }

            PruneCache();

            var normalized = Ebook.NormalizeQuery(query);

            var inLibrary = await SearchLibraryAsync(new[] { normalized }, CancellationToken.None, request?.LibraryId ?? 0);
            var candidates = await SearchCandidatesAsync(settings, query, CancellationToken.None);

            if (!candidates.Any())
                return new List<Ebook>();

            // The metadata providers all return the same book: collapse to one entry
            // per work, preferring the copy that carries an ISBN (it matches best),
            // then rank by consensus. Provider order is not trustworthiness - iTunes
            // lists a stray "Divergent" by Sarah Davids before the real one, while
            // four providers agree on Veronica Roth.
            var chosen = new Dictionary<string, JObject>(StringComparer.OrdinalIgnoreCase);
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var firstSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();
            var streamIndex = 0;

            foreach (var candidate in candidates)
            {
                var key = WorkKey(candidate);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    if (!chosen.TryGetValue(key, out var existing))
                    {
                        chosen[key] = candidate;
                        counts[key] = 1;
                        firstSeen[key] = streamIndex;
                        order.Add(key);
                    }
                    else
                    {
                        counts[key]++;
                        if (string.IsNullOrWhiteSpace((string)existing["isbn13"]) && !string.IsNullOrWhiteSpace((string)candidate["isbn13"]))
                            chosen[key] = candidate;
                    }
                }

                streamIndex++;
            }

            var normalizedQuery = Ebook.NormalizeQuery(query);
            order.Sort((left, right) =>
            {
                var byExactTitle = ExactTitleMatch(chosen[right], normalizedQuery).CompareTo(ExactTitleMatch(chosen[left], normalizedQuery));
                if (byExactTitle != 0)
                    return byExactTitle;

                var byConsensus = counts[right].CompareTo(counts[left]);
                if (byConsensus != 0)
                    return byConsensus;

                var byIsbn = (!string.IsNullOrWhiteSpace((string)chosen[right]["isbn13"])).CompareTo(!string.IsNullOrWhiteSpace((string)chosen[left]["isbn13"]));
                if (byIsbn != 0)
                    return byIsbn;

                return firstSeen[left].CompareTo(firstSeen[right]);
            });

            var available = inLibrary.ContainsKey(normalized);

            return order
                .Select(key => ToEbook(chosen[key], query, available))
                .Where(ebook => ebook != null)
                .Take(settings.MaxResults)
                .ToList();
        }

        public async Task<Ebook> GetEbookAsync(EbookRequest request, string id)
        {
            PruneCache();

            if (!_candidates.TryGetValue(id ?? string.Empty, out var cached))
                return null;

            return ToEbook(cached.Candidate, cached.Query, cached.Available);
        }

        public async Task<bool> RequestEbookAsync(EbookRequest request, Ebook ebook)
        {
            var settings = _settingsProvider.Provider();
            if (settings == null)
                return false;

            PruneCache();

            if (ebook == null || !_candidates.TryGetValue(ebook.Id, out var cached))
            {
                _logger.LogWarning($"Book {ebook?.Title} is no longer in the candidate cache; ask for a new search.");
                return false;
            }

            var candidate = cached.Candidate;

            var payload = new JObject
            {
                ["mediaKind"] = "ebook",
                // the cleaned title is what a source is searched with
                ["title"] = CleanTitle((string)candidate["title"] ?? ebook.Title),
            };

            if (!string.IsNullOrWhiteSpace((string)candidate["subtitle"]))
                payload["subtitle"] = (string)candidate["subtitle"];

            var authors = candidate["authors"] as JArray;
            if (authors != null && authors.Any())
                payload["authors"] = new JArray(authors);

            // No `language`: BookOrbit treats it as a hard filter, and a metadata
            // provider's idea of a book's language is not the edition the source
            // carries — "Atomic Habits" came back as French, which then filtered out
            // all 33 English releases Z-Library had. The source's own language setting
            // (the zlib plugin's `languages`) is the filter that belongs here.
            foreach (var field in new[] { "isbn10", "isbn13", "seriesName" })
            {
                if (!string.IsNullOrWhiteSpace((string)candidate[field]))
                    payload[field] = (string)candidate[field];
            }

            if (candidate["publishedYear"]?.Type == JTokenType.Integer)
                payload["publishedYear"] = (int)candidate["publishedYear"];

            if (!string.IsNullOrWhiteSpace((string)candidate["coverUrl"]))
                payload["coverUrl"] = (string)candidate["coverUrl"];

            // Which provider record this book is: BookOrbit keeps it so a later
            // duplicate request is recognised as the same work.
            if (!string.IsNullOrWhiteSpace((string)candidate["provider"]))
                payload["providerKey"] = (string)candidate["provider"];
            if (!string.IsNullOrWhiteSpace((string)candidate["providerId"]))
                payload["providerId"] = (string)candidate["providerId"];

            var libraryId = request?.LibraryId > 0 ? request.LibraryId : settings.LibraryId;
            if (libraryId > 0)
                payload["targetLibraryId"] = libraryId;

            using var client = CreateClient(settings);
            using var content = new StringContent(payload.ToString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(BuildUri(settings, "api/v1/book-requests"), content);
            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit refused the request for {ebook.Title}: {(int)response.StatusCode} {body}");
                return false;
            }

            var requestId = JObject.Parse(body)["request"]?["id"]?.Value<int>();

            if (requestId.HasValue)
                _requestIds[RequestKey(ebook.Query, libraryId)] = (requestId.Value, DateTime.UtcNow);

            _logger.LogInformation($"BookOrbit is fetching {ebook.Title} for user {request?.User?.Username} (request {requestId})");

            return true;
        }

        /// <summary>
        /// Which of these queries the library already answers, mapped to the title it
        /// found. Used before a request ("already on the shelf") and by the
        /// notification engine, once a minute per pending query.
        /// </summary>
        public async Task<Dictionary<string, string>> SearchLibraryAsync(IReadOnlyCollection<string> queries, CancellationToken token, int libraryId = 0)
        {
            var found = new Dictionary<string, string>();

            if (queries == null || !queries.Any())
                return found;

            var settings = _settingsProvider.Provider();
            if (settings == null || string.IsNullOrWhiteSpace(settings.Hostname))
                return found;

            using var client = CreateClient(settings);

            foreach (var query in queries.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                if (token.IsCancellationRequested)
                    return found;

                try
                {
                    var title = await SearchLibraryAsync(client, settings, query, token, libraryId);

                    if (!string.IsNullOrWhiteSpace(title))
                        found[query] = title;
                }
                catch (Exception exception)
                {
                    // A broken library look-up must never kill the notification loop
                    // or the search: the next tick tries again.
                    _logger.LogWarning(exception, $"BookOrbit library look-up failed for \"{query}\": {exception.Message}");
                }
            }

            return found;
        }

        private async Task<string> SearchLibraryAsync(HttpClient client, BookOrbitEbookSettings settings, string query, CancellationToken token, int libraryId)
        {
            // /search needs at least two characters; anything shorter cannot match a
            // title anyway.
            if (query.Length < 2)
                return null;

            var path = $"api/v1/search?q={Uri.EscapeDataString(query)}&limit=5";

            using var response = await client.GetAsync(BuildUri(settings, path), token);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit search answered {(int)response.StatusCode} for \"{query}\"");
                return null;
            }

            var body = JObject.Parse(await response.Content.ReadAsStringAsync());
            var books = body["books"]?["items"] as JArray;

            if (books == null)
                return null;

            foreach (var hit in books)
            {
                // a hit is { item: <book card>, matchedField, matchedText }. When the
                // guild has a library, a copy in another library is not "already here".
                var title = (string)(hit["item"]?["title"]);
                var hitLibraryId = hit["item"]?["libraryId"]?.Value<int>();

                if (libraryId > 0 && hitLibraryId.HasValue && hitLibraryId.Value != libraryId)
                    continue;

                if (!string.IsNullOrWhiteSpace(title) && TitleMatchesQuery(title, query))
                    return title;
            }

            return null;
        }

        /// <summary>
        /// Every word the user asked for has to appear in the library title. BookOrbit
        /// stores the title the metadata providers gave it — "The Hunger Games (Hunger
        /// Games, #1)" — so an exact comparison would never fire, while a subset check
        /// still rejects a different book.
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

        /// <summary>
        /// Reads the metadata search stream into a list of candidates. The endpoint is
        /// Server-Sent Events and stays open while providers answer, so the read stops
        /// at the first of: the server closing the stream, the query timeout, or a
        /// caller cancellation.
        /// </summary>
        private async Task<List<JObject>> SearchCandidatesAsync(BookOrbitEbookSettings settings, string query, CancellationToken token)
        {
            var candidates = new List<JObject>();

            using var client = CreateClient(settings);
            // The stream is long-lived by design, so the client timeout cannot govern
            // it; the linked token below does.
            client.Timeout = Timeout.InfiniteTimeSpan;

            var resultsPerProvider = Math.Max(3, settings.MaxResults);
            var path = $"api/v1/metadata-fetch/stream?title={Uri.EscapeDataString(CleanTitle(query))}&mediaKind=ebook&resultsPerProvider={resultsPerProvider}";

            using var request = new HttpRequestMessage(HttpMethod.Get, BuildUri(settings, path));
            request.Headers.Accept.ParseAdd("text/event-stream");

            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit metadata search for \"{query}\" failed: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
                return candidates;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(SearchStreamTimeout);

            try
            {
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                using var reader = new StreamReader(stream);

                while (!timeout.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(timeout.Token);

                    if (line == null)
                        break;

                    // SSE frames: `event: …` / `id: …` / `data: {json}`; only the data
                    // lines carry candidates (provider-status events are named).
                    if (!line.StartsWith("data:", StringComparison.Ordinal))
                        continue;

                    var json = line.Substring("data:".Length).Trim();

                    if (json.Length == 0)
                        continue;

                    try
                    {
                        candidates.Add(JObject.Parse(json));
                    }
                    catch (Exception exception)
                    {
                        _logger.LogDebug($"Skipping an unreadable search event: {exception.Message}");
                    }
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // The timeout: whatever the providers answered in time is the search.
            }

            _logger.LogInformation($"BookOrbit metadata search for \"{query}\" returned {candidates.Count} candidate(s)");

            return candidates;
        }

        /// <summary>
        /// GET /api/v1/book-requests/{id}: `status` moves pending → approved →
        /// searching → grabbed → downloading → importing → available, and the
        /// download row carries `progressPercent` while it is fetching.
        /// </summary>
        public async Task<EbookProgress> GetProgressAsync(string query, int libraryId = 0)
        {
            PruneCache();
            var key = RequestKey(query, libraryId);
            if (!_requestIds.TryGetValue(key, out var tracked))
                return null;
            var requestId = tracked.RequestId;
            _requestIds[key] = (requestId, DateTime.UtcNow);

            var settings = _settingsProvider.Provider();
            if (settings == null)
                return null;

            using var client = CreateClient(settings);
            using var response = await client.GetAsync(BuildUri(settings, $"api/v1/book-requests/{requestId}"));

            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                // deleted in the app; stop watching rather than reporting a ghost
                _requestIds.TryRemove(key, out _);
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug($"BookOrbit progress for request {requestId} failed: {(int)response.StatusCode}");
                return null;
            }

            var request = JObject.Parse(await response.Content.ReadAsStringAsync());
            var status = (string)request["status"] ?? string.Empty;
            var download = request["download"] as JObject;

            var progress = new EbookProgress
            {
                Title = (string)request["title"] ?? (string)download?["releaseTitle"] ?? query,
                Percent = download?["progressPercent"]?.Value<int>() ?? 0,
                Detail = (string)request["statusReason"],
            };

            switch (status)
            {
                case "available":
                    progress.State = EbookProgressState.Available;
                    _requestIds.TryRemove(key, out _);
                    break;
                case "importing":
                    progress.State = EbookProgressState.Importing;
                    progress.Percent = 100;
                    break;
                case "needs_review":
                    // Downloaded and held: BookOrbit's verification did not trust the
                    // import (a title the request does not spell — "1984" arriving as
                    // "Nineteen Eighty-Four" — or a different ISBN), so it waits for a
                    // person. Without this it read as "still searching" forever.
                    progress.State = EbookProgressState.NeedsAttention;
                    progress.Percent = 100;
                    break;
                case "grabbed":
                case "downloading":
                    progress.State = EbookProgressState.Downloading;
                    break;
                case "failed":
                case "rejected":
                case "cancelled":
                    progress.State = EbookProgressState.Failed;
                    _requestIds.TryRemove(key, out _);
                    break;
                case "pending":
                case "approved":
                case "searching":
                    // A hand-back and an approval queue both look like "open" in the
                    // status; failureCode and statusReason are what tell them apart
                    // from a request that is genuinely still searching.
                    var handBack = (string)request["failureCode"];
                    if (!string.IsNullOrWhiteSpace(handBack) || !string.IsNullOrWhiteSpace(progress.Detail))
                        progress.State = EbookProgressState.NeedsAttention;
                    else
                        progress.State = EbookProgressState.Searching;
                    break;
                default:
                    progress.State = EbookProgressState.Requested;
                    break;
            }

            return progress;
        }

        public int? RequestIdFor(string query, int libraryId = 0)
        {
            return _requestIds.TryGetValue(RequestKey(query, libraryId), out var tracked) ? tracked.RequestId : (int?)null;
        }

        public void Remember(string query, int requestId, int libraryId = 0)
        {
            if (!string.IsNullOrWhiteSpace(query) && requestId > 0)
                _requestIds[RequestKey(query, libraryId)] = (requestId, DateTime.UtcNow);
        }

        private static string RequestKey(string query, int libraryId) => $"{query ?? string.Empty}|{libraryId}";

        /// <summary>
        /// The releases behind a hand-back, best first. Uses the self-fulfilment route:
        /// the request belongs to this key's user, so no approver is involved.
        /// </summary>
        public async Task<IReadOnlyList<EbookRelease>> GetReleasesAsync(string query, int libraryId = 0)
        {
            PruneCache();
            if (!_requestIds.TryGetValue(RequestKey(query, libraryId), out var tracked))
                return Array.Empty<EbookRelease>();
            var requestId = tracked.RequestId;

            var settings = _settingsProvider.Provider();
            if (settings == null)
                return Array.Empty<EbookRelease>();

            using var client = CreateClient(settings);
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(
                BuildUri(settings, $"api/v1/book-request-fulfilment/{requestId}/releases/search"), content);

            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit release search for request {requestId} failed: {(int)response.StatusCode} {body}");
                return Array.Empty<EbookRelease>();
            }

            var releases = JObject.Parse(body)["releases"] as JArray;

            if (releases == null)
                return Array.Empty<EbookRelease>();

            var results = new List<EbookRelease>();

            foreach (var release in releases.OfType<JObject>())
            {
                var guid = (string)release["guid"];
                var indexerId = release["indexerId"]?.Value<int>() ?? 0;
                var title = (string)release["title"] ?? query;

                if (string.IsNullOrWhiteSpace(guid) || indexerId <= 0)
                    continue;

                var id = ShortId($"{indexerId}:{guid}");

                _releases[id] = (requestId, indexerId, guid, query ?? string.Empty, title, libraryId, DateTime.UtcNow);

                results.Add(new EbookRelease
                {
                    Id = id,
                    Title = title,
                    Format = (string)release["format"],
                    SizeBytes = release["sizeBytes"]?.Type == JTokenType.Integer ? release["sizeBytes"].Value<long>() : (long?)null,
                    Score = release["score"]?.Value<int>() ?? 0,
                    Language = (string)release["language"],
                });
            }

            return results;
        }

        /// <summary>
        /// File a held import. BookOrbit keeps the downloaded file (and its dock entry)
        /// while the request sits in `needs_review`, so this is the approver's "the score
        /// is wrong, it is the right book" and it files exactly as a pass would have.
        /// </summary>
        public async Task<EbookReviewResult> FileHeldImportAsync(string query, int libraryId = 0)
        {
            return await reviewCall(query, libraryId, "force-file", "file the held import");
        }

        /// <summary>Throw the held import away, leaving the request free to be searched again.</summary>
        public async Task<EbookReviewResult> DiscardHeldImportAsync(string query, int libraryId = 0)
        {
            return await reviewCall(query, libraryId, "discard-import", "discard the held import");
        }

        private async Task<EbookReviewResult> reviewCall(string query, int libraryId, string action, string description)
        {
            PruneCache();
            var key = RequestKey(query, libraryId);
            if (!_requestIds.TryGetValue(key, out var tracked))
                return new EbookReviewResult { Ok = false, Detail = "that request is no longer tracked" };
            var requestId = tracked.RequestId;
            _requestIds[key] = (requestId, DateTime.UtcNow);

            var settings = _settingsProvider.Provider();
            if (settings == null)
                return new EbookReviewResult { Ok = false, Detail = "no BookOrbit configured" };

            using var client = CreateClient(settings);
            using var content = new StringContent("{}", Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(
                BuildUri(settings, $"api/v1/admin/book-requests/{requestId}/{action}"), content);

            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit refused to {description} for request {requestId}: {(int)response.StatusCode} {body}");
                return new EbookReviewResult { Ok = false, Query = query, Detail = "BookOrbit refused" };
            }

            _logger.LogInformation($"BookOrbit: {description} for request {requestId} (\"{query}\")");

            var reviewed = JObject.Parse(body);
            var title = reviewed["title"]?.Value<string>();
            var status = reviewed["status"]?.Value<string>();

            // a filed import is on the shelf; a discarded one is open again
            if (action == "force-file")
                _requestIds.TryRemove(key, out _);

            return new EbookReviewResult { Ok = true, Query = query, Title = title, Detail = status };
        }

        /// <summary>Grab one release for the request the picker came from.</summary>
        public async Task<EbookGrabResult> GrabReleaseAsync(string releaseId)
        {
            PruneCache();
            if (string.IsNullOrWhiteSpace(releaseId) || !_releases.TryGetValue(releaseId, out var release))
            {
                _logger.LogWarning($"Release {releaseId} is no longer in the picker cache; run the search again.");
                return null;
            }

            var settings = _settingsProvider.Provider();
            if (settings == null)
                return null;

            // A picked release is named by indexer and guid, never by URL: the server
            // resolves the download link from its own search results.
            var payload = new JObject
            {
                ["indexerId"] = release.IndexerId,
                ["releaseGuid"] = release.Guid,
            };

            using var client = CreateClient(settings);
            using var content = new StringContent(payload.ToString(), Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(
                BuildUri(settings, $"api/v1/book-request-fulfilment/{release.RequestId}/grab"), content);

            var body = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning($"BookOrbit refused the grab for {release.Title}: {(int)response.StatusCode} {body}");
                return null;
            }

            _logger.LogInformation($"Grabbed release \"{release.Title}\" for request {release.RequestId}");
            _releases.TryRemove(releaseId, out _);

            return new EbookGrabResult { Ok = true, Query = release.Query, Title = release.Title, LibraryId = release.LibraryId };
        }

        private Ebook ToEbook(JObject candidate, string query, bool available)
        {
            var title = (string)candidate["displayTitle"];

            if (string.IsNullOrWhiteSpace(title))
                title = (string)candidate["title"];

            if (string.IsNullOrWhiteSpace(title))
                return null;

            var provider = (string)candidate["provider"] ?? string.Empty;
            var providerId = (string)candidate["providerId"] ?? string.Empty;

            var ebook = new Ebook
            {
                Id = ShortId($"{provider}:{providerId}"),
                Title = title.Trim(),
                Authors = string.Join(", ", (candidate["authors"] as JArray ?? new JArray()).Take(3)),
                Indexer = provider,
                Published = candidate["publishedYear"]?.ToString(),
                Query = Ebook.NormalizeQuery(query),
                Available = available,
            };

            _candidates[ebook.Id] = (candidate, ebook.Query, available, DateTime.UtcNow);

            return ebook;
        }

        /// <summary>
        /// A title as a search engine wants it: compatibility-decomposed and stripped of
        /// combining marks.
        ///
        /// Metadata providers serve titles like "Mockingja\u0334y" (a combining tilde on
        /// the a); Z-Library indexes "Mockingjay", so the literal title finds nothing at
        /// all — zero releases, no picker, no way forward. The same pass turns "é" into
        /// "e", which costs nothing on a source that ignores accents anyway.
        /// </summary>
        private static string CleanTitle(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return value;

            var decomposed = value.Normalize(NormalizationForm.FormKD);
            var builder = new StringBuilder(decomposed.Length);

            foreach (var character in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                    continue;

                builder.Append(character);
            }

            return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
        }

        /// <summary>Does this candidate's title match what the user typed (possibly with an author)?</summary>
        private static bool ExactTitleMatch(JObject candidate, string normalizedQuery)
        {
            if (string.IsNullOrWhiteSpace(normalizedQuery))
                return false;

            var title = Ebook.NormalizeQuery(CleanTitle((string)candidate["title"] ?? (string)candidate["displayTitle"] ?? string.Empty));

            return !string.IsNullOrWhiteSpace(title)
                && (normalizedQuery == title || normalizedQuery.StartsWith(title + " ", StringComparison.Ordinal));
        }

        /// <summary>One entry per work: the same book, as several providers list it.</summary>
        private static string WorkKey(JObject candidate)
        {
            var title = Ebook.NormalizeQuery((string)candidate["title"] ?? (string)candidate["displayTitle"] ?? string.Empty);

            if (string.IsNullOrWhiteSpace(title))
                return null;

            var author = Ebook.NormalizeQuery(((string)(candidate["authors"] as JArray)?.FirstOrDefault()) ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault() ?? string.Empty;

            return $"{title}|{author}";
        }

        private void PruneCache()
        {
            var now = DateTime.UtcNow;

            // Book picker results: 30 minutes.
            var candidateCutoff = now - CandidateCacheLifetime;
            foreach (var entry in _candidates.Where(x => x.Value.CachedAt < candidateCutoff).ToList())
                _candidates.TryRemove(entry.Key, out _);
            if (_candidates.Count > CandidateCacheLimit)
            {
                foreach (var entry in _candidates.OrderBy(x => x.Value.CachedAt).Take(_candidates.Count - CandidateCacheLimit).ToList())
                    _candidates.TryRemove(entry.Key, out _);
            }

            // Release pickers: an ignored message must not hold its releases forever.
            var releaseCutoff = now - ReleaseCacheLifetime;
            foreach (var entry in _releases.Where(x => x.Value.CachedAt < releaseCutoff).ToList())
                _releases.TryRemove(entry.Key, out _);
            if (_releases.Count > ReleaseCacheLimit)
            {
                foreach (var entry in _releases.OrderBy(x => x.Value.CachedAt).Take(_releases.Count - ReleaseCacheLimit).ToList())
                    _releases.TryRemove(entry.Key, out _);
            }

            // Request ids: active progress polling refreshes them; abandoned ones expire.
            var requestCutoff = now - RequestIdCacheLifetime;
            foreach (var entry in _requestIds.Where(x => x.Value.CachedAt < requestCutoff).ToList())
                _requestIds.TryRemove(entry.Key, out _);
            if (_requestIds.Count > RequestIdCacheLimit)
            {
                foreach (var entry in _requestIds.OrderBy(x => x.Value.CachedAt).Take(_requestIds.Count - RequestIdCacheLimit).ToList())
                    _requestIds.TryRemove(entry.Key, out _);
            }
        }

        /// <summary>Stable 12-character digest of a provider record (picker value).</summary>
        private static string ShortId(string value)
        {
            using var sha1 = System.Security.Cryptography.SHA1.Create();
            var hash = sha1.ComputeHash(Encoding.UTF8.GetBytes(value ?? string.Empty));

            return Convert.ToHexString(hash).Substring(0, CandidateIdLength).ToLowerInvariant();
        }

        private HttpClient CreateClient(BookOrbitEbookSettings settings)
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.Add("X-Api-Key", settings.ApiKey ?? string.Empty);

            return client;
        }

        private static Uri BuildUri(BookOrbitEbookSettings settings, string path)
        {
            var scheme = settings.UseSSL ? "https" : "http";
            var prefix = string.IsNullOrWhiteSpace(settings.BaseUrl) || settings.BaseUrl == "/" ? string.Empty : $"/{settings.BaseUrl.Trim('/')}";

            return new Uri($"{scheme}://{settings.Hostname}:{settings.Port}{prefix}/{path}");
        }
    }
}
