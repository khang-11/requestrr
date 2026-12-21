using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using DSharpPlus;
using DSharpPlus.Entities;
using DSharpPlus.EventArgs;
using DSharpPlus.SlashCommands;
using DSharpPlus.SlashCommands.EventArgs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Requestrr.WebApi.Extensions;
using Requestrr.WebApi.RequestrrBot.ChatClients.Discord;
using Requestrr.WebApi.RequestrrBot.DownloadClients;
using Requestrr.WebApi.RequestrrBot.DownloadClients.Lidarr;
using Requestrr.WebApi.RequestrrBot.DownloadClients.Ombi;
using Requestrr.WebApi.RequestrrBot.DownloadClients.Overseerr;
using Requestrr.WebApi.RequestrrBot.DownloadClients.Radarr;
using Requestrr.WebApi.RequestrrBot.DownloadClients.Sonarr;
using Requestrr.WebApi.RequestrrBot.Locale;
using Requestrr.WebApi.RequestrrBot.Movies;
using Requestrr.WebApi.RequestrrBot.Music;
using Requestrr.WebApi.RequestrrBot.Notifications;
using Requestrr.WebApi.RequestrrBot.Notifications.Movies;
using Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks;
using Requestrr.WebApi.RequestrrBot.Notifications.Music;
using Requestrr.WebApi.RequestrrBot.Notifications.TvShows;
using Requestrr.WebApi.RequestrrBot.TvShows;
using Requestrr.WebApi.RequestrrBot.Approvals;
using Requestrr.WebApi.RequestrrBot.Audiobooks;
using Requestrr.WebApi.RequestrrBot.DownloadClients.AudioBookRequest;
using Requestrr.WebApi.RequestrrBot.DownloadClients.BookOrbitEbooks;
using Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks;
using Requestrr.WebApi.RequestrrBot.Ebooks;
using Requestrr.WebApi.RequestrrBot.Notifications.Ebooks;

namespace Requestrr.WebApi.RequestrrBot
{
    public class ChatBot
    {
        private DiscordClient _client;
        private MovieNotificationEngine _movieNotificationEngine;
        private TvShowNotificationEngine _tvShowNotificationEngine;
        private MusicNotificationEngine _musicNotificationEngine;
        private AudiobookNotificationEngine _audiobookNotificationEngine;
        private EbookNotificationEngine _ebookNotificationEngine;
        private readonly IServiceProvider _serviceProvider;
        private readonly ILogger<ChatBot> _logger;
        private readonly DiscordSettingsProvider _discordSettingsProvider;
        private readonly AudiobookProgressWatcher _audiobookProgressWatcher = new AudiobookProgressWatcher();
        private readonly ConcurrentBag<Func<Task>> _refreshQueue = new ConcurrentBag<Func<Task>>();
        private DiscordSettings _currentSettings = new DiscordSettings();
        private MovieWorkflowFactory _movieWorkflowFactory;
        private TvShowWorkflowFactory _tvShowWorkflowFactory;
        private MusicWorkflowFactory _musicWorkflowFactory;
        private AudiobookWorkflowFactory _audiobookWorkflowFactory;
        private EbookWorkflowFactory _ebookWorkflowFactory;
        private readonly EbookProgressWatcher _ebookProgressWatcher = new EbookProgressWatcher();
        private MovieNotificationsRepository _movieNotificationRepository = new MovieNotificationsRepository();
        private TvShowNotificationsRepository _tvShowNotificationRepository = new TvShowNotificationsRepository();
        private MusicNotificationsRepository _musicNotificationRepository = new MusicNotificationsRepository();
        private AudiobooksNotificationsRepository _audiobookNotificationRepository = new AudiobooksNotificationsRepository();
        private EbooksNotificationsRepository _ebookNotificationRepository = new EbooksNotificationsRepository();
        private RequestApprovalRepository _requestApprovalRepository = new RequestApprovalRepository();
        private OverseerrClient _overseerrClient;
        private OmbiClient _ombiDownloadClient;
        private RadarrClient _radarrDownloadClient;
        private SonarrClient _sonarrDownloadClient;
        private LidarrClient _lidarrDownloadClient;
        private AudiobookRequestClient _audiobookRequestClient;
        private ProwlarrEbookClient _prowlarrEbookClient;
        private BookOrbitEbookClient _bookOrbitEbookClient;
        private SlashCommandsExtension _slashCommands = null;
        private HashSet<ulong> _currentGuilds = new HashSet<ulong>();
        private Language _previousLanguage = Language.Current;
        private int _waitTimeout = 0;
        private static readonly Regex OverseerrRequestIdRegex = new Regex($"{Regex.Escape(DiscordConstants.OverseerrRequestIdMarker)}\\s*(\\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
        private readonly SemaphoreSlim _overseerrSyncGate = new SemaphoreSlim(1, 1);
        private const string DefaultApprovalEmojiApprove = "✅";
        private const string DefaultApprovalEmojiDeny = "❌";
        private DateTime? _socketClosedAt = null;
        private DateTime? _heartbeatSentAt = null;
        private const int UnrecoverableHeartbeatInterval = 4;
        private const int UnrecoverableDisconnectTimeoutMinutes = 10;

        public ChatBot(IServiceProvider serviceProvider, ILogger<ChatBot> logger, DiscordSettingsProvider discordSettingsProvider)
        {
            _logger = logger;
            _serviceProvider = serviceProvider;
            _discordSettingsProvider = discordSettingsProvider;
            _overseerrClient = new OverseerrClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<OverseerrClient>>(), serviceProvider.Get<OverseerrSettingsProvider>());
            _ombiDownloadClient = new OmbiClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<OmbiClient>>(), serviceProvider.Get<OmbiSettingsProvider>());
            _radarrDownloadClient = new RadarrClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<RadarrClient>>(), serviceProvider.Get<RadarrSettingsProvider>());
            _sonarrDownloadClient = new SonarrClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<SonarrClient>>(), serviceProvider.Get<SonarrSettingsProvider>());
            _lidarrDownloadClient = new LidarrClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<LidarrClient>>(), serviceProvider.Get<LidarrSettingsProvider>());
            _movieWorkflowFactory = new MovieWorkflowFactory(_discordSettingsProvider, _movieNotificationRepository, _requestApprovalRepository, _overseerrClient, _ombiDownloadClient, _radarrDownloadClient);
            _tvShowWorkflowFactory = new TvShowWorkflowFactory(serviceProvider.Get<TvShowsSettingsProvider>(), _discordSettingsProvider, _tvShowNotificationRepository, _requestApprovalRepository, _overseerrClient, _ombiDownloadClient, _sonarrDownloadClient);
            _musicWorkflowFactory = new MusicWorkflowFactory(_discordSettingsProvider, _musicNotificationRepository, _lidarrDownloadClient);
            _audiobookRequestClient = new AudiobookRequestClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<AudiobookRequestClient>>(), serviceProvider.Get<AudiobookRequestSettingsProvider>());
            _audiobookWorkflowFactory = new AudiobookWorkflowFactory(_discordSettingsProvider, _audiobookNotificationRepository, _audiobookRequestClient, _audiobookProgressWatcher);
            _prowlarrEbookClient = new ProwlarrEbookClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<ProwlarrEbookClient>>(), serviceProvider.Get<ProwlarrEbookSettingsProvider>());
            _bookOrbitEbookClient = new BookOrbitEbookClient(serviceProvider.Get<IHttpClientFactory>(), serviceProvider.Get<ILogger<BookOrbitEbookClient>>(), serviceProvider.Get<BookOrbitEbookSettingsProvider>());
            _ebookWorkflowFactory = new EbookWorkflowFactory(_discordSettingsProvider, _ebookNotificationRepository, _prowlarrEbookClient, _bookOrbitEbookClient, _ebookProgressWatcher);
        }

        public async void Start()
        {
            _ = Task.Run(async () =>
            {
                while (true)
                {
                    if (_waitTimeout > 0)
                        _waitTimeout--;
                    try
                    {
                        bool guildsChanged = false;
                        var newSettings = _discordSettingsProvider.Provide();

                        try
                        {
                            HashSet<ulong> guilds = new HashSet<ulong>(_client?.Guilds.Keys.ToArray() ?? Array.Empty<ulong>());
                            guildsChanged = !(new HashSet<ulong>(guilds).SetEquals(_currentGuilds)) && _client != null;

                            if (guildsChanged)
                            {
                                _currentGuilds.Clear();
                                _currentGuilds.UnionWith(guilds);
                            }
                        }
                        catch (System.Exception)
                        {
                            guildsChanged = false;
                        }


                        if (!_currentSettings.Equals(newSettings) || Language.Current != _previousLanguage || guildsChanged || (_client == null && _waitTimeout <= 0 && !string.IsNullOrWhiteSpace(newSettings.BotToken)))
                        {
                            var previousSettings = _currentSettings;
                            _logger.LogWarning("Bot configuration changed: restarting bot");
                            _currentSettings = newSettings;
                            _previousLanguage = Language.Current;
                            await RestartBot(previousSettings, newSettings, _currentGuilds);
                            _logger.LogWarning("Bot has been restarted.");

                            SlashCommandBuilder.CleanUp();

                            //Delay till next restart
                            if (_waitTimeout <= 0)
                                _waitTimeout = 5;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error while restarting the bot: " + ex.Message);
                    }

                    if (_client != null && _socketClosedAt.HasValue &&
                        (DateTime.UtcNow - _socketClosedAt.Value).TotalMinutes >= UnrecoverableDisconnectTimeoutMinutes)
                    {
                        _logger.LogError($"Discord bot has been disconnected for over {UnrecoverableDisconnectTimeoutMinutes} minutes without reconnecting. Exiting process to allow container restart.");
                        Environment.Exit(1);
                    }

                    if (_client != null && (DateTime.Now - _heartbeatSentAt.Value).TotalMinutes >=
                        UnrecoverableHeartbeatInterval)
                    {
                        _logger.LogError("Discord bot heartbeat has been stopped. Restarting!");
                        Environment.Exit(1);
                    }

                    await Task.Delay(5000);
                }
            });
        }

        private async Task DisposeClient()
        {
            if (_client != null)
            {
                await _client.DisconnectAsync();
                _client.Ready -= Connected;
                _client.ComponentInteractionCreated -= DiscordComponentInteractionCreatedHandler;
                _client.ModalSubmitted -= DiscordModalSubmittedHandler;
                _client.MessageReactionAdded -= DiscordMessageReactionAddedHandler;
                _client.SocketOpened -= OnSocketOpen;
                _client.SocketClosed -= OnSocketClosed;
                _client.Heartbeated -= Heartbeat;
                _client.Dispose();
            }

            if (_slashCommands != null)
            {
                _slashCommands.SlashCommandErrored -= SlashCommandErrorHandler;
                _slashCommands.Dispose();
            }
        }

        private async Task RestartBot(DiscordSettings previousSettings, DiscordSettings newSettings, HashSet<ulong> currentGuilds)
        {
            if (!string.IsNullOrEmpty(newSettings.BotToken))
            {
                if (!string.Equals(previousSettings.BotToken, newSettings.BotToken, StringComparison.OrdinalIgnoreCase) || _client == null || _slashCommands == null)
                {
                    await DisposeClient();

                    var config = new DiscordConfiguration()
                    {
                        Token = newSettings.BotToken,
                        TokenType = TokenType.Bot,
                        AutoReconnect = true,
                        MinimumLogLevel = LogLevel.Warning,
                        Intents = DiscordIntents.All,
                        ReconnectIndefinitely = true
                    };

                    _client = new DiscordClient(config);

                    _slashCommands = _client.UseSlashCommands(new SlashCommandsConfiguration
                    {
                        Services = new ServiceCollection()
                            .AddSingleton<DiscordClient>(_client)
                            .AddSingleton<ILogger>(_logger)
                            .AddSingleton<DiscordSettingsProvider>(_discordSettingsProvider)
                            .AddSingleton<MovieWorkflowFactory>(_movieWorkflowFactory)
                            .AddSingleton<TvShowWorkflowFactory>(_tvShowWorkflowFactory)
                            .AddSingleton<MusicWorkflowFactory>(_musicWorkflowFactory)
                            .AddSingleton<AudiobookWorkflowFactory>(_audiobookWorkflowFactory)
                            .AddSingleton<EbookWorkflowFactory>(_ebookWorkflowFactory)
                            .BuildServiceProvider()
                    });

                    _slashCommands.SlashCommandErrored += SlashCommandErrorHandler;

                    _client.Ready += Connected;
                    _client.ComponentInteractionCreated += DiscordComponentInteractionCreatedHandler;
                    _client.ModalSubmitted += DiscordModalSubmittedHandler;
                    _client.MessageReactionAdded += DiscordMessageReactionAddedHandler;
                    _client.SocketOpened += OnSocketOpen;
                    _client.SocketClosed += OnSocketClosed;
                    _client.Heartbeated += Heartbeat;

                    _currentGuilds = new HashSet<ulong>();

                    try
                    {
                        _heartbeatSentAt = DateTime.Now;
                        _socketClosedAt = null;
                        await _client.ConnectAsync();
                    }
                    catch (Exception ex) when (ex.InnerException is DSharpPlus.Exceptions.UnauthorizedException)
                    {
                        _logger.LogError("Discord token is incorrect, please check your token settings.");
                        _client = null;
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError($"Error connecting to Discord, error: {ex.Message}");
                        _client = null;
                    }
                }

                if (_client != null)
                {
                    if (_client.Guilds.Any())
                    {
                        try
                        {
                            await ApplyBotConfigurationAsync(newSettings);

                            var prop = _slashCommands.GetType().GetProperty("_updateList", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                            prop.SetValue(_slashCommands, new List<KeyValuePair<ulong?, Type>>());

                            var slashCommandType = SlashCommandBuilder.Build(_logger, newSettings, _serviceProvider.Get<RadarrSettingsProvider>(), _serviceProvider.Get<SonarrSettingsProvider>(), _serviceProvider.Get<OverseerrSettingsProvider>(), _serviceProvider.Get<OmbiSettingsProvider>(), _serviceProvider.Get<LidarrSettingsProvider>());

                            if (newSettings.EnableRequestsThroughDirectMessages)
                            {
                                try { _slashCommands.RegisterCommands(slashCommandType); }
                                catch (System.Exception ex) { _logger.LogError(ex, "Error while registering global slash commands: " + ex.Message); }

                                await Task.Delay(TimeSpan.FromSeconds(2));
                                
                                foreach (var guildId in _client.Guilds.Keys)
                                {
                                    try { _slashCommands.RegisterCommands<EmptySlashCommands>(guildId); }
                                    catch (System.Exception ex) { _logger.LogError(ex, $"Error while emptying guild-specific slash commands for guid {guildId}: " + ex.Message); }
                                    await Task.Delay(TimeSpan.FromSeconds(1));
                                }
                            }
                            else
                            {
                                try { _slashCommands.RegisterCommands<EmptySlashCommands>(); }
                                catch (System.Exception ex) { _logger.LogError(ex, "Error while emptying global slash commands: " + ex.Message); }
                                await Task.Delay(TimeSpan.FromSeconds(2));

                                foreach (var guildId in _client.Guilds.Keys)
                                {
                                    try { _slashCommands.RegisterCommands(slashCommandType, guildId); }
                                    catch (System.Exception ex) { _logger.LogError(ex, $"Error while registering guild-specific slash commands for guid {guildId}: " + ex.Message); }
                                    await Task.Delay(TimeSpan.FromSeconds(1));
                                }
                            }

                            await _slashCommands.RefreshCommands();
                            await Task.Delay(TimeSpan.FromMinutes(1));
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError($"Error settings up bot\n{ex.Message}");

                            await DisposeClient();
                            _client = null;
                            _slashCommands = null;

                            //Wait for about 60 seconds till trying again
                            //Could be network issue
                            _waitTimeout = 12;
                        }
                    }
                }
                else
                {
                    _logger.LogWarning("No Bot Token for Discord has been configured.");
                }
            }
        }

        private Task Heartbeat(DiscordClient client, HeartbeatEventArgs args)
        {
            _heartbeatSentAt = DateTime.Now;
            return Task.CompletedTask;
        }

        private Task OnSocketOpen(DiscordClient client, SocketEventArgs args)
        {
            _socketClosedAt = null;
            _logger.LogDebug($"Discord socket reconnected ({DateTime.Now})");
            return Task.CompletedTask;
        }

        private Task OnSocketClosed(DiscordClient client, SocketCloseEventArgs args)
        {
            _socketClosedAt = DateTime.UtcNow;
            _logger.LogDebug($"Discord socket closed (code: {args.CloseCode}): {args.CloseMessage}");
            return Task.CompletedTask;
        }

        private async Task Connected(DiscordClient client, ReadyEventArgs args)
        {
            _socketClosedAt = null;
            await ApplyBotConfigurationAsync(_currentSettings);
        }

        private async Task ApplyBotConfigurationAsync(DiscordSettings discordSettings)
        {
            try
            {
                await _client.UpdateStatusAsync(new DiscordActivity(discordSettings.StatusMessage, ActivityType.Playing));
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error update the bot's status: " + ex.Message);
            }

            try
            {
                if (_movieNotificationEngine != null)
                {
                    await _movieNotificationEngine.StopAsync();
                }

                if (_currentSettings.MovieDownloadClient != DownloadClient.Disabled && _currentSettings.NotificationMode != NotificationMode.Disabled)
                {
                    _movieNotificationEngine = _movieWorkflowFactory.CreateMovieNotificationEngine(_client, _logger);
                }

                _movieNotificationEngine?.Start();
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting movie notification engine: " + ex.Message);
            }

            try
            {
                if (_tvShowNotificationEngine != null)
                {
                    await _tvShowNotificationEngine.StopAsync();
                }

                if (_currentSettings.TvShowDownloadClient != DownloadClient.Disabled && _currentSettings.NotificationMode != NotificationMode.Disabled)
                {
                    _tvShowNotificationEngine = _tvShowWorkflowFactory.CreateTvShowNotificationEngine(_client, _logger);
                }

                _tvShowNotificationEngine?.Start();
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting tv show notification engine: " + ex.Message);
            }


            try
            {
                if (_musicNotificationEngine != null)
                {
                    await _musicNotificationEngine.StopAsync();
                }

                if (_currentSettings.MusicDownloadClient != DownloadClient.Disabled && _currentSettings.NotificationMode != NotificationMode.Disabled)
                {
                    _musicNotificationEngine = _musicWorkflowFactory.CreateMusicNotificationEngine(_client, _logger);
                }

                _musicNotificationEngine?.Start();
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting music notification engine: " + ex.Message);
            }

            try
            {
                if (_audiobookNotificationEngine != null)
                {
                    await _audiobookNotificationEngine.StopAsync();
                }

                if (_currentSettings.AudiobookDownloadClient != DownloadClient.Disabled && _currentSettings.NotificationMode != NotificationMode.Disabled)
                {
                    _audiobookNotificationEngine = _audiobookWorkflowFactory.CreateAudiobookNotificationEngine(_client, _logger);
                }

                _audiobookNotificationEngine?.Start();
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting audiobook notification engine: " + ex.Message);
            }

            try
            {
                // Live edits of the reply that asked for the audiobook, and the arrival
                // mention. Started here rather than in the factory because it needs the
                // Discord client, which only exists once the connection is up.
                if (_currentSettings.AudiobookDownloadClient != DownloadClient.Disabled)
                {
                    _audiobookProgressWatcher.Start(
                        _client,
                        _audiobookWorkflowFactory.CreateProgressSource(_currentSettings),
                        _audiobookNotificationRepository,
                        _logger);
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting audiobook progress watcher: " + ex.Message);
            }

            try
            {
                if (_ebookNotificationEngine != null)
                {
                    await _ebookNotificationEngine.StopAsync();
                }

                // Deliberately no ebook arrival DM: the message that asked for the book
                // is edited into the notification (and persisted across restarts), so a DM
                // would be a second, unwanted one. `_ebookNotificationEngine` stays null.

                // live edits of the reply that asked for the book, when the client can
                // report progress (BookOrbit can; a Prowlarr hand-off cannot)
                if (_currentSettings.EbookDownloadClient != DownloadClient.Disabled)
                    _ebookProgressWatcher.Start(_client, _ebookWorkflowFactory.CreateProgressSource(_currentSettings), _ebookNotificationRepository, _logger);
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while starting ebook notification engine: " + ex.Message);
            }

            try
            {
                await SyncPendingOverseerrApprovalsAsync();
                ScheduleOverseerrApprovalSyncRetries();
            }
            catch (System.Exception ex)
            {
                _logger.LogWarning(ex, "Error while syncing Overseerr approval messages.");
            }
        }


        /// <summary>
        /// Handles any Modal inputs form the user
        /// </summary>
        /// <param name="client"></param>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task DiscordModalSubmittedHandler(DiscordClient client, ModalSubmitEventArgs e)
        {
            try
            {
                if (e.Values.FirstOrDefault().Key.ToLower().StartsWith("mir"))
                {
                    await HandleMovieIssueModalAsync(e);
                }
                else if (e.Values.FirstOrDefault().Key.ToLower().StartsWith("tir"))
                {
                    await HandleTvShowIssueModalAsync(e);
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while handling interaction: " + ex.Message);
                await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithContent(Language.Current.Error));
            }
        }



        private async Task DiscordComponentInteractionCreatedHandler(DiscordClient client, ComponentInteractionCreateEventArgs e)
        {
            try
            {
                // DeferredMessageUpdate acknowledges without touching the message, and
                // Discord disables the clicked component until we edit - otherwise the
                // old dropdown stays live and people click it again while the (slow)
                // source query runs.
                if (!e.Id.ToLower().Contains("modal"))
                    await e.Interaction.CreateResponseAsync(InteractionResponseType.DeferredMessageUpdate);

                var authorId = ulong.Parse(e.Id.Split("/").Skip(1).First());

                if (e.User.Id == authorId)
                {
                    if (e.Id.ToLower().StartsWith("mr"))
                    {
                        await HandleMovieRequestAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("mir"))
                    {
                        await HandleMovieIssueAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("mnr"))
                    {
                        await CreateMovieNotificationWorkflow(e)
                            .AddNotificationAsync(e.Id.Split("/").Skip(1).First(), int.Parse(e.Id.Split("/").Last()));
                    }
                    else if (e.Id.ToLower().StartsWith("tr") || e.Id.ToLower().StartsWith("ts"))
                    {
                        await HandleTvRequestAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("tir"))
                    {
                        await HandleTvIssueRequestAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("tnr"))
                    {
                        var splitValues = e.Id.Split("/").Skip(1).ToArray();
                        var userId = splitValues[0];
                        var tvDbId = int.Parse(splitValues[1]);
                        var seasonType = splitValues[2];
                        var seasonNumber = splitValues[3];

                        await CreateTvShowNotificationWorkflow(e)
                            .AddNotificationAsync(userId, tvDbId, seasonType, int.Parse(seasonNumber));
                    }
                    else if (e.Id.ToLower().StartsWith("mur"))
                    {
                        await HandleMusicRequestAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("munr"))
                    {
                        await CreateMusicNotificationWorkflow(e)
                            .AddNotificationArtistAsync(e.Id.Split("/").Skip(1).First(), e.Id.Split("/").Last());
                    }
                    else if (e.Id.ToLower().StartsWith("ebg/"))
                    {
                        // a release picked for a request BookOrbit handed back
                        await HandleEbookReleasePickAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("ebf/"))
                    {
                        // "file it anyway" on a held import
                        await HandleEbookHeldImportAsync(e, file: true);
                    }
                    else if (e.Id.ToLower().StartsWith("ebd/"))
                    {
                        // "try another release" on a held import
                        await HandleEbookHeldImportAsync(e, file: false);
                    }
                    else if (e.Id.ToLower().StartsWith("ebl/"))
                    {
                        await HandleEbookLibraryPickAsync(e);
                    }
                    else if (e.Id.ToLower().StartsWith("ebs"))
                    {
                        var parts = e.Id.Split("/").Skip(1).ToArray();
                        var categoryId = int.Parse(parts[1]);

                        if (e.Values != null && e.Values.Any())
                        {
                            await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder()
                                .WithContent("📥 Sending the request to BookOrbit…"));

                            await CreateEbookRequestWorkFlow(e, categoryId).HandleSelectionAsync(e.Values.Single());
                        }
                    }
                    else if (e.Id.ToLower().StartsWith("aunr"))
                    {
                        var splitValues = e.Id.Split("/").Skip(1).ToArray();
                        await CreateAudiobookNotificationWorkflow(e)
                            .AddNotificationAudiobookAsync(splitValues[0], splitValues[1]);
                    }
                    else if (e.Id.ToLower().StartsWith("auss"))
            {
                var parts = e.Id.Split("/").Skip(1).ToArray();
                var categoryId = int.Parse(parts[1]);
                var asin = parts[2];

                if (e.Values != null && e.Values.Any() && int.TryParse(e.Values.Single(), out var index))
                {
                    await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder()
                        .WithContent("📥 Queuing that release…"));

                    await CreateAudiobookRequestWorkFlow(e, categoryId).RequestSourceAsync(asin, index);
                }
            }
            else if (e.Id.ToLower().StartsWith("aur"))
                    {
                        await HandleAudiobookRequestAsync(e);
                    }
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while handling interaction: " + ex.Message);
                await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder().WithContent(Language.Current.Error));
            }
        }

        private async Task DiscordMessageReactionAddedHandler(DiscordClient client, MessageReactionAddEventArgs e)
        {
            try
            {
                if (e.User == null || e.User.IsBot || _currentSettings == null)
                {
                    return;
                }

                if (_currentSettings.RequestApprovalAdminRoleIds == null || !_currentSettings.RequestApprovalAdminRoleIds.Any())
                {
                    return;
                }

                var isAdmin = false;
                try
                {
                    var guild = e.Guild ?? e.Channel?.Guild;
                    if (guild != null)
                    {
                        var member = await guild.GetMemberAsync(e.User.Id);
                        if (member?.Roles != null)
                        {
                            isAdmin = member.Roles.Any(x => _currentSettings.RequestApprovalAdminRoleIds.Contains(x.Id.ToString()));
                        }
                    }
                }
                catch
                {
                    isAdmin = false;
                }

                if (!isAdmin)
                {
                    return;
                }

                var message = e.Message;
                if (message == null && e.Channel != null)
                {
                    try
                    {
                        var messageIdProperty = e.GetType().GetProperty("MessageId");
                        if (messageIdProperty != null)
                        {
                            var messageIdValue = messageIdProperty.GetValue(e);
                            if (messageIdValue is ulong messageId)
                            {
                                message = await e.Channel.GetMessageAsync(messageId);
                            }
                        }
                    }
                    catch
                    {
                        return;
                    }
                }
                else if (message != null && message.Author == null && e.Channel != null)
                {
                    try
                    {
                        message = await e.Channel.GetMessageAsync(message.Id);
                    }
                    catch
                    {
                        return;
                    }
                }
                if (message == null || message.Author == null || client.CurrentUser == null || message.Author.Id != client.CurrentUser.Id)
                {
                    return;
                }

                if (!TryGetOverseerrRequestId(message, out var requestId))
                {
                    return;
                }

                var emojiName = e.Emoji?.Name ?? string.Empty;
                if (IsApproveEmoji(emojiName))
                {
                    await HandleOverseerrRequestDecisionAsync(message, requestId, true);
                }
                else if (IsDenyEmoji(emojiName))
                {
                    await HandleOverseerrRequestDecisionAsync(message, requestId, false);
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while handling reaction: " + ex.Message);
            }
        }

        private async Task HandleOverseerrRequestDecisionAsync(DiscordMessage message, int requestId, bool approved)
        {
            try
            {
                var existingStatus = await TryGetOverseerrRequestStatusAsync(requestId);
                if (existingStatus.HasValue && existingStatus.Value != OverseerrClient.MediaRequestStatus.PENDING)
                {
                    await UpdateMessagesFromExistingStatusAsync(message, requestId, existingStatus.Value);
                    return;
                }

                if (approved)
                {
                    await _overseerrClient.ApproveRequestAsync(requestId);
                }
                else
                {
                    await _overseerrClient.DeclineRequestAsync(requestId);
                }

                var approvalRecord = _requestApprovalRepository.GetSnapshot(requestId);
                if (approvalRecord != null && approvalRecord.Messages.Any())
                {
                    await UpdateApprovalMessagesAsync(approvalRecord, approved);
                    _requestApprovalRepository.Remove(requestId);
                }
                else
                {
                    await UpdateApprovalMessageAsync(message, approved, IsAdminChannel(message.ChannelId));
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, $"Error while updating Overseerr request {requestId}: " + ex.Message);
            }
        }

        private async Task UpdateApprovalMessagesAsync(RequestApprovalRecord record, bool approved)
        {
            foreach (var messageRef in record.Messages)
            {
                try
                {
                    var channel = await _client.GetChannelAsync(messageRef.ChannelId);
                    if (channel == null)
                    {
                        if (messageRef.IsDirectMessage)
                        {
                            await TryUpdateRequesterDmAsync(record, messageRef, approved);
                        }
                        continue;
                    }

                    DiscordMessage message = null;
                    try
                    {
                        message = await channel.GetMessageAsync(messageRef.MessageId);
                    }
                    catch (NullReferenceException)
                    {
                        if (messageRef.IsDirectMessage)
                        {
                            await TryUpdateRequesterDmAsync(record, messageRef, approved);
                        }
                        continue;
                    }
                    if (message == null)
                    {
                        if (messageRef.IsDirectMessage)
                        {
                            await TryUpdateRequesterDmAsync(record, messageRef, approved);
                        }
                        continue;
                    }

                    await UpdateApprovalMessageAsync(message, approved, messageRef.IsAdmin, record.RequesterUsername);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Error while updating approval message {messageRef.MessageId}.");
                }
            }
        }

        private async Task TryUpdateRequesterDmAsync(RequestApprovalRecord record, RequestApprovalMessageReference messageRef, bool approved)
        {
            if (messageRef == null || !messageRef.IsDirectMessage)
            {
                return;
            }

            if (record == null || record.RequesterUserId == 0)
            {
                return;
            }

            try
            {
                DiscordMember member = null;
                foreach (var guild in _client.Guilds.Values)
                {
                    try
                    {
                        member = await guild.GetMemberAsync(record.RequesterUserId);
                        break;
                    }
                    catch
                    {
                        // Ignore and keep searching other guilds
                    }
                }

                if (member == null)
                {
                    return;
                }

                var dm = await member.CreateDmChannelAsync();

                DiscordMessage message = null;
                try
                {
                    message = await dm.GetMessageAsync(messageRef.MessageId);
                }
                catch (DSharpPlus.Exceptions.NotFoundException)
                {
                    var statusMessage = approved ? Language.Current.DiscordCommandRequestApproved : Language.Current.DiscordCommandRequestDenied;
                    await dm.SendMessageAsync(statusMessage);
                    return;
                }

                if (message == null)
                {
                    return;
                }

                await UpdateApprovalMessageAsync(message, approved, messageRef.IsAdmin, record.RequesterUsername);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Error while updating DM approval message {messageRef.MessageId}.");
            }
        }

        private async Task UpdateApprovalMessageAsync(DiscordMessage message, bool approved, bool isAdminMessage, string requesterUsername = "")
        {
            var statusMessage = approved ? Language.Current.DiscordCommandRequestApproved : Language.Current.DiscordCommandRequestDenied;
            var content = isAdminMessage
                ? Language.Current.DiscordCommandRequestAdminSummary
                    .ReplaceTokens(LanguageTokens.AuthorUsername, requesterUsername ?? string.Empty)
                    .ReplaceTokens(LanguageTokens.RequestStatus, statusMessage)
                : statusMessage;

            var builder = new DiscordMessageBuilder().WithContent(content);
            foreach (var embed in message.Embeds)
            {
                builder.AddEmbed(embed);
            }

            await message.ModifyAsync(builder);
            await message.DeleteAllReactionsAsync();
        }

        private bool IsAdminChannel(ulong channelId)
        {
            if (_currentSettings?.RequestApprovalAdminChannelIds == null || !_currentSettings.RequestApprovalAdminChannelIds.Any())
            {
                return false;
            }

            foreach (var adminChannelId in _currentSettings.RequestApprovalAdminChannelIds)
            {
                if (ulong.TryParse(adminChannelId, out var parsedChannelId) && parsedChannelId == channelId)
                {
                    return true;
                }
            }

            return false;
        }

        private async Task SyncPendingOverseerrApprovalsAsync()
        {
            if (_currentSettings.MovieDownloadClient != DownloadClient.Overseerr && _currentSettings.TvShowDownloadClient != DownloadClient.Overseerr)
            {
                return;
            }

            if (!await _overseerrSyncGate.WaitAsync(0))
            {
                return;
            }

            List<RequestApprovalRecord> records;
            try
            {
                records = _requestApprovalRepository.GetAllSnapshots();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error while loading approval records.");
                _overseerrSyncGate.Release();
                return;
            }

            if (records == null || records.Count == 0)
            {
                _overseerrSyncGate.Release();
                return;
            }

            foreach (var record in records)
            {
                try
                {
                    var status = await _overseerrClient.TryGetRequestStatusAsync(record.RequestId);
                    if (!status.HasValue)
                    {
                        continue;
                    }

                    if (status.Value == OverseerrClient.MediaRequestStatus.PENDING)
                    {
                        var pendingDecision = await TryGetPendingDecisionFromMessagesAsync(record);
                        if (pendingDecision.HasValue)
                        {
                            if (pendingDecision.Value)
                            {
                                await _overseerrClient.ApproveRequestAsync(record.RequestId);
                            }
                            else
                            {
                                await _overseerrClient.DeclineRequestAsync(record.RequestId);
                            }

                            await UpdateApprovalMessagesAsync(record, pendingDecision.Value);
                            _requestApprovalRepository.Remove(record.RequestId);
                        }

                        continue;
                    }

                    var approved = status.Value == OverseerrClient.MediaRequestStatus.APPROVED;
                    if (record.Messages != null && record.Messages.Any())
                    {
                        await UpdateApprovalMessagesAsync(record, approved);
                    }

                    _requestApprovalRepository.Remove(record.RequestId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Error while syncing Overseerr request {record.RequestId}.");
                }
            }

            _overseerrSyncGate.Release();
        }

        private async Task<bool?> TryGetPendingDecisionFromMessagesAsync(RequestApprovalRecord record)
        {
            if (record?.Messages == null || !record.Messages.Any())
            {
                return null;
            }

            foreach (var messageRef in record.Messages.OrderByDescending(x => x.IsAdmin))
            {
                try
                {
                    var channel = await _client.GetChannelAsync(messageRef.ChannelId);
                    if (channel == null)
                    {
                        continue;
                    }

                    var message = await channel.GetMessageAsync(messageRef.MessageId);
                    if (message == null)
                    {
                        continue;
                    }

                    var reactions = message.Reactions ?? Array.Empty<DiscordReaction>();
                    var hasApprove = reactions.Any(x => IsApproveEmoji(x.Emoji?.Name ?? string.Empty) && x.Count > 0);
                    var hasDeny = reactions.Any(x => IsDenyEmoji(x.Emoji?.Name ?? string.Empty) && x.Count > 0);

                    if (hasApprove && hasDeny)
                    {
                        return null;
                    }

                    if (hasApprove)
                    {
                        return true;
                    }

                    if (hasDeny)
                    {
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, $"Error while checking reactions for approval message {messageRef.MessageId}.");
                }
            }

            return null;
        }

        private void ScheduleOverseerrApprovalSyncRetries()
        {
            _ = Task.Run(async () =>
            {
                var delays = new[]
                {
                    TimeSpan.FromSeconds(30),
                    TimeSpan.FromMinutes(2),
                    TimeSpan.FromMinutes(5)
                };

                foreach (var delay in delays)
                {
                    await Task.Delay(delay);
                    try
                    {
                        await SyncPendingOverseerrApprovalsAsync();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error while retrying Overseerr approval sync.");
                    }
                }
            });
        }

        private async Task<OverseerrClient.MediaRequestStatus?> TryGetOverseerrRequestStatusAsync(int requestId)
        {
            try
            {
                return await _overseerrClient.TryGetRequestStatusAsync(requestId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, $"Error while checking Overseerr request {requestId} status.");
                return null;
            }
        }

        private async Task UpdateMessagesFromExistingStatusAsync(DiscordMessage message, int requestId, OverseerrClient.MediaRequestStatus status)
        {
            var approved = status == OverseerrClient.MediaRequestStatus.APPROVED;
            var approvalRecord = _requestApprovalRepository.GetSnapshot(requestId);
            if (approvalRecord != null && approvalRecord.Messages.Any())
            {
                await UpdateApprovalMessagesAsync(approvalRecord, approved);
                _requestApprovalRepository.Remove(requestId);
            }
            else
            {
                await UpdateApprovalMessageAsync(message, approved, IsAdminChannel(message.ChannelId));
            }
        }

        private static bool TryGetOverseerrRequestId(DiscordMessage message, out int requestId)
        {
            requestId = 0;
            var content = message.Content ?? string.Empty;
            var footerText = message.Embeds.FirstOrDefault()?.Footer?.Text ?? string.Empty;
            var match = OverseerrRequestIdRegex.Match(content);
            if (!match.Success)
            {
                match = OverseerrRequestIdRegex.Match(footerText);
            }
            return match.Success && int.TryParse(match.Groups[1].Value, out requestId);
        }

        private bool IsApproveEmoji(string emojiName)
        {
            return string.Equals(emojiName, GetApprovalEmojiApprove(), StringComparison.Ordinal);
        }

        private bool IsDenyEmoji(string emojiName)
        {
            return string.Equals(emojiName, GetApprovalEmojiDeny(), StringComparison.Ordinal);
        }

        private string GetApprovalEmojiApprove()
        {
            if (!string.IsNullOrWhiteSpace(_currentSettings?.RequestApprovalEmojiApprove))
            {
                return _currentSettings.RequestApprovalEmojiApprove.Trim();
            }

            return DefaultApprovalEmojiApprove;
        }

        private string GetApprovalEmojiDeny()
        {
            if (!string.IsNullOrWhiteSpace(_currentSettings?.RequestApprovalEmojiDeny))
            {
                return _currentSettings.RequestApprovalEmojiDeny.Trim();
            }

            return DefaultApprovalEmojiDeny;
        }

        private async Task SlashCommandErrorHandler(SlashCommandsExtension extension, SlashCommandErrorEventArgs args)
        {
            try
            {
                if (args.Exception is SlashExecutionChecksFailedException slex)
                {
                    foreach (var check in slex.FailedChecks)
                        if (check is RequireChannelsAttribute requireChannelAttribute)
                            await args.Context.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral(true).WithContent(Language.Current.DiscordCommandNotAvailableInChannel));
                        else if (check is RequireRolesAttribute requireRoleAttribute)
                            await args.Context.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral(true).WithContent(Language.Current.DiscordCommandMissingRoles));
                        else
                            await args.Context.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, new DiscordInteractionResponseBuilder().AsEphemeral(true).WithContent(Language.Current.DiscordCommandUnknownPrecondition));
                }
            }
            catch (System.Exception ex)
            {
                _logger.LogError(ex, "Error while handling interaction error: " + ex.Message);
            }
        }

        private async Task HandleMovieRequestAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("mrs"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    await CreateMovieRequestWorkFlow(e, int.Parse(e.Values.Single().Split("/").First()))
                        .HandleMovieSelectionAsync(int.Parse(e.Values.Single().Split("/").Last()));
                }
            }
            else if (e.Id.ToLower().StartsWith("mrc"))
            {
                var categoryId = int.Parse(e.Id.Split("/").Skip(2).First());

                await CreateMovieRequestWorkFlow(e, categoryId)
                    .RequestMovieAsync(int.Parse(e.Id.Split("/").Last()));
            }
        }


        /// <summary>
        /// Handles the request back to the user for an issue
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleMovieIssueAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("mirs"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    string[] values = e.Values.Single().Split("/");
                    string category = values[0];
                    string movie = values[1];
                    string issue = values.Length >= 3 ? values[2] : string.Empty;

                    await CreateMovieIssueWorkFlow(e, int.Parse(category))
                        .HandleIssueMovieSelectionAsync(int.Parse(movie), issue);
                }
            }
            else if (e.Id.ToLower().StartsWith("mirb"))
            {
                //Pull out the details form the message link
                string[] values = e.Id.Split("/");
                string category = values[2];
                string movie = values[3];
                string issue = values[4];

                await CreateMovieIssueWorkFlow(e, int.Parse(category))
                    .HandleIssueMovieSendModalAsync(int.Parse(movie), issue);
            }
        }


        /// <summary>
        /// Handle the modal input form the user connected to issues
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleMovieIssueModalAsync(ModalSubmitEventArgs e)
        {
            KeyValuePair<string, string> firstTextbox = e.Values.FirstOrDefault();

            if (firstTextbox.Key.ToLower().StartsWith("mirc"))
            {
                string[] values = firstTextbox.Key.Split("/");
                string category = values[2];

                await CreateMovieIssueWorkFlow(e, int.Parse(category))
                    .SubmitIssueMovieModalReadAsync(firstTextbox);
            }
        }


        private async Task HandleTvRequestAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("trs"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    await CreateTvShowRequestWorkFlow(e, int.Parse(e.Values.Single().Split("/").First()))
                        .HandleTvShowSelectionAsync(int.Parse(e.Values.Single().Split("/").Last()));
                }
            }
            else if (e.Id.ToLower().StartsWith("tss"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    var splitValues = e.Values.Single().Split("/");
                    var categoryId = int.Parse(splitValues[0]);
                    var tvDbId = int.Parse(splitValues[1]);
                    var seasonNumber = int.Parse(splitValues[2]);

                    await CreateTvShowRequestWorkFlow(e, categoryId)
                        .HandleSeasonSelectionAsync(tvDbId, seasonNumber);
                }
            }
            else if (e.Id.ToLower().StartsWith("trc"))
            {
                var splitValues = e.Id.Split("/").Skip(2).ToArray();
                var categoryId = int.Parse(splitValues[0]);
                var tvDbId = int.Parse(splitValues[1]);
                var seasonNumber = int.Parse(splitValues[2]);

                await CreateTvShowRequestWorkFlow(e, categoryId)
                    .RequestSeasonSelectionAsync(tvDbId, seasonNumber);
            }
        }


        /// <summary>
        /// Handles issue responces
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleTvIssueRequestAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("tirss"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    var values = e.Id.Split("/");
                    var category = values[2];
                    var tvShow = values[3];
                    var issue = values.Length > 4 ? values[4] : string.Empty;
                    var episodeNumber = values.Length > 5 ? int.Parse(values[5]) : -1;
                    var seasonNumber = int.Parse(e.Values.Single());

                    if (issue == "0")
                    {
                        issue = string.Empty;
                    }

                    if (seasonNumber == 0)
                    {
                        episodeNumber = -1;
                    }

                    await CreateTvShowIssueWorkFlow(e, int.Parse(category))
                        .HandleIssueTvSelectionAsync(int.Parse(tvShow), issue, seasonNumber, episodeNumber);
                }
            }
            else if (e.Id.ToLower().StartsWith("tirse"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    var values = e.Id.Split("/");
                    var category = values[2];
                    var tvShow = values[3];
                    var issue = values.Length > 4 ? values[4] : string.Empty;
                    var seasonNumber = values.Length > 5 ? int.Parse(values[5]) : 0;
                    var episodeNumber = int.Parse(e.Values.Single());

                    if (issue == "0")
                    {
                        issue = string.Empty;
                    }

                    if (seasonNumber == 0)
                    {
                        episodeNumber = -1;
                    }

                    await CreateTvShowIssueWorkFlow(e, int.Parse(category))
                        .HandleIssueTvSelectionAsync(int.Parse(tvShow), issue, seasonNumber, episodeNumber);
                }
            }
            else if (e.Id.ToLower().StartsWith("tirs"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    var selectedValue = e.Values.Single();

                    if (selectedValue.Contains("/"))
                    {
                        string[] values = selectedValue.Split("/");
                        string category = values[0];
                        string tvShow = values[1];
                        string issue = values.Length >= 3 ? values[2] : string.Empty;

                        await CreateTvShowIssueWorkFlow(e, int.Parse(category)).HandleIssueTvSelectionAsync(int.Parse(tvShow), issue);
                    }
                    else
                    {
                        var values = e.Id.Split("/");
                        var category = values[2];
                        var tvShow = values[3];
                        var seasonNumber = values.Length > 4 ? int.Parse(values[4]) : 0;
                        var episodeNumber = values.Length > 5 ? int.Parse(values[5]) : -1;

                        if (seasonNumber == 0)
                        {
                            episodeNumber = -1;
                        }

                        await CreateTvShowIssueWorkFlow(e, int.Parse(category))
                            .HandleIssueTvSelectionAsync(int.Parse(tvShow), selectedValue, seasonNumber, episodeNumber);
                    }
                }
            }
            else if (e.Id.ToLower().StartsWith("tirb"))
            {
                //Pull out the details form the message link
                string[] values = e.Id.Split("/");
                string category = values[2];
                string tvShow = values[3];
                string issue = values[4];
                int seasonNumber = values.Length > 5 ? int.Parse(values[5]) : -1;
                int episodeNumber = values.Length > 6 ? int.Parse(values[6]) : -1;

                await CreateTvShowIssueWorkFlow(e, int.Parse(category))
                    .HandleIssueTvShowSendModalAsync(int.Parse(tvShow), issue, seasonNumber, episodeNumber);
            }
        }


        /// <summary>
        /// Handle the modal input form the user connected to issues
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleTvShowIssueModalAsync(ModalSubmitEventArgs e)
        {
            KeyValuePair<string, string> firstTextbox = e.Values.FirstOrDefault();

            if (firstTextbox.Key.ToLower().StartsWith("tirc"))
            {
                string[] values = firstTextbox.Key.Split("/");
                string category = values[2];

                await CreateTvShowIssueWorkFlow(e, int.Parse(category))
                    .SubmitIssueTvShowModalReadAsync(firstTextbox);
            }
        }



        /// <summary>
        /// Handles audiobook requests coming in (select menu "AuRS", request button "AuRC")
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleAudiobookRequestAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("aurs"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder()
                        .WithContent("🔎 Checking releases — the first lookup for a book can take ~30s."));

                    await CreateAudiobookRequestWorkFlow(e, int.Parse(e.Values.Single().Split("/").First()))
                        .HandleAudiobookSelectionAsync(e.Values.Single().Split("/").Last());
                }
            }
            else if (e.Id.ToLower().StartsWith("aurc"))
            {
                await e.Interaction.EditOriginalResponseAsync(new DiscordWebhookBuilder()
                    .WithContent("📥 Sending the request…"));

                var categoryId = int.Parse(e.Id.Split("/").Skip(2).First());

                await CreateAudiobookRequestWorkFlow(e, categoryId)
                    .RequestAudiobookAsync(e.Id.Split("/").Last());
            }
        }


        /// <summary>
        /// Returns the Audiobooks requesting workflow
        /// </summary>
        /// <param name="e"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        private AudiobookRequestingWorkflow CreateAudiobookRequestWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _audiobookWorkflowFactory.CreateRequestingWorkflow(e.Interaction, categoryId);
        }


        /// <summary>
        /// Put text on the message a component interaction came from.
        ///
        /// Nothing here acknowledges the interaction: `DiscordComponentInteractionCreatedHandler`
        /// has already answered it with `DeferredMessageUpdate` before dispatching, so a
        /// second acknowledgement returns 400 ("already acknowledged") and surfaces as
        /// Requestrr's generic "An unexpected error occurred". Every other handler in this
        /// file only edits — that is the pattern.
        /// </summary>
        private async Task EditInteractionAsync(ComponentInteractionCreateEventArgs e, string content, DiscordComponent[] components = null)
        {
            var builder = new DiscordWebhookBuilder().WithContent(content);

            if (components != null && components.Length > 0)
                builder.AddComponents(components);

            try
            {
                await e.Interaction.EditOriginalResponseAsync(builder);
            }
            catch (Exception ex) when (e.Message != null)
            {
                _logger.LogWarning(ex, "editing the interaction response failed; editing the message instead");
                await e.Message.ModifyAsync(content);
            }
        }

        /// <summary>
        /// Answer a held import from Discord: file it anyway, or discard it and go back
        /// to picking a release. Both are BookOrbit moderation actions, which is why the
        /// bot's API key carries manage_book_requests.
        /// </summary>
        private async Task HandleEbookHeldImportAsync(ComponentInteractionCreateEventArgs e, bool file)
        {
            var parts = e.Id.Split('/');
            var queryId = parts.Length > 2 ? parts[2] : null;
            var hasQuery = Ebooks.EbookProgressWatcher.TryGetQuery(queryId, out var query, out var libraryId);

            IEbookRequestReview review = null;
            try
            {
                review = _ebookWorkflowFactory.CreateReviewSource(_currentSettings);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ebook review source unavailable");
            }

            if (review == null || !hasQuery || string.IsNullOrWhiteSpace(query))
            {
                await EditInteractionAsync(e, "That review is no longer open — ask me again.");
                return;
            }

            await EditInteractionAsync(e, file ? "📥 Filing it…" : "🔄 Discarding it…");

            var result = file
                ? await review.FileHeldImportAsync(query, libraryId)
                : await review.DiscardHeldImportAsync(query, libraryId);

            if (result == null || !result.Ok)
            {
                await EditInteractionAsync(e, $"Could not do that ({result?.Detail ?? "no answer from BookOrbit"}). Ask me again.");
                return;
            }

            var mention = ulong.TryParse(parts.Length > 1 ? parts[1] : null, out _)
                ? $"<@{parts[1]}> "
                : string.Empty;

            if (file)
            {
                await EditInteractionAsync(e, $"{mention}📚 **{result.Title ?? query}** is in the library — enjoy!");
                return;
            }

            // discarded: straight back to the release picker for a second opinion
            var picker = _ebookWorkflowFactory.CreateReleasePicker(_currentSettings);
            var releases = picker == null ? null : await picker.GetReleasesAsync(query, libraryId);

            if (releases == null || releases.Count == 0)
            {
                await EditInteractionAsync(e, $"{mention}the held copy was discarded, and the source has no other release for it.");
                return;
            }

            var options = releases.Take(5).Select((release, index) => new DiscordSelectComponentOption(
                $"{index + 1}. {release.Title}".Length > 100 ? $"{index + 1}. {release.Title}".Substring(0, 97) + "..." : $"{index + 1}. {release.Title}",
                release.Id,
                DescribeRelease(release))).ToList();

            await EditInteractionAsync(e, $"{mention}🔄 Discarded. Pick another release:",
                new DiscordComponent[] { new DiscordSelectComponent($"Ebg/{parts[1]}", "Pick a release", options) });
        }

        private static string DescribeRelease(Requestrr.WebApi.RequestrrBot.Ebooks.EbookRelease release)
        {
            var parts = new[] { release.Score > 0 ? $"{release.Score} pts" : null, release.Format, release.Language }
                .Where(part => !string.IsNullOrWhiteSpace(part));
            var description = string.Join(" · ", parts);
            return description.Length <= 100 ? description : description.Substring(0, 97) + "...";
        }


        /// <summary>
        /// Grab the release picked from a hand-back picker, then resume the live
        /// progress edits on this same message.
        /// </summary>
        private async Task HandleEbookReleasePickAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Values == null || !e.Values.Any())
                return;

            if (e.Values == null || !e.Values.Any())
            {
                // a select that arrived without a choice: show it again rather than fail
                await EditInteractionAsync(e, "Nothing was picked — run the search again.");
                return;
            }

            await EditInteractionAsync(e, "📥 Starting the download…");

            IEbookReleasePicker picker;
            try
            {
                picker = _ebookWorkflowFactory.CreateReleasePicker(_currentSettings);
            }
            catch (Exception ex)
            {
                // _currentSettings is default-initialised until the bot applies its
                // configuration, so a click during a restart used to land here as an
                // exception and surface as "an unexpected error occurred".
                _logger.LogWarning(ex, "ebook release picker unavailable");
                picker = null;
            }

            if (picker == null)
            {
                await EditInteractionAsync(e, "The ebook client is not ready yet (the bot is starting) — try again in a moment.");
                return;
            }

            var result = await picker.GrabReleaseAsync(e.Values.First());

            if (result == null || !result.Ok)
            {
                await EditInteractionAsync(e, "Could not start that download — ask me to search again.");
                return;
            }

            var hasRequester = ulong.TryParse(e.Id.Split("/").Skip(1).FirstOrDefault(), out var requester);
            var mention = hasRequester ? $"<@{requester}> " : string.Empty;

            // Edit the message itself, not the interaction's webhook: the webhook route is
            // only good while the interaction token is, and a slow grab can outlive a
            // retried one.
            await EditInteractionAsync(e, $"{mention}📥 **{result.Title}** — downloading (this message keeps you posted)");

            if (hasRequester)
            {
                // The picker watch was forgotten when the message was shown; a release
                // picked from it starts a fresh arrival watch, so restore the entry too.
                _ebookNotificationRepository.AddNotification(requester.ToString(), result.Query, result.LibraryId);
                _ebookProgressWatcher.Track(e.Channel.Id, e.Message.Id, result.Query, requester, result.LibraryId);
            }
        }

        /// <summary>
        /// Save the BookOrbit library picked for this Discord server. Only someone
        /// with Manage Server (or the owner) may pick, checked again on the click so a
        /// stale picker cannot be used by someone who lost the permission.
        /// </summary>
        private async Task HandleEbookLibraryPickAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Guild == null || e.Values == null || !e.Values.Any())
                return;

            var member = await e.Guild.GetMemberAsync(e.User.Id);
            if (member == null || !(member.IsOwner || member.Permissions.HasFlag(Permissions.ManageGuild)))
            {
                await EditInteractionAsync(e, "Only someone with the **Manage Server** permission can choose this server's library.");
                return;
            }

            if (!int.TryParse(e.Values.First(), out var libraryId))
            {
                await EditInteractionAsync(e, "That library is no longer available — run `/request ebook-library` again.");
                return;
            }

            var libraries = await _ebookWorkflowFactory.GetLibrariesAsync();
            var library = libraries.FirstOrDefault(candidate => candidate.Id == libraryId);

            if (library == null)
            {
                await EditInteractionAsync(e, "That library no longer exists in BookOrbit — run `/request ebook-library` again.");
                return;
            }

            GuildEbookLibraries.Set(e.Guild.Id.ToString(), library.Id, library.Name);

            await EditInteractionAsync(e, $"✅ Ebook requests in this server now go to **{library.Name}**. Run `/request ebook` again to request a book.");
        }


        /// <summary>
        /// Returns the Ebooks requesting workflow
        /// </summary>
        private EbookRequestingWorkflow CreateEbookRequestWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _ebookWorkflowFactory.CreateRequestingWorkflow(e.Interaction, categoryId);
        }


        private IAudiobookNotificationWorkflow CreateAudiobookNotificationWorkflow(ComponentInteractionCreateEventArgs e)
        {
            return _audiobookWorkflowFactory.CreateNotificationWorkflow(e.Interaction);
        }


        /// <summary>
        /// Handles requests for music artist coming in
        /// </summary>
        /// <param name="e"></param>
        /// <returns></returns>
        private async Task HandleMusicRequestAsync(ComponentInteractionCreateEventArgs e)
        {
            if (e.Id.ToLower().StartsWith("mursa"))
            {
                if (e.Values != null && e.Values.Any())
                {
                    await CreateMusicRequestWorkFlow(e, int.Parse(e.Values.Single().Split("/").First()))
                        .HandleMusicArtistSelectionAsync(e.Values.Single().Split("/").Last());
                }
            }
            else if (e.Id.ToLower().StartsWith("murca"))
            {
                var categoryId = int.Parse(e.Id.Split("/").Skip(2).First());

                await CreateMusicRequestWorkFlow(e, categoryId)
                    .RequestMusicArtistAsync(e.Id.Split("/").Last());
            }
        }



        /// <summary>
        /// Returns Music Requesting workflow
        /// </summary>
        /// <param name="e"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        private MusicRequestingWorkflow CreateMusicRequestWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _musicWorkflowFactory.CreateRequestingWorkflow(e.Interaction, categoryId);
        }



        private MovieRequestingWorkflow CreateMovieRequestWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _movieWorkflowFactory
                .CreateRequestingWorkflow(e.Interaction, categoryId);
        }


        /// <summary>
        /// Used to connect the movie issue workflow
        /// </summary>
        /// <param name="e"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        private MovieIssueWorkflow CreateMovieIssueWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _movieWorkflowFactory
                .CreateIssueWorkflow(e.Interaction, categoryId);
        }


        private MovieIssueWorkflow CreateMovieIssueWorkFlow(ModalSubmitEventArgs e, int categoryId)
        {
            return _movieWorkflowFactory
                .CreateIssueWorkflow(e.Interaction, categoryId);
        }


        private IMovieNotificationWorkflow CreateMovieNotificationWorkflow(ComponentInteractionCreateEventArgs e)
        {
            return _movieWorkflowFactory
                .CreateNotificationWorkflow(e.Interaction);
        }

        private TvShowRequestingWorkflow CreateTvShowRequestWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _tvShowWorkflowFactory
                .CreateRequestingWorkflow(e.Interaction, categoryId);
        }


        private IMusicNotificationWorkflow CreateMusicNotificationWorkflow(ComponentInteractionCreateEventArgs e)
        {
            return _musicWorkflowFactory
                .CreateNotificationWorkflow(e.Interaction);
        }


        /// <summary>
        /// Returns a Workflow for creating issues
        /// </summary>
        /// <param name="e"></param>
        /// <param name="categoryId"></param>
        /// <returns></returns>
        private TvShowIssueWorkflow CreateTvShowIssueWorkFlow(ComponentInteractionCreateEventArgs e, int categoryId)
        {
            return _tvShowWorkflowFactory
                .CreateIssueWorkflow(e.Interaction, categoryId);
        }

        private TvShowIssueWorkflow CreateTvShowIssueWorkFlow(ModalSubmitEventArgs e, int categoryId)
        {
            return _tvShowWorkflowFactory
                .CreateIssueWorkflow(e.Interaction, categoryId);
        }


        private ITvShowNotificationWorkflow CreateTvShowNotificationWorkflow(ComponentInteractionCreateEventArgs e)
        {
            return _tvShowWorkflowFactory
                .CreateNotificationWorkflow(e.Interaction);
        }
    }
}
