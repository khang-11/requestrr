using DSharpPlus;
using DSharpPlus.Entities;
using DSharpPlus.Exceptions;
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
    /// <summary>DMs each requester when their audiobook shows up (NotificationMode = PrivateMessages).</summary>
    public class PrivateMessageAudiobookNotifier : IAudiobookNotifier
    {
        private readonly DiscordClient _discordClient;
        private readonly ILogger _logger;

        public PrivateMessageAudiobookNotifier(DiscordClient discordClient, ILogger logger)
        {
            _discordClient = discordClient;
            _logger = logger;
        }

        public async Task<HashSet<string>> NotifyAudiobookAsync(IReadOnlyCollection<string> userIds, Audiobook audiobook, CancellationToken token)
        {
            var userNotified = new HashSet<string>();

            if (!_discordClient.Guilds.Any())
                return userNotified;

            foreach (string userId in userIds)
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
                        await channel.SendMessageAsync(
                            Language.Current.DiscordNotificationAudiobookDM.ReplaceTokens(audiobook),
                            DiscordAudiobookUserInterface.GenerateAudiobookDetails(audiobook));
                        await Task.Delay(TimeSpan.FromSeconds(1));
                    }
                    else
                    {
                        _logger.LogWarning($"Removing audiobook notification for user {userId}: not found in any guild");
                    }

                    userNotified.Add(userId);
                }
                catch (UnauthorizedException)
                {
                    // DMs closed: stop trying for this user
                    userNotified.Add(userId);
                    _logger.LogWarning($"Removing audiobook notification [{audiobook.Asin}] for user [{userId}]: missing DM permissions");
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, $"Error sending audiobook notification to user {userId}: " + ex.Message);
                }
            }

            return userNotified;
        }
    }
}
