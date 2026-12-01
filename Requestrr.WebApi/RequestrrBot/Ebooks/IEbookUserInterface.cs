using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// What the ebook UX has to be able to say. Kept deliberately small next to the
    /// audiobook one: Prowlarr gives releases (not a catalogue with availability and
    /// progress), and the only follow-up the slice promises is the arrival ping.
    /// </summary>
    public interface IEbookUserInterface
    {
        /// <summary>Release picker for a search with more than one result.</summary>
        Task ShowEbookSelectionAsync(EbookRequest request, IReadOnlyList<Ebook> ebooks, string query);

        Task DisplayRequestSuccessAsync(Ebook ebook);

        Task DisplayRequestFailedAsync(Ebook ebook);

        Task WarnAlreadyAvailableAsync(Ebook ebook);

        Task WarnNoEbookFoundAsync(string query);

        Task WarnNoResultSelectedAsync();
    }
}
