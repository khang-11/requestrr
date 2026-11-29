using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public interface IAudiobookUserInterface
    {
        Task ShowAudiobookSelection(AudiobookRequest request, IReadOnlyList<Audiobook> audiobooks);
        Task WarnNoAudiobookFoundAsync(string query);

        Task DisplayAudiobookDetailsAsync(AudiobookRequest request, Audiobook audiobook);
        Task DisplayAudiobookRequestDeniedAsync(Audiobook audiobook);
        Task DisplayAudiobookRequestSuccessAsync(Audiobook audiobook);

        Task WarnAudiobookAlreadyAvailableAsync(Audiobook audiobook);
        Task WarnAudiobookAlreadyRequestedAsync(Audiobook audiobook);

        Task ShowSourceSelection(AudiobookRequest request, Audiobook audiobook, IReadOnlyList<AudiobookSource> sources);
        Task WarnNoSourcesAsync(Audiobook audiobook);
        Task DisplaySourceRequestSuccessAsync(Audiobook audiobook, AudiobookSource source);
        Task DisplaySourceRequestFailedAsync(Audiobook audiobook);

        Task AskForNotificationAudiobookRequestAsync(Audiobook audiobook);
        Task WarnAudiobookUnavailableAndAlreadyHasNotificationAsync(Audiobook audiobook);
        Task DisplayNotificationAudiobookSuccessAsync(Audiobook audiobook);
    }
}
