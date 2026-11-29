using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>Used when notifications are switched off in the bot settings.</summary>
    public class DisabledAudiobookNotificationWorkflow : IAudiobookNotificationWorkflow
    {
        public Task NotifyForNewRequestAsync(string userId, Audiobook audiobook) => Task.CompletedTask;
        public Task NotifyForExistingRequestAsync(string userId, Audiobook audiobook) => Task.CompletedTask;
        public Task AddNotificationAudiobookAsync(string userId, string asin) => Task.CompletedTask;
    }
}
