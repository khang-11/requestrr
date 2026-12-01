using Requestrr.WebApi.RequestrrBot.Ebooks;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Ebooks
{
    public interface IEbookNotifier
    {
        /// <summary>Notify the given users, returning the ones that were notified.</summary>
        Task<HashSet<string>> NotifyEbookAsync(IReadOnlyCollection<string> userIds, string query, string foundTitle, CancellationToken token);
    }
}
