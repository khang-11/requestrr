using DSharpPlus;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.ChatClients.Discord;
using Requestrr.WebApi.RequestrrBot.DownloadClients;
using Requestrr.WebApi.RequestrrBot.DownloadClients.AudioBookRequest;
using Requestrr.WebApi.RequestrrBot.Notifications;
using Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks;
using System;
using System.Linq;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>Mirrors MusicWorkflowFactory.</summary>
    public class AudiobookWorkflowFactory
    {
        private readonly DiscordSettingsProvider _settingsProvider;
        private readonly AudiobooksNotificationsRepository _notificationsRepository;
        private readonly AudiobookRequestClient _audiobookRequestClient;
        private readonly AudiobookProgressWatcher _progressWatcher;

        public AudiobookWorkflowFactory(
            DiscordSettingsProvider settingsProvider,
            AudiobooksNotificationsRepository audiobooksNotificationsRepository,
            AudiobookRequestClient audiobookRequestClient,
            AudiobookProgressWatcher progressWatcher = null)
        {
            _progressWatcher = progressWatcher;
            _settingsProvider = settingsProvider;
            _notificationsRepository = audiobooksNotificationsRepository;
            _audiobookRequestClient = audiobookRequestClient;
        }

        public AudiobookRequestingWorkflow CreateRequestingWorkflow(DiscordInteraction interaction, int categoryId)
        {
            DiscordSettings settings = _settingsProvider.Provide();

            // Let the success message keep updating itself while the download runs.
            if (settings.AudiobookDownloadClient == DownloadClient.AudioBookRequest && DiscordAudiobookUserInterface.Watcher == null)
                DiscordAudiobookUserInterface.Watcher = _progressWatcher;

            return new AudiobookRequestingWorkflow(
                new AudiobookUserRequester(
                    interaction.User.Id.ToString(),
                    interaction.User.Username),
                categoryId,
                GetAudiobookClient<IAudiobookSearcher>(settings),
                GetAudiobookClient<IAudiobookRequester>(settings),
                new DiscordAudiobookUserInterface(interaction, GetAudiobookClient<IAudiobookSearcher>(settings)),
                CreateNotificationWorkflow(interaction, settings));
        }

        /// <summary>
        /// The searcher the progress watcher polls. Only valid for a client that reports
        /// progress; the caller checks the download client is enabled first, because
        /// GetAudiobookClient throws for Disabled.
        /// </summary>
        public IAudiobookSearcher CreateProgressSource(DiscordSettings settings)
        {
            return GetAudiobookClient<IAudiobookSearcher>(settings);
        }

        public IAudiobookNotificationWorkflow CreateNotificationWorkflow(DiscordInteraction interaction)
        {
            DiscordSettings settings = _settingsProvider.Provide();
            return CreateNotificationWorkflow(interaction, settings);
        }

        public AudiobookNotificationEngine CreateAudiobookNotificationEngine(DiscordClient client, ILogger logger)
        {
            DiscordSettings settings = _settingsProvider.Provide();
            IAudiobookNotifier notifier;

            if (settings.NotificationMode == NotificationMode.PrivateMessage)
                notifier = new PrivateMessageAudiobookNotifier(client, logger);
            else if (settings.NotificationMode == NotificationMode.Channels)
                notifier = new ChannelAudiobookNotifier(client, settings.NotificationChannels.Select(x => ulong.Parse(x)).ToArray(), logger);
            else
                throw new Exception($"Could not create audiobook notifier of type \"{settings.NotificationMode}\"");

            return new AudiobookNotificationEngine(GetAudiobookClient<IAudiobookSearcher>(settings), notifier, logger, _notificationsRepository);
        }

        private IAudiobookNotificationWorkflow CreateNotificationWorkflow(DiscordInteraction interaction, DiscordSettings settings)
        {
            var userInterface = new DiscordAudiobookUserInterface(interaction, GetAudiobookClient<IAudiobookSearcher>(settings));

            if (settings.NotificationMode == NotificationMode.Disabled)
                return new DisabledAudiobookNotificationWorkflow();

            return new AudiobookNotificationWorkflow(_notificationsRepository, userInterface, GetAudiobookClient<IAudiobookSearcher>(settings), settings.AutomaticallyNotifyRequesters);
        }

        private T GetAudiobookClient<T>(DiscordSettings settings) where T : class
        {
            if (settings.AudiobookDownloadClient == DownloadClient.AudioBookRequest)
                return _audiobookRequestClient as T;

            throw new Exception($"Invalid configured audiobook download client {settings.AudiobookDownloadClient}");
        }
    }
}
