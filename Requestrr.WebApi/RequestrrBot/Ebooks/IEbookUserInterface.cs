using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>The message an ebook request was answered in, so it can be edited later.</summary>
    public class EbookMessageRef
    {
        public ulong ChannelId { get; set; }
        public ulong MessageId { get; set; }
    }

    /// <summary>
    /// What the ebook UX has to be able to say. Kept deliberately small next to the
    /// audiobook one: the only follow-up the slice promises is the arrival ping.
    /// </summary>
    public interface IEbookUserInterface
    {
        /// <summary>Send the first "searching" response of a slash command.</summary>
        Task BeginSearchAsync();

        /// <summary>Pick (or explain who can pick) this server's BookOrbit library.</summary>
        Task ShowLibrarySetupAsync(IReadOnlyList<EbookLibrary> libraries);

        /// <summary>The slash command was used somewhere with no Discord server.</summary>
        Task WarnNoGuildAsync();

        /// <summary>Release picker for a search with more than one result.</summary>
        Task ShowEbookSelectionAsync(EbookRequest request, IReadOnlyList<Ebook> ebooks, string query);

        /// <summary>Show the request was accepted, and return the message to keep updating.</summary>
        Task<EbookMessageRef> DisplayRequestSuccessAsync(Ebook ebook);

        Task DisplayRequestFailedAsync(Ebook ebook);

        Task WarnAlreadyAvailableAsync(Ebook ebook);

        Task WarnNoEbookFoundAsync(string query);

        Task WarnNoResultSelectedAsync();
    }
}
