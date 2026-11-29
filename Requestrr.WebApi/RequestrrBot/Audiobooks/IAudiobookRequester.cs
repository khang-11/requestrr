using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public interface IAudiobookRequester
    {
        Task<AudiobookRequestResult> RequestAudiobookAsync(AudiobookRequest request, Audiobook audiobook);
    }

    public class AudiobookRequestResult
    {
        public bool WasDenied { get; set; }
    }
}
