using DSharpPlus;
using DSharpPlus.Entities;
using Requestrr.WebApi.RequestrrBot.Audiobooks;
using Requestrr.WebApi.RequestrrBot.Locale;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.ChatClients.Discord
{
    /// <summary>
    /// Audiobook UX, matching the Movies/Music slices: one message edited in
    /// place, select menu for the results, buttons for request / notify-me.
    ///
    /// Component IDs (ChatBot routes on the lowercased prefix):
    ///   AuRS/{userId}/{categoryId}          select menu, values are categoryId/asin
    ///   AuRC/{userId}/{categoryId}/{asin}   request this audiobook
    ///   AuNR/{userId}/{asin}                notify me when it lands
    /// </summary>
    public class DiscordAudiobookUserInterface : IAudiobookUserInterface
    {
        private const string SelectPrefix = "AuRS";
        private const string RequestPrefix = "AuRC";
        private const string NotifyPrefix = "AuNR";
        private const string SourcePrefix = "AuSS";

        private readonly DiscordInteraction _interactionContext;

        public DiscordAudiobookUserInterface(DiscordInteraction interactionContext, IAudiobookSearcher audiobookSearcher)
        {
            _interactionContext = interactionContext;
        }

        public async Task ShowAudiobookSelection(AudiobookRequest request, IReadOnlyList<Audiobook> audiobooks)
        {
            var options = audiobooks
                .Take(5)
                .Select((x, index) => new DiscordSelectComponentOption(
                    $"{index + 1}. {GetOptionLabel(x)}",
                    $"{request.CategoryId}/{x.Asin}",
                    GetOptionDescription(x)))
                .ToList();

            var select = new DiscordSelectComponent(
                $"{SelectPrefix}/{_interactionContext.User.Id}/{request.CategoryId}",
                LimitStringSize(Language.Current.DiscordCommandAudiobookRequestHelpDropdown),
                options);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookRequestHelp)
                    .AddComponents(select));
        }

        public async Task DisplayAudiobookDetailsAsync(AudiobookRequest request, Audiobook audiobook)
        {
            var requestButton = new DiscordButtonComponent(
                ButtonStyle.Primary,
                $"{RequestPrefix}/{_interactionContext.User.Id}/{request.CategoryId}/{audiobook.Asin}",
                Language.Current.DiscordCommandRequestButton);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookRequestConfirm)
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(requestButton));
        }

        public async Task DisplayAudiobookRequestSuccessAsync(Audiobook audiobook)
        {
            var successButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", Language.Current.DiscordCommandRequestButtonSuccess);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookRequestSuccess.ReplaceTokens(audiobook))
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(successButton));

            try
            {
                var message = await _interactionContext.GetOriginalResponseAsync();
                Watcher?.Track(message.ChannelId, message.Id, audiobook.Asin, _interactionContext.User.Id);
            }
            catch
            {
                // Editing later is a nicety; never fail the request over it.
            }
        }

        public async Task DisplayAudiobookRequestDeniedAsync(Audiobook audiobook)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent(Language.Current.DiscordCommandAudiobookRequestDenied.ReplaceTokens(audiobook)));
        }

        public async Task WarnAudiobookAlreadyAvailableAsync(Audiobook audiobook)
        {
            var availableButton = new DiscordButtonComponent(ButtonStyle.Primary, "0/1/0", Language.Current.DiscordCommandAvailableButton, true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookAlreadyAvailable.ReplaceTokens(audiobook))
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(availableButton));
        }

        public async Task WarnAudiobookAlreadyRequestedAsync(Audiobook audiobook)
        {
            var requestedButton = new DiscordButtonComponent(ButtonStyle.Primary, "0/1/0", Language.Current.DiscordCommandRequestedButton, true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(
                        $"{Language.Current.DiscordCommandAudiobookAlreadyRequested.ReplaceTokens(audiobook)} ({DescribeProgress(audiobook)})")
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(requestedButton));

            // Something is downloading for this book, so keep the reply live instead of
            // showing a frozen percentage snapshot.
            try
            {
                var message = await _interactionContext.GetOriginalResponseAsync();
                Watcher?.Track(message.ChannelId, message.Id, audiobook.Asin, _interactionContext.User.Id);
            }
            catch
            {
                // Editing later is a nicety; never fail the response over it.
            }
        }

        /// <summary>
        /// Releases for a book, ordered by seeders, so a dead torrent is visible
        /// before it is grabbed. Option values are indexes into that list; the
        /// workflow re-reads the list (AudioBookRequest caches it).
        /// </summary>
        public async Task ShowSourceSelection(AudiobookRequest request, Audiobook audiobook, IReadOnlyList<AudiobookSource> sources)
        {
            var options = sources
                .Take(15)
                .Select((x, index) => new DiscordSelectComponentOption(
                    $"{index + 1}. {GetSourceLabel(x)}",
                    index.ToString(),
                    GetSourceDescription(x)))
                .ToList();

            var select = new DiscordSelectComponent(
                $"{SourcePrefix}/{_interactionContext.User.Id}/{request.CategoryId}/{audiobook.Asin}",
                LimitStringSize($"Pick a release for {audiobook.Title}"),
                options);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"**{audiobook.Title}** — choose a release (seeders/leechers · size · year):")
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(select));
        }

        /// <summary>Set by the workflow so the progress watcher can edit this message.</summary>
        public static AudiobookProgressWatcher Watcher { get; set; }

        public async Task DisplaySourceRequestSuccessAsync(Audiobook audiobook, AudiobookSource source)
        {
            var successButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", Language.Current.DiscordCommandRequestButtonSuccess);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"Downloading **{LimitStringSize(source.Title, 120)}** ({source.Seeders} seeders). I'll ping you when it's in the library.")
                    .AddComponents(successButton));

            // Without this the promise above is a lie: the reply never changes and the
            // arrival is only ever a DM.
            try
            {
                var message = await _interactionContext.GetOriginalResponseAsync();
                Watcher?.Track(message.ChannelId, message.Id, audiobook.Asin, _interactionContext.User.Id);
            }
            catch
            {
                // Editing later is a nicety; never fail the request over it.
            }
        }

        public async Task DisplaySourceRequestFailedAsync(Audiobook audiobook)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent($"Could not start that download for **{audiobook.Title}** — try another release."));
        }

        public async Task WarnNoSourcesAsync(Audiobook audiobook)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent($"No releases available for **{audiobook.Title}** right now."));
        }

        public async Task AskForNotificationAudiobookRequestAsync(Audiobook audiobook)
        {
            var notifyButton = new DiscordButtonComponent(
                ButtonStyle.Primary,
                $"{NotifyPrefix}/{_interactionContext.User.Id}/{audiobook.Asin}",
                Language.Current.DiscordCommandNotifyMe,
                false,
                new DiscordComponentEmoji(DiscordEmoji.FromUnicode("🔔")));

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookNotificationRequest.ReplaceTokens(audiobook))
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(notifyButton));
        }

        public async Task WarnAudiobookUnavailableAndAlreadyHasNotificationAsync(Audiobook audiobook)
        {
            var notifyButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", Language.Current.DiscordCommandNotifyMeSuccess, true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookAlreadyRequestedNotified.ReplaceTokens(audiobook))
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(notifyButton));
        }

        public async Task DisplayNotificationAudiobookSuccessAsync(Audiobook audiobook)
        {
            var notifyButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", Language.Current.DiscordCommandNotifyMeSuccess, true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent(Language.Current.DiscordCommandAudiobookNotificationSuccess.ReplaceTokens(audiobook))
                    .AddEmbed(GenerateAudiobookDetails(audiobook))
                    .AddComponents(notifyButton));
        }

        public async Task WarnNoAudiobookFoundAsync(string query)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent(Language.Current.DiscordCommandAudiobookNotFound.ReplaceTokens(LanguageTokens.AudiobookTitle, query)));
        }

        public static DiscordEmbed GenerateAudiobookDetails(Audiobook audiobook)
        {
            var embedBuilder = new DiscordEmbedBuilder()
                .WithTitle(audiobook.Title)
                .WithTimestamp(DateTime.Now)
                .WithFooter("Powered by Requestrr");

            if (!string.IsNullOrWhiteSpace(audiobook.Author))
                embedBuilder.AddField($"__{Language.Current.DiscordEmbedAudiobookAuthor}__", audiobook.Author, true);

            if (!string.IsNullOrWhiteSpace(audiobook.Narrator))
                embedBuilder.AddField($"__{Language.Current.DiscordEmbedAudiobookNarrator}__", audiobook.Narrator, true);

            if (audiobook.RuntimeMinutes > 0)
                embedBuilder.AddField($"__{Language.Current.DiscordEmbedAudiobookLength}__", $"{Math.Round(audiobook.RuntimeMinutes / 60.0, 1)}h", true);

            if (!string.IsNullOrWhiteSpace(audiobook.ReleaseDate))
                embedBuilder.AddField($"__{Language.Current.DiscordEmbedAudiobookReleased}__", audiobook.ReleaseDate.Length > 10 ? audiobook.ReleaseDate.Substring(0, 10) : audiobook.ReleaseDate, true);

            if (!string.IsNullOrWhiteSpace(audiobook.Overview))
                embedBuilder.WithDescription(audiobook.Overview.Length > 255 ? audiobook.Overview.Substring(0, 255) + "(...)" : audiobook.Overview);

            if (!string.IsNullOrWhiteSpace(audiobook.CoverUrl) && audiobook.CoverUrl.StartsWith("http", StringComparison.InvariantCultureIgnoreCase))
                embedBuilder.WithThumbnail(audiobook.CoverUrl);

            return embedBuilder.Build();
        }

        private static string GetOptionLabel(Audiobook audiobook)
        {
            var label = audiobook.Title;

            if (!string.IsNullOrWhiteSpace(audiobook.Author))
                label = $"{label} — {audiobook.Author}";

            return LimitStringSize(label);
        }

        private static string GetOptionDescription(Audiobook audiobook)
        {
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(audiobook.Narrator))
                parts.Add($"Read by {audiobook.Narrator}");

            if (audiobook.Available)
                parts.Add("already in library");
            else if (audiobook.Requested)
                parts.Add(DescribeProgress(audiobook));

            return LimitStringSize(string.Join(" · ", parts));
        }

        private static string GetSourceLabel(AudiobookSource source)
        {
            var year = source.Published != null && source.Published.Length >= 4 ? source.Published.Substring(0, 4) : "?";
            return $"{source.Seeders}S/{source.Leechers}L · {source.SizeMiB:0} MiB · {year} · {source.Indexer}";
        }

        private static string GetSourceDescription(AudiobookSource source)
        {
            return LimitStringSize($"{source.Title}", 95);
        }

        private static string DescribeProgress(Audiobook audiobook)
        {
            var percent = audiobook.DownloadProgress.HasValue
                ? (int)Math.Round(audiobook.DownloadProgress.Value * 100)
                : 0;

            return audiobook.DownloadState switch
            {
                "downloading" => $"downloading {percent}%",
                "complete" => "downloaded, waiting for the library scan",
                "queued" => "queued for download",
                "error" => "download failed",
                _ => "already requested",
            };
        }

        private static string LimitStringSize(string value, int max = 95)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return value.Length <= max ? value : value.Substring(0, max - 3) + "...";
        }
    }
}
