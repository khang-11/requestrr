using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public interface IEbookSearcher
    {
        /// <summary>Prowlarr releases for a free-text query, best (most seeded) first.</summary>
        Task<IReadOnlyList<Ebook>> SearchEbooksAsync(EbookRequest request, string query);

        /// <summary>The release behind a picker selection, from the grab cache.</summary>
        Task<Ebook> GetEbookAsync(EbookRequest request, string id);

        /// <summary>
        /// Which of these normalised queries the library already has, mapped to the
        /// title it found. Used both before a request ("already in the library") and
        /// by the notification engine (one look-up per pending query, per tick).
        /// </summary>
        Task<Dictionary<string, string>> SearchLibraryAsync(IReadOnlyCollection<string> queries, CancellationToken token, int libraryId = 0);
    }
}
