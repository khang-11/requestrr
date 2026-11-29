using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public interface IAudiobookRequester
    {
        Task<AudiobookRequestResult> RequestAudiobookAsync(AudiobookRequest request, Audiobook audiobook);

        /// <summary>Releases AudioBookRequest knows for this book (Prowlarr sources).</summary>
        Task<IReadOnlyList<AudiobookSource>> GetSourcesAsync(Audiobook audiobook);

        /// <summary>Grab one specific release instead of letting ABR pick.</summary>
        Task<bool> RequestSourceAsync(Audiobook audiobook, AudiobookSource source);
    }

    public class AudiobookRequestResult
    {
        public bool WasDenied { get; set; }
    }
}
