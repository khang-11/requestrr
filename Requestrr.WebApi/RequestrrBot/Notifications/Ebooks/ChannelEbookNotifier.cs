using DSharpPlus;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Ebooks
{
    /// <summary>Posts into the configured channels (NotificationMode = Channels).</summary>
    public class ChannelEbookNotifier : IEbookNotifier
    {
        private readonly DiscordClient _discordClient;
        private readonly ulong[] _channelIds;
        private readonly ILogger _logger;

        public ChannelEbookNotifier(DiscordClient discordClient, ulong[] channelIds, ILogger logger)
        {
            _discordClient = discordClient;
            _channelIds = channelIds;
            _logger = logger;
        }

        public async Task<HashSet<string>> NotifyEbookAsync(IReadOnlyCollection<string> userIds, string query, string foundTitle, CancellationToken token)
        {
            var userNotified = new HashSet<string>();

            var embed = new DiscordEmbedBuilder()
                .WithTitle(foundTitle)
                .WithDescription($"Added to the library. (requested by {string.Join(", ", userIds.Select(x => $"<@{x}>"))} as \"{query}\")")
                .WithFooter("Powered by Requestrr");

            foreach (var channelId in _channelIds)
            {
                if (token.IsCancellationRequested)
                    return userNotified;

                try
                {
                    var channel = await _discordClient.GetChannelAsync(channelId);
                    await channel.SendMessageAsync($"📖 **{foundTitle}** is in the library!", embed);
                    await Task.Delay(TimeSpan.FromSeconds(1));
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error sending ebook notification to channel {channelId}: " + ex.Message);
                }
            }

            // Channel posts are visible to everybody, so the waiters do not need a DM
            foreach (var userId in userIds)
                userNotified.Add(userId);

            return userNotified;
        }
    }
}
