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
    /// Ebook UX: one message edited in place, a select menu of books, then the
    /// request result. Fewer screens than the audiobook slice on purpose — the only
    /// follow-up is the "it's in the library" ping.
    ///
    /// What the options show depends on the client behind it: a release-based one
    /// (Prowlarr) has seeders and a size, a catalogue-backed one (BookOrbit) has the
    /// author, the year and the metadata provider it came from. The description
    /// therefore only shows the figures a client actually filled in.
    ///
    /// Component id (ChatBot routes on the lowercased prefix):
    ///   EbS/{userId}/{categoryId}   select menu; each value is a cached result id
    /// </summary>
    public class DiscordEbookUserInterface : IEbookUserInterface
    {
        private const string SelectPrefix = "EbS";
        private const string LibraryPrefix = "EbL";

        private readonly DiscordInteraction _interactionContext;
        private readonly bool _ephemeral;
        private bool _isFirstResponse;

        public DiscordEbookUserInterface(DiscordInteraction interactionContext, bool ephemeral = false)
        {
            _interactionContext = interactionContext;
            _ephemeral = ephemeral;
            // A slash command has not been answered yet; a component interaction was
            // already acknowledged with DeferredMessageUpdate by ChatBot.
            _isFirstResponse = interactionContext.Type == InteractionType.ApplicationCommand;
        }

        public async Task BeginSearchAsync()
        {
            if (!_isFirstResponse)
            {
                await _interactionContext.EditOriginalResponseAsync(
                    new DiscordWebhookBuilder().WithContent("🔎 Searching…"));
                return;
            }

            _isFirstResponse = false;
            await _interactionContext.CreateResponseAsync(
                InteractionResponseType.ChannelMessageWithSource,
                new DiscordInteractionResponseBuilder().AsEphemeral(_ephemeral).WithContent("🔎 Searching…"));
        }

        public async Task ShowLibrarySetupAsync(IReadOnlyList<EbookLibrary> libraries)
        {
            if (_interactionContext.Guild == null)
            {
                await RespondSetupAsync("Ebook requests need a Discord server — run `/request ebook` there so its library can be configured.", null);
                return;
            }

            var canConfigure = false;
            try
            {
                var member = await _interactionContext.Guild.GetMemberAsync(_interactionContext.User.Id);
                canConfigure = member != null && (member.IsOwner || member.Permissions.HasFlag(Permissions.ManageGuild));
            }
            catch
            {
                canConfigure = false;
            }

            if (!canConfigure)
            {
                await RespondSetupAsync(
                    "This server has no ebook library configured yet. Someone with the **Manage Server** permission needs to run `/request ebook` or `/request ebook-library` first.",
                    null);
                return;
            }

            if (libraries == null || libraries.Count == 0)
            {
                await RespondSetupAsync(
                    "No BookOrbit libraries were returned — check that the bot's BookOrbit API key works, then try again.",
                    null);
                return;
            }

            var options = libraries.Take(25)
                .Select(library => new DiscordSelectComponentOption(library.Name, library.Id.ToString(), $"Library #{library.Id}"))
                .ToList();

            var select = new DiscordSelectComponent(
                $"{LibraryPrefix}/{_interactionContext.User.Id}",
                "Choose the library for this server",
                options);

            await RespondSetupAsync(
                "Choose the BookOrbit library this server's ebook requests should go into:",
                new DiscordComponent[] { select });
        }

        public async Task WarnNoGuildAsync()
        {
            await RespondSetupAsync("Ebook requests need a Discord server — run `/request ebook` there so its library can be configured.", null);
        }

        private async Task RespondSetupAsync(string content, DiscordComponent[] components)
        {
            if (_isFirstResponse)
            {
                _isFirstResponse = false;
                var builder = new DiscordInteractionResponseBuilder().AsEphemeral(true).WithContent(content);
                if (components != null && components.Length > 0)
                    builder.AddComponents(components);

                await _interactionContext.CreateResponseAsync(InteractionResponseType.ChannelMessageWithSource, builder);
                return;
            }

            var webhook = new DiscordWebhookBuilder().WithContent(content);
            if (components != null && components.Length > 0)
                webhook.AddComponents(components);

            await _interactionContext.EditOriginalResponseAsync(webhook);
        }

        public async Task ShowEbookSelectionAsync(EbookRequest request, IReadOnlyList<Ebook> ebooks, string query)
        {
            var options = ebooks
                .Take(5)
                .Select((ebook, index) => new DiscordSelectComponentOption(
                    GetOptionLabel(ebook, index),
                    ebook.Id,
                    GetOptionDescription(ebook)))
                .ToList();

            var select = new DiscordSelectComponent(
                $"{SelectPrefix}/{_interactionContext.User.Id}/{request.CategoryId}",
                LimitStringSize($"Pick a release for \"{query}\""),
                options);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"**{ebooks.Count} result(s)** for \"{query}\" — {GetResultHint(ebooks)}:")
                    .AddComponents(select));
        }

        public async Task<EbookMessageRef> DisplayRequestSuccessAsync(Ebook ebook)
        {
            var successButton = new DiscordButtonComponent(ButtonStyle.Success, "0/1/0", "Requested", true);

            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"📥 Requested **{LimitStringSize(ebook.Title, 120)}** — looking for a release "
                        + "(this message keeps you posted).")
                    .AddComponents(successButton));

            // Edit this same message as the request progresses, so the answer stays in
            // one place instead of turning into a DM later. The button is dropped in
            // the edits; a stale "Requested" pill next to live progress reads badly.
            try
            {
                var message = await _interactionContext.GetOriginalResponseAsync();

                return message == null
                    ? null
                    : new EbookMessageRef { ChannelId = message.ChannelId, MessageId = message.Id };
            }
            catch (Exception exception)
            {
                // An interaction response that cannot be read back just means no live
                // progress; the arrival DM still fires.
                System.Diagnostics.Debug.WriteLine($"could not read back the ebook response: {exception.Message}");
                return null;
            }
        }

        public async Task DisplayRequestFailedAsync(Ebook ebook)
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder()
                    .WithContent($"Could not request **{LimitStringSize(ebook.Title, 120)}** — the ebook service refused it. Try a new search."));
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
                    .WithContent($"No ebook found for **{LimitStringSize(query, 90)}**.\n"
                        + "Try the title without a subtitle or series, or the author's name as well."));
        }

        public async Task WarnNoResultSelectedAsync()
        {
            await _interactionContext.EditOriginalResponseAsync(
                new DiscordWebhookBuilder().WithContent("That search result has expired — run the command again to get fresh releases."));
        }

        /// <summary>
        /// The title alone is ambiguous for a common title like "Divergent" (iTunes has
        /// a Sarah Davids record before Veronica Roth's), so carry the author on the
        /// main label where it cannot be missed.
        /// </summary>
        private static string GetOptionLabel(Ebook ebook, int index)
        {
            var label = $"{index + 1}. {ebook.Title}";

            if (!string.IsNullOrWhiteSpace(ebook.Authors))
                label += $" — {ebook.Authors}";

            return LimitStringSize(label);
        }

        private static string GetOptionDescription(Ebook ebook)
        {
            var parts = new List<string>();

            // A catalogue result has an author and a year; a release has its swarm.
            if (!string.IsNullOrWhiteSpace(ebook.Authors))
                parts.Add(LimitStringSize(ebook.Authors, 45));

            if (!string.IsNullOrWhiteSpace(ebook.Year) && ebook.Year != "?")
                parts.Add(ebook.Year);

            if (ebook.Seeders > 0)
                parts.Add($"{ebook.Seeders}S/{ebook.Leechers}L");

            if (ebook.SizeMiB >= 1)
                parts.Add($"{ebook.SizeMiB:0} MiB");

            if (!string.IsNullOrWhiteSpace(ebook.Indexer))
                parts.Add(ebook.Indexer);

            if (ebook.Available)
                parts.Add("already in library");

            return LimitStringSize(string.Join(" · ", parts));
        }

        /// <summary>The header hint: what the numbers after each title mean for this client.</summary>
        private static string GetResultHint(IReadOnlyList<Ebook> ebooks)
        {
            var eb = ebooks.FirstOrDefault();

            if (eb != null && !string.IsNullOrWhiteSpace(eb.Authors))
                return "author · year · source";

            return "seeders/leechers · size · indexer";
        }

        private static string LimitStringSize(string value, int max = 95)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            return value.Length <= max ? value : value.Substring(0, max - 3) + "...";
        }
    }
}
