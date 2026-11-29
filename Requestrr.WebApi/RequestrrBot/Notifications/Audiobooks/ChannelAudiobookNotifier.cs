using DSharpPlus;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.Audiobooks;
using Requestrr.WebApi.RequestrrBot.ChatClients.Discord;
using Requestrr.WebApi.RequestrrBot.Locale;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks
{
    /// <summary>Posts to the configured notification channels (NotificationMode = Channels).</summary>
    public class ChannelAudiobookNotifier : IAudiobookNotifier
    {
        private readonly DiscordClient _discordClient;
        private readonly ulong[] _channelIds;
        private readonly ILogger _logger;

        public ChannelAudiobookNotifier(DiscordClient discordClient, ulong[] channelIds, ILogger logger)
        {
            _discordClient = discordClient;
            _channelIds = channelIds;
            _logger = logger;
        }

        public async Task<HashSet<string>> NotifyAudiobookAsync(IReadOnlyCollection<string> userIds, Audiobook audiobook, CancellationToken token)
        {
            var userNotified = new HashSet<string>();

            if (!_discordClient.Guilds.Any() || _channelIds.Length == 0)
                return userNotified;

            var mentions = string.Join(" ", userIds.Select(x => $"<@{x}>"));
            var content = $"{mentions} {Language.Current.DiscordNotificationAudiobookChannel.ReplaceTokens(audiobook)}".Trim();

            foreach (ulong channelId in _channelIds)
            {
                if (token.IsCancellationRequested)
                    break;

                DiscordChannel channel = _discordClient.Guilds.Values
                    .Select(x => x.Channels.TryGetValue(channelId, out var found) ? found : null)
                    .FirstOrDefault(x => x != null);

                if (channel == null)
                    continue;

                try
                {
                    await channel.SendMessageAsync(content, DiscordAudiobookUserInterface.GenerateAudiobookDetails(audiobook));
                    userNotified.UnionWith(userIds);
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error sending audiobook notification to channel {channel.Name}: " + ex.Message);
                }
            }

            return userNotified;
        }
    }
}
