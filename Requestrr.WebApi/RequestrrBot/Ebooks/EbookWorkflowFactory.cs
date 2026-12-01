using DSharpPlus;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.ChatClients.Discord;
using Requestrr.WebApi.RequestrrBot.DownloadClients;
using Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks;
using Requestrr.WebApi.RequestrrBot.Notifications;
using Requestrr.WebApi.RequestrrBot.Notifications.Ebooks;
using System;
using System.Linq;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>Mirrors AudiobookWorkflowFactory.</summary>
    public class EbookWorkflowFactory
    {
        private readonly DiscordSettingsProvider _settingsProvider;
        private readonly EbooksNotificationsRepository _notificationsRepository;
        private readonly ProwlarrEbookClient _prowlarrEbookClient;

        public EbookWorkflowFactory(
            DiscordSettingsProvider settingsProvider,
            EbooksNotificationsRepository ebooksNotificationsRepository,
            ProwlarrEbookClient prowlarrEbookClient)
        {
            _settingsProvider = settingsProvider;
            _notificationsRepository = ebooksNotificationsRepository;
            _prowlarrEbookClient = prowlarrEbookClient;
        }

        public EbookRequestingWorkflow CreateRequestingWorkflow(DiscordInteraction interaction, int categoryId)
        {
            DiscordSettings settings = _settingsProvider.Provide();

            return new EbookRequestingWorkflow(
                new EbookUserRequester(
                    interaction.User.Id.ToString(),
                    interaction.User.Username),
                categoryId,
                GetEbookClient<IEbookSearcher>(settings),
                GetEbookClient<IEbookRequester>(settings),
                new DiscordEbookUserInterface(interaction),
                _notificationsRepository);
        }

        public EbookNotificationEngine CreateEbookNotificationEngine(DiscordClient client, ILogger logger)
        {
            DiscordSettings settings = _settingsProvider.Provide();
            IEbookNotifier notifier;

            if (settings.NotificationMode == NotificationMode.PrivateMessage)
                notifier = new PrivateMessageEbookNotifier(client, logger);
            else if (settings.NotificationMode == NotificationMode.Channels)
                notifier = new ChannelEbookNotifier(client, settings.NotificationChannels.Select(x => ulong.Parse(x)).ToArray(), logger);
            else
                throw new Exception($"Could not create ebook notifier of type \"{settings.NotificationMode}\"");

            return new EbookNotificationEngine(GetEbookClient<IEbookSearcher>(settings), notifier, logger, _notificationsRepository);
        }

        private T GetEbookClient<T>(DiscordSettings settings) where T : class
        {
            if (settings.EbookDownloadClient == DownloadClient.ProwlarrEbooks)
                return _prowlarrEbookClient as T;

            throw new Exception($"Invalid configured ebook download client {settings.EbookDownloadClient}");
        }
    }
}
