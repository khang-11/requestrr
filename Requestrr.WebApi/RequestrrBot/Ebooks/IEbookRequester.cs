using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public interface IEbookRequester
    {
        /// <summary>Hand one release to Prowlarr, which gives it to its download client.</summary>
        Task<bool> RequestEbookAsync(EbookRequest request, Ebook ebook);
    }
}
