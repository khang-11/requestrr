using DSharpPlus;
using DSharpPlus.Entities;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.ChatClients.Discord;
using Requestrr.WebApi.RequestrrBot.DownloadClients;
using Requestrr.WebApi.RequestrrBot.DownloadClients.BookOrbitEbooks;
using Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks;
using Requestrr.WebApi.RequestrrBot.Notifications;
using Requestrr.WebApi.RequestrrBot.Notifications.Ebooks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>Mirrors AudiobookWorkflowFactory.</summary>
    public class EbookWorkflowFactory
    {
        private readonly DiscordSettingsProvider _settingsProvider;
        private readonly EbooksNotificationsRepository _notificationsRepository;
        private readonly ProwlarrEbookClient _prowlarrEbookClient;
        private readonly BookOrbitEbookClient _bookOrbitEbookClient;
        private readonly IEbookLibraryCatalog _libraryCatalog;
        private readonly EbookProgressWatcher _progressWatcher;

        public EbookWorkflowFactory(
            DiscordSettingsProvider settingsProvider,
            EbooksNotificationsRepository ebooksNotificationsRepository,
            ProwlarrEbookClient prowlarrEbookClient,
            BookOrbitEbookClient bookOrbitEbookClient,
            EbookProgressWatcher progressWatcher)
        {
            _settingsProvider = settingsProvider;
            _notificationsRepository = ebooksNotificationsRepository;
            _prowlarrEbookClient = prowlarrEbookClient;
            _bookOrbitEbookClient = bookOrbitEbookClient;
            _libraryCatalog = bookOrbitEbookClient as IEbookLibraryCatalog;
            _progressWatcher = progressWatcher;
        }

        public EbookRequestingWorkflow CreateRequestingWorkflow(DiscordInteraction interaction, int categoryId)
        {
            DiscordSettings settings = _settingsProvider.Provide();
            var guildId = interaction?.GuildId?.ToString();
            var library = GuildEbookLibraries.Get(guildId);

            return new EbookRequestingWorkflow(
                new EbookUserRequester(
                    interaction.User.Id.ToString(),
                    interaction.User.Username),
                categoryId,
                guildId,
                library,
                GetEbookClient<IEbookSearcher>(settings),
                GetEbookClient<IEbookRequester>(settings),
                _libraryCatalog,
                new DiscordEbookUserInterface(interaction, settings.AutomaticallyPurgeCommandMessages),
                _notificationsRepository,
                _progressWatcher);
        }

        /// <summary>The BookOrbit libraries the /request ebook-library picker offers.</summary>
        public async Task<IReadOnlyList<EbookLibrary>> GetLibrariesAsync()
        {
            return _libraryCatalog == null
                ? Array.Empty<EbookLibrary>()
                : await _libraryCatalog.GetLibrariesAsync();
        }

        /// <summary>Show the library picker for the /request ebook-library command.</summary>
        public async Task ShowLibrarySetupAsync(DiscordInteraction interaction)
        {
            DiscordSettings settings = _settingsProvider.Provide();
            var libraries = await GetLibrariesAsync();
            var userInterface = new DiscordEbookUserInterface(interaction, settings.AutomaticallyPurgeCommandMessages);
            await userInterface.ShowLibrarySetupAsync(libraries);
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

        /// <summary>The progress reporter for the configured client, or null when it has none.</summary>
        public IEbookProgressSource CreateProgressSource(DiscordSettings settings)
        {
            return GetEbookClient<IEbookProgressSource>(settings);
        }

        /// <summary>The held-import resolver for the configured client, or null.</summary>
        public IEbookRequestReview CreateReviewSource(DiscordSettings settings)
        {
            return GetEbookClient<IEbookRequestReview>(settings);
        }

        /// <summary>The release picker for the configured client, or null when it has none.</summary>
        public IEbookReleasePicker CreateReleasePicker(DiscordSettings settings)
        {
            return GetEbookClient<IEbookReleasePicker>(settings);
        }

        private T GetEbookClient<T>(DiscordSettings settings) where T : class
        {
            if (settings.EbookDownloadClient == DownloadClient.ProwlarrEbooks)
                return _prowlarrEbookClient as T;

            if (settings.EbookDownloadClient == DownloadClient.BookOrbitEbooks)
                return _bookOrbitEbookClient as T;

            throw new Exception($"Invalid configured ebook download client {settings.EbookDownloadClient}");
        }
    }
}
