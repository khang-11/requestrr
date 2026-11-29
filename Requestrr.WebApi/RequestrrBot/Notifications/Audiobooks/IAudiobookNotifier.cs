using Requestrr.WebApi.RequestrrBot.Audiobooks;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks
{
    public interface IAudiobookNotifier
    {
        /// <summary>Notify the given users, returning the ones that were notified.</summary>
        Task<HashSet<string>> NotifyAudiobookAsync(IReadOnlyCollection<string> userIds, Audiobook audiobook, CancellationToken token);
    }
}
