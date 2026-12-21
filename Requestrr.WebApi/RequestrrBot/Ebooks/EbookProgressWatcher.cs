using DSharpPlus;
using Newtonsoft.Json;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.Notifications.Ebooks;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// Keeps the message the bot replied with up to date while the book is being
    /// fetched, and finishes by mentioning the requester — instead of leaving the
    /// reply frozen on "requested" and sending a DM minutes later.
    ///
    /// Every edit opens with the requester's mention, so the message always says who
    /// asked for the book (Discord does not notify on an edit — the mention is the
    /// attribution, not a ping; the arrival DM remains the one thing that does notify).
    ///
    /// Same shape as <c>AudiobookProgressWatcher</c>: a dictionary of messages, a
    /// background loop, edits in place. The differences are the shorter interval (a
    /// Z-Library download is tens of seconds, not a torrent) and the fact that the
    /// arrival notification is removed once the edit lands, so the DM engine does not
    /// also fire for the same book. If this watcher loses the message (bot restart,
    /// message deleted) the DM engine still covers the arrival.
    /// </summary>
    public class EbookProgressWatcher
    {
        private class Watch
        {
            public ulong ChannelId;
            public ulong MessageId;
            public string Query;
            public ulong UserId;
            public int LibraryId;
            public int? RequestId;
            public DateTime StartedAt = DateTime.UtcNow;
            /// <summary>When the next slow poll is due while waiting for BookOrbit's own retry.</summary>
            public DateTime? NextPollAt;
            /// <summary>The last "waiting for a retry" text, so the message is not edited every poll.</summary>
            public string WaitingMessage;
        }

        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
        // BookOrbit hands a request back to `approved` when a search finds nothing and
        // searches it again on its own schedule. A hand-back is not terminal, so keep the
        // message watching (slowly) for long enough to see that retry land.
        private static readonly TimeSpan WaitInterval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan Ttl = TimeSpan.FromDays(30);
        private static readonly TimeSpan QueryIdLifetime = TimeSpan.FromHours(24);
        private const int QueryIdLimit = 200;

        private readonly ConcurrentDictionary<string, Watch> _watches = new ConcurrentDictionary<string, Watch>();

        /// <summary>
        /// Where the open watches live between restarts. There is no arrival DM any more —
        /// the message *is* the notification — so a restart must not lose it. It carries
        /// the client's request id, which is the only thing progress needs and the one
        /// thing the client keeps solely in memory.
        /// </summary>
        private static string StorePath => Path.Combine(SettingsFile.SettingsFolder, "ebook-watches.json");

        /// <summary>
        /// Short id -> query, so a button can name a request without a Discord
        /// component id having to carry a whole title (the cap is 100 characters).
        /// </summary>
        private static readonly ConcurrentDictionary<string, (string Query, int LibraryId, DateTime CachedAt)> _queries =
            new ConcurrentDictionary<string, (string, int, DateTime)>();

        public static string ShortQueryId(string query)
        {
            using var sha1 = System.Security.Cryptography.SHA1.Create();
            var hash = sha1.ComputeHash(System.Text.Encoding.UTF8.GetBytes(query ?? string.Empty));
            return Convert.ToHexString(hash).Substring(0, 10).ToLowerInvariant();
        }

        public static bool TryGetQuery(string queryId, out string query, out int libraryId)
        {
            if (queryId != null && _queries.TryGetValue(queryId, out var stored))
            {
                if (DateTime.UtcNow - stored.CachedAt <= QueryIdLifetime)
                {
                    query = stored.Query;
                    libraryId = stored.LibraryId;
                    return true;
                }

                _queries.TryRemove(queryId, out _);
            }

            query = null;
            libraryId = 0;
            return false;
        }

        /// <summary>
        /// Drop a watch and its pending notification. Every terminal path uses this so
        /// ignored or failed requests do not leave entries in memory or notifications.json.
        /// </summary>
        private void Forget(string key, Watch watch)
        {
            _watches.TryRemove(key, out _);
            try
            {
                _notifications?.RemoveNotification(watch.UserId.ToString(), watch.Query, watch.LibraryId);
            }
            catch
            {
                // notification persistence is best effort
            }
            Persist();
        }

        private static void RememberQueryId(string queryId, Watch watch)
        {
            _queries[queryId] = (watch.Query, watch.LibraryId, DateTime.UtcNow);
            var cutoff = DateTime.UtcNow - QueryIdLifetime;
            foreach (var entry in _queries.Where(x => x.Value.CachedAt < cutoff).ToList())
                _queries.TryRemove(entry.Key, out _);
            if (_queries.Count > QueryIdLimit)
            {
                foreach (var entry in _queries.OrderBy(x => x.Value.CachedAt).Take(_queries.Count - QueryIdLimit).ToList())
                    _queries.TryRemove(entry.Key, out _);
            }
        }

        // The bot restarts its engines whenever its settings change, so Start is called
        // more than once per process; one loop reads these fields, and each Start just
        // refreshes what it reads.
        private volatile bool _running;
        private DiscordClient _client;
        private IEbookProgressSource _source;
        private IEbookReleasePicker _picker;
        private IEbookRequestReview _review;
        private EbooksNotificationsRepository _notifications;
        private ILogger _logger;

        /// <summary>Remember a message to keep editing for this request.</summary>
        public void Track(ulong channelId, ulong messageId, string query, ulong userId, int libraryId = 0)
        {
            if (string.IsNullOrWhiteSpace(query))
                return;

            _watches[$"{channelId}/{messageId}"] = new Watch
            {
                ChannelId = channelId,
                MessageId = messageId,
                Query = Ebook.NormalizeQuery(query),
                UserId = userId,
                LibraryId = libraryId,
                RequestId = _source?.RequestIdFor(Ebook.NormalizeQuery(query), libraryId),
            };

            Persist();
        }

        public void Start(DiscordClient client, IEbookProgressSource source, EbooksNotificationsRepository notifications, ILogger logger)
        {
            if (client == null || source == null)
                return;

            _client = client;
            _source = source;
            _picker = source as IEbookReleasePicker;
            _review = source as IEbookRequestReview;

            // restore what was open before the last restart, and teach the client the ids
            // it lost, or those messages would sit frozen
            foreach (var entry in Restore())
            {
                if (entry.RequestId.HasValue)
                    source.Remember(entry.Query, entry.RequestId.Value, entry.LibraryId);

                _watches[$"{entry.ChannelId}/{entry.MessageId}"] = entry;
            }
            _notifications = notifications;
            _logger = logger;

            if (_running)
                return;

            _running = true;

            _ = Task.Run(async () =>
            {
                while (_client != null)
                {
                    await Task.Delay(Interval);

                    foreach (var entry in _watches.ToArray())
                    {
                        var watch = entry.Value;

                        if (DateTime.UtcNow - watch.StartedAt > Ttl)
                        {
                            Forget(entry.Key, watch);
                            continue;
                        }

                        if (watch.NextPollAt.HasValue && DateTime.UtcNow < watch.NextPollAt.Value)
                            continue;

                        try
                        {
                            var progress = await _source.GetProgressAsync(watch.Query, watch.LibraryId);

                            if (progress == null)
                            {
                                // the client lost the request (restart or deleted in BookOrbit)
                                Forget(entry.Key, watch);
                                continue;
                            }

                            var channel = await _client.GetChannelAsync(watch.ChannelId);
                            var message = await channel.GetMessageAsync(watch.MessageId);

                            if (message == null)
                            {
                                Forget(entry.Key, watch);
                                continue;
                            }

                            if (progress.State == EbookProgressState.Available)
                            {
                                await message.ModifyAsync(
                                    $"<@{watch.UserId}> 📚 **{Truncate(progress.Title, 120)}** is in the library — enjoy!");

                                // the message *is* the notification now
                                Forget(entry.Key, watch);
                                continue;
                            }

                            if (progress.State == EbookProgressState.Failed)
                            {
                                await message.ModifyAsync(
                                    $"<@{watch.UserId}> **{Truncate(progress.Title, 120)}** — the request failed{Detail(progress)}. "
                                    + "Ask me again and I will look for another release.");

                                Forget(entry.Key, watch);
                                continue;
                            }

                            if (progress.State == EbookProgressState.NeedsAttention)
                            {
                                // Not a failure and not progress: nothing will happen
                                // until a release is picked. If the client can list them,
                                // the picker goes on this message and the watch stops —
                                // the interaction handler re-tracks it after the grab.
                                var releases = _picker == null
                                    ? null
                                    : await _picker.GetReleasesAsync(watch.Query, watch.LibraryId);

                                if (releases != null && releases.Count > 0)
                                {
                                    var options = releases
                                        .Take(5)
                                        .Select((release, index) => new DiscordSelectComponentOption(
                                            $"{index + 1}. {Truncate(release.Title, 80)}",
                                            release.Id,
                                            Describe(release)))
                                        .ToList();

                                    var select = new DiscordSelectComponent(
                                        $"Ebg/{watch.UserId}",
                                        "Pick a release to download",
                                        options);

                                    await message.ModifyAsync(new DiscordMessageBuilder()
                                        .WithContent($"<@{watch.UserId}> ⚠️ **{Truncate(progress.Title, 120)}** — nothing scored high "
                                            + "enough to grab automatically. Pick the release you want:")
                                        .AddComponents(select));

                                    Forget(entry.Key, watch);
                                    continue;
                                }

                                // Nothing to pick either: the source returned no
                                // releases at all, which is a different problem from
                                // "nothing scored well" and needs a different answer.
                                // A held import has two answers a person can give, and both
                                // can be given here: file it anyway, or throw it away and pick
                                // another release. Nothing about this needs the web UI.
                                if (progress.Percent >= 100 && _review != null)
                                {
                                    var queryId = ShortQueryId(watch.Query);
                                    RememberQueryId(queryId, watch);

                                    await message.ModifyAsync(new DiscordMessageBuilder()
                                        .WithContent($"<@{watch.UserId}> ⚠️ **{Truncate(progress.Title, 120)}** — the file "
                                            + $"downloaded but was held for review{Detail(progress)}. "
                                            + "File it anyway, or throw it away and pick another release?")
                                        .AddComponents(
                                            new DiscordButtonComponent(ButtonStyle.Success, $"Ebf/{watch.UserId}/{queryId}", "File it anyway"),
                                            new DiscordButtonComponent(ButtonStyle.Secondary, $"Ebd/{watch.UserId}/{queryId}", "Try another release")));

                                    Forget(entry.Key, watch);
                                    continue;
                                }

                                // BookOrbit's own periodic re-search will try this request again;
                                // keep watching slowly so the message turns into the arrival
                                // notice if the retry finds the book.
                                var waiting = $"<@{watch.UserId}> ⏳ **{Truncate(progress.Title, 120)}** — no release "
                                    + $"found this time{Detail(progress)}. BookOrbit will look again automatically; "
                                    + "I'll update this message when it arrives.";

                                watch.NextPollAt = DateTime.UtcNow + WaitInterval;
                                if (!string.Equals(watch.WaitingMessage, waiting, StringComparison.Ordinal))
                                {
                                    await message.ModifyAsync(waiting);
                                    watch.WaitingMessage = waiting;
                                }
                                Persist();
                                continue;
                            }

                            var state = progress.State == EbookProgressState.Downloading
                                ? $"downloading {progress.Percent}%"
                                : progress.State == EbookProgressState.Importing
                                    ? "downloaded — importing into the library"
                                    : "looking for a release";

                            if (watch.NextPollAt.HasValue || watch.WaitingMessage != null)
                            {
                                watch.NextPollAt = null;
                                watch.WaitingMessage = null;
                                Persist();
                            }

                            await message.ModifyAsync(
                                $"<@{watch.UserId}> 📥 **{Truncate(progress.Title, 120)}** — {state} (updates every 15s)");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogDebug(ex, "Ebook progress update failed for \"" + watch.Query + "\"");
                            Forget(entry.Key, watch);
                        }
                    }
                }
            });
        }

        private static string Describe(EbookRelease release)
        {
            var size = release.SizeBytes.HasValue && release.SizeBytes.Value > 0
                ? $"{release.SizeBytes.Value / 1024.0 / 1024.0:0} MiB"
                : null;

            var parts = new[]
            {
                release.Score > 0 ? $"{release.Score} pts" : null,
                release.Format,
                size,
                release.Language,
            }.Where(part => !string.IsNullOrWhiteSpace(part));

            return Truncate(string.Join(" · ", parts), 100);
        }

        private static IEnumerable<Watch> Restore()
        {
            try
            {
                if (!File.Exists(StorePath))
                    return Array.Empty<Watch>();

                var stored = JsonConvert.DeserializeObject<List<Watch>>(File.ReadAllText(StorePath));
                var cutoff = DateTime.UtcNow - Ttl;

                return (stored ?? new List<Watch>()).Where(watch => watch.StartedAt > cutoff).ToList();
            }
            catch
            {
                // an unreadable file means no watches, not a crash on startup
                return Array.Empty<Watch>();
            }
        }

        private void Persist()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StorePath) ?? ".");
                File.WriteAllText(StorePath, JsonConvert.SerializeObject(_watches.Values.ToList()));
            }
            catch
            {
                // best effort: losing persistence is not worth failing an edit over
            }
        }

        private static string Detail(EbookProgress progress) =>
            string.IsNullOrWhiteSpace(progress.Detail) ? string.Empty : $" ({progress.Detail})";

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value.Substring(0, max - 3) + "...";
    }
}
