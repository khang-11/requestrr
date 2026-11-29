using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DSharpPlus;
using Microsoft.Extensions.Logging;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>
    /// Keeps the "Downloading …" message alive: every 30 seconds re-read the book
    /// from AudioBookRequest and edit the message with the current swarm progress,
    /// until it lands in AudiobookRequest's library or an hour has passed.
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
        private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

        private readonly ConcurrentDictionary<string, Watch> _watches = new ConcurrentDictionary<string, Watch>();

        public void Track(ulong channelId, ulong messageId, string asin, ulong userId)
        {
            if (string.IsNullOrWhiteSpace(asin))
                return;

            _watches[$"{channelId}/{messageId}"] = new Watch { ChannelId = channelId, MessageId = messageId, Asin = asin, UserId = userId };
        }

        public void Start(DiscordClient client, IAudiobookSearcher searcher, ILogger logger)
        {
            _ = Task.Run(async () =>
            {
                while (client != null)
                {
                    await Task.Delay(Interval);

                    foreach (var entry in _watches.ToArray())
                    {
                        var watch = entry.Value;

                        if (DateTime.UtcNow - watch.StartedAt > Ttl)
                        {
                            _watches.TryRemove(entry.Key, out _);
                            continue;
                        }

                        try
                        {
                            var audiobook = await searcher.GetAudiobookAsync(new AudiobookRequest(null, 0), watch.Asin);
                            var channel = await client.GetChannelAsync(watch.ChannelId);
                            var message = await channel.GetMessageAsync(watch.MessageId);

                            if (audiobook.Available)
                            {
                                await message.ModifyAsync($"<@{watch.UserId}> **{Truncate(audiobook.Title, 120)}** is in your library — enjoy!");
                                _watches.TryRemove(entry.Key, out _);
                                continue;
                            }

                            var percent = audiobook.DownloadProgress.HasValue ? (int)Math.Round(audiobook.DownloadProgress.Value * 100) : 0;
                            var state = audiobook.DownloadState switch
                            {
                                "downloading" => $"downloading {percent}%",
                                "complete" => "downloaded, waiting for the library scan",
                                "error" => "download failed",
                                "queued" => "queued",
                                _ => "requested",
                            };

                            await message.ModifyAsync($"**{Truncate(audiobook.Title, 120)}** — {state} (updates every 30s)");
                        }
                        catch (Exception ex)
                        {
                            logger.LogDebug(ex, "Audiobook progress update failed for " + watch.Asin);
                            _watches.TryRemove(entry.Key, out _);
                        }
                    }
                }
            });
        }

        private static string Truncate(string value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value.Substring(0, max - 3) + "...";
    }
}
