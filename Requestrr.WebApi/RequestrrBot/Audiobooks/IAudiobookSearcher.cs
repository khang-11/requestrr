using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public interface IAudiobookSearcher
    {
        Task<IReadOnlyList<Audiobook>> SearchAudiobooksAsync(AudiobookRequest request, string query);
        Task<Audiobook> GetAudiobookAsync(AudiobookRequest request, string asin);

        Task<Dictionary<string, Audiobook>> SearchAvailableAudiobooksAsync(HashSet<string> asins, CancellationToken token);
    }
}
