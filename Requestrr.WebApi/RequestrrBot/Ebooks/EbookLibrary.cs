using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>One BookOrbit library an ebook request can be filed into.</summary>
    public class EbookLibrary
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>
    /// Clients that can list their destination libraries (BookOrbit). A guild
    /// configures one of these the first time /request ebook is used.
    /// </summary>
    public interface IEbookLibraryCatalog
    {
        Task<IReadOnlyList<EbookLibrary>> GetLibrariesAsync();
    }
}
