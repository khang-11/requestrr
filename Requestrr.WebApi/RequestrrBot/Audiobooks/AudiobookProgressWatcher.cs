using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using DSharpPlus;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>
    /// Keeps the reply that asked for the audiobook alive: every 30 seconds it re-reads
    /// the book from AudioBookRequest and edits the message with swarm progress, and it
    /// finishes by mentioning the requester once the book is in the library.
    ///
    /// Same shape as <c>EbookProgressWatcher</c>: a dictionary of messages, one
    /// background loop, edits in place, and the watches persisted so a bot restart does
    /// not freeze a reply on "downloading 41%". The differences are the TTL (six hours
    /// instead of two — a torrent is slower than a Z-Library download) and the interval
    /// (30s instead of 15s, because AudioBookRequest caches its own view of the swarm).
    ///
    /// The message *is* the notification: once the arrival edit lands, the pending
    /// audiobook notification for that (user, asin) is removed so the DM engine does not
    /// ping for the same book seconds later.
    /// </summary>
    public class AudiobookProgressWatcher
    {
        private class Watch
        {
            public ulong ChannelId;
            public ulong MessageId;
            public string Asin;
            public ulong UserId;
            public DateTime StartedAt = DateTime.UtcNow;
        }

        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan Ttl = TimeSpan.FromHours(6);

        private readonly ConcurrentDictionary<string, Watch> _watches = new ConcurrentDictionary<string, Watch>();

        /// <summary>
        /// Where the open watches live between restarts. There is no arrival DM when this
        /// watcher still holds the message, so a restart must not lose it — otherwise the
        /// reply sits on "downloading 41%" forever and nothing ever announces the arrival.
        /// </summary>
        private static string StorePath => Path.Combine(SettingsFile.SettingsFolder, "audiobook-watches.json");

        // The bot restarts its engines whenever its settings change, so Start is called
        // more than once per process; one loop reads these fields and each Start just
        // refreshes what it reads.
        private volatile bool _running;
        private DiscordClient _client;
        private IAudiobookSearcher _searcher;
        private AudiobooksNotificationsRepository _notifications;
        private ILogger _logger;

        /// <summary>Remember a message to keep editing for this request.</summary>
        public void Track(ulong channelId, ulong messageId, string asin, ulong userId)
        {
            if (string.IsNullOrWhiteSpace(asin))
                return;

            // One live message per book per channel: asking again after a failure must not
            // leave the previous reply being edited forever.
            foreach (var stale in _watches
                .Where(w => w.Value.Asin == asin && w.Value.ChannelId == channelId && w.Value.MessageId != messageId)
                .Select(w => w.Key).ToList())
            {
                _watches.TryRemove(stale, out _);
            }

            _watches[$"{channelId}/{messageId}"] = new Watch
            {
                ChannelId = channelId,
                MessageId = messageId,
                Asin = asin,
                UserId = userId,
            };

            Persist();
        }

        public void Start(
            DiscordClient client,
            IAudiobookSearcher searcher,
            AudiobooksNotificationsRepository notifications,
            ILogger logger)
        {
            if (client == null || searcher == null)
                return;

            _client = client;
            _searcher = searcher;
            _notifications = notifications;
            _logger = logger;

            // Restore what was open before the last restart, or those replies stay frozen.
            foreach (var entry in Restore())
                _watches[$"{entry.ChannelId}/{entry.MessageId}"] = entry;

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
                            Drop(entry.Key);
                            continue;
                        }

                        try
                        {
                            var audiobook = await _searcher.GetAudiobookAsync(new AudiobookRequest(null, 0), watch.Asin);

                            if (audiobook == null)
                            {
                                Drop(entry.Key);
                                continue;
                            }

                            var channel = await _client.GetChannelAsync(watch.ChannelId);
                            var message = await channel.GetMessageAsync(watch.MessageId);

                            if (message == null)
                            {
                                // message deleted: nothing left to edit
                                Drop(entry.Key);
                                continue;
                            }

                            if (audiobook.Available)
                            {
                                await message.ModifyAsync(
                                    $"<@{watch.UserId}> 🎧 **{Truncate(audiobook.Title, 120)}** is in your library — enjoy!");

                                // the message *is* the notification now
                                _notifications?.RemoveNotification(watch.UserId.ToString(), watch.Asin);
                                Drop(entry.Key);
                                continue;
                            }

                            if (string.Equals(audiobook.DownloadState, "error", StringComparison.OrdinalIgnoreCase))
                            {
                                await message.ModifyAsync(
                                    $"<@{watch.UserId}> **{Truncate(audiobook.Title, 120)}** — the download failed. "
                                    + "Ask me again and I will look for another release.");

                                Drop(entry.Key);
                                continue;
                            }

                            var percent = audiobook.DownloadProgress.HasValue
                                ? (int)Math.Round(audiobook.DownloadProgress.Value * 100)
                                : 0;

                            var state = audiobook.DownloadState switch
                            {
                                "downloading" => $"downloading {percent}%",
                                "complete" => "downloaded, waiting for the library scan",
                                "queued" => "queued",
                                _ => "requested",
                            };

                            await message.ModifyAsync(
                                $"<@{watch.UserId}> 🎧 **{Truncate(audiobook.Title, 120)}** — {state} (updates every 30s)");
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogDebug(ex, "Audiobook progress update failed for " + watch.Asin);
                            Drop(entry.Key);
                        }
                    }
                }
            });
        }

        private void Drop(string key)
        {
            _watches.TryRemove(key, out _);
            Persist();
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

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value.Substring(0, max - 3) + "...";
    }
}
