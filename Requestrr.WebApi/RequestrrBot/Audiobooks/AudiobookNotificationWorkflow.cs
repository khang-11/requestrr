using Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public class AudiobookNotificationWorkflow : IAudiobookNotificationWorkflow
    {
        private readonly AudiobooksNotificationsRepository _notificationsRepository;
        private readonly IAudiobookUserInterface _userInterface;
        private readonly IAudiobookSearcher _audiobookSearcher;
        private readonly bool _automaticNotificationForNewRequests;

        public AudiobookNotificationWorkflow(
            AudiobooksNotificationsRepository audiobooksNotificationsRepository,
            IAudiobookUserInterface userInterface,
            IAudiobookSearcher audiobookSearcher,
            bool automaticNotificationForNewRequests)
        {
            _notificationsRepository = audiobooksNotificationsRepository;
            _userInterface = userInterface;
            _audiobookSearcher = audiobookSearcher;
            _automaticNotificationForNewRequests = automaticNotificationForNewRequests;
        }

        public Task NotifyForNewRequestAsync(string userId, Audiobook audiobook)
        {
            if (_automaticNotificationForNewRequests)
                _notificationsRepository.AddNotification(userId, audiobook.Asin);

            return Task.CompletedTask;
        }

        public async Task NotifyForExistingRequestAsync(string userId, Audiobook audiobook)
        {
            if (_notificationsRepository.HasNotification(userId, audiobook.Asin))
                await _userInterface.WarnAudiobookUnavailableAndAlreadyHasNotificationAsync(audiobook);
            else
                await _userInterface.AskForNotificationAudiobookRequestAsync(audiobook);
        }

        public async Task AddNotificationAudiobookAsync(string userId, string asin)
        {
            Audiobook audiobook = await _audiobookSearcher.GetAudiobookAsync(new AudiobookRequest(null, int.MinValue), asin);
            _notificationsRepository.AddNotification(userId, audiobook.Asin);
            await _userInterface.DisplayNotificationAudiobookSuccessAsync(audiobook);
        }
    }
}
