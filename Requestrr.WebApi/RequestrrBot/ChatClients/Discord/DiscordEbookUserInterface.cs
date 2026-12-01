using DSharpPlus;
using DSharpPlus.Entities;
using Requestrr.WebApi.RequestrrBot.Ebooks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.ChatClients.Discord
{
    /// <summary>
    /// Ebook UX: one message edited in place, a select menu of releases, then the
    /// grab result. Fewer screens than the audiobook slice on purpose — there is no
    /// catalogue, no availability state and no download progress to show, and the
    /// only follow-up is the "it's in the library" ping.
    ///
    /// Component id (ChatBot routes on the lowercased prefix):
    ///   EbS/{userId}/{categoryId}   select menu; each value is a Prowlarr release guid
    /// </summary>
    public class DiscordEbookUserInterface : IEbookUserInterface
    {
        private const string SelectPrefix = "EbS";

        private readonly DiscordInteraction _interactionContext;

        public DiscordEbookUserInterface(DiscordInteraction interactionContext)
        {
            _interactionContext = interactionContext;
        }

        public async Task ShowEbookSelectionAsync(EbookRequest request, IReadOnlyList<Ebook> ebooks, string query)
        {
            var options = ebooks
                .Take(5)
                .Select((ebook, index) => new DiscordSelectComponentOption(
                    $"{index + 1}. {LimitStringSize(ebook.Title)}",
                    ebook.Id,
                    GetOptionDescription(ebook)))
                .ToList();

            var select = new DiscordSelectComponent(
                $"{SelectPrefix}/{_interactionContext.User.Id}/{request.CategoryId}",
                LimitStringSize($"Pick a release for \"{query}\""),
                options);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"**{ebooks.Count} release(s)** for \"{query}\" — seeders/leechers · size · indexer:")
                    .AddComponents(select));
        }

        public async Task DisplayRequestSuccessAsync(Ebook ebook)
        {
            var successButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", "Requested", true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"📥 Downloading **{LimitStringSize(ebook.Title, 120)}** ({ebook.Seeders} seeders). "
                        + "It is imported into Calibre-Web when the download finishes, and I'll DM you once it is in the library.")
                    .AddComponents(successButton));
        }

        public async Task DisplayRequestFailedAsync(Ebook ebook)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"Could not grab **{LimitStringSize(ebook.Title, 120)}** — Prowlarr refused it. Try a new search."));
        }

        public async Task WarnAlreadyAvailableAsync(Ebook ebook)
        {
            var availableButton = new DiscordButtonComponent(ButtonStyle.Primary, "0/1/0", "In library", true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"📚 **{LimitStringSize(ebook.Title, 120)}** looks like it is already in the library.")
                    .AddComponents(availableButton));
        }

        public async Task WarnNoEbookFoundAsync(string query)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"No ebook releases found for **{LimitStringSize(query, 90)}**.\n"
                        + "Prowlarr only searches the indexers it has configured — if the book is missing, an ebook indexer may be needed."));
        }

        public async Task WarnNoResultSelectedAsync()
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent("That search result has expired — run the command again to get fresh releases."));
        }

        private static string GetOptionDescription(Ebook ebook)
        {
            var description = $"{ebook.Seeders}S/{ebook.Leechers}L · {ebook.SizeMiB:0} MiB · {ebook.Indexer}";

            if (ebook.Available)
                description += " · already in library";

            return LimitStringSize(description);
        }

        private static string LimitStringSize(string value, int max = 95)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return value.Length <= max ? value : value.Substring(0, max - 3) + "...";
        }
    }
}
