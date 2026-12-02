using DSharpPlus;
using DSharpPlus.Entities;
using DSharpPlus.Exceptions;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Ebooks
{
    /// <summary>DMs each requester when their book shows up in the library (BookOrbit).</summary>
    public class PrivateMessageEbookNotifier : IEbookNotifier
    {
        private readonly DiscordClient _discordClient;
        private readonly ILogger _logger;

        public PrivateMessageEbookNotifier(DiscordClient discordClient, ILogger logger)
        {
            _discordClient = discordClient;
            _logger = logger;
        }

        public async Task<HashSet<string>> NotifyEbookAsync(IReadOnlyCollection<string> userIds, string query, string foundTitle, CancellationToken token)
        {
            var userNotified = new HashSet<string>();

            if (!_discordClient.Guilds.Any())
                return userNotified;

            var embed = new DiscordEmbedBuilder()
                .WithTitle(foundTitle)
                .WithDescription($"Added to the library — it is in BookOrbit now, and will sync to your Kobo. (requested as \"{query}\")")
                .WithFooter("Powered by Requestrr");

            foreach (var userId in userIds)
            {
                if (token.IsCancellationRequested)
                    return userNotified;

                try
                {
                    DiscordMember member = null;

                    foreach (var guild in _discordClient.Guilds.Values)
                    {
                        try
                        {
                            member = await guild.GetMemberAsync(ulong.Parse(userId));
                            break;
                        }
                        catch
                        {
                            // Not in this guild, try the next one
                        }
                    }

                    if (member != null)
                    {
                        var channel = await member.CreateDmChannelAsync();
                        await channel.SendMessageAsync($"📖 **{foundTitle}** is in the library!", embed);
                        await Task.Delay(TimeSpan.FromSeconds(1));
                    }
                    else
                    {
                        _logger.LogWarning($"Removing ebook notification for user {userId}: not found in any guild");
                    }

                    userNotified.Add(userId);
                }
                catch (UnauthorizedException)
                {
                    userNotified.Add(userId);
                    _logger.LogWarning($"Removing ebook notification [{query}] for user [{userId}]: missing DM permissions");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error sending ebook notification to user {userId}: " + ex.Message);
                }
            }

            return userNotified;
        }
    }
}
