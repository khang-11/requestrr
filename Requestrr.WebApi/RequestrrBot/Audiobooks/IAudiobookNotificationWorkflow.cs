using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public interface IAudiobookNotificationWorkflow
    {
        Task NotifyForNewRequestAsync(string userId, Audiobook audiobook);
        Task NotifyForExistingRequestAsync(string userId, Audiobook audiobook);
        Task AddNotificationAudiobookAsync(string userId, string asin);
    }
}
