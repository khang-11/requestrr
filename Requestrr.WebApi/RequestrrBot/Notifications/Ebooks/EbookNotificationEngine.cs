using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.Ebooks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Ebooks
{
    /// <summary>
    /// Polls the library once a minute for the books people are waiting on and DMs /
    /// channel-posts when one appears in it.
    ///
    /// One OPDS look-up per pending query per tick (the audiobook engine does the
    /// same shape: one batched call, then per-key notifications). A pending entry is
    /// only removed once every waiter has been told, so a user who closed their DMs
    /// gets dropped without affecting the others.
    /// </summary>
    public class EbookNotificationEngine
    {
        private readonly IEbookSearcher _ebookSearcher;
        private readonly IEbookNotifier _notifier;
        private readonly ILogger _logger;
        private readonly EbooksNotificationsRepository _notificationsRepository;
        private readonly CancellationTokenSource _tokenSource = new CancellationTokenSource();
        private Task _notificationTask = null;

        public EbookNotificationEngine(
            IEbookSearcher ebookSearcher,
            IEbookNotifier notifier,
            ILogger logger,
            EbooksNotificationsRepository ebooksNotificationsRepository)
        {
            _ebookSearcher = ebookSearcher;
            _notifier = notifier;
            _logger = logger;
            _notificationsRepository = ebooksNotificationsRepository;
        }

        public void Start()
        {
            _notificationTask = Task.Run(async () =>
            {
                while (!_tokenSource.IsCancellationRequested)
                {
                    try
                    {
                        var pending = _notificationsRepository.GetAllEbookNotifications();

                        if (pending.Any())
                        {
                            foreach (var group in pending)
                            {
                                if (_tokenSource.IsCancellationRequested)
                                    return;

                                var query = group.Key.Query;
                                var libraryId = group.Key.LibraryId;
                                var inLibrary = await _ebookSearcher.SearchLibraryAsync(
                                    new[] { query }, _tokenSource.Token, libraryId);

                                if (!inLibrary.ContainsKey(query))
                                    continue;

                                try
                                {
                                    var notified = await _notifier.NotifyEbookAsync(
                                        group.Value.ToArray(), query, inLibrary[query], _tokenSource.Token);

                                    foreach (var userId in notified)
                                        _notificationsRepository.RemoveNotification(userId, query, libraryId);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, "Error while notifying ebook arrivals: " + ex.Message);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error while retrieving ebook notifications: " + ex.Message);
                    }

                    await Task.Delay(TimeSpan.FromMinutes(1), _tokenSource.Token);
                }
            }, _tokenSource.Token);
        }

        public async Task StopAsync()
        {
            try
            {
                _tokenSource.Cancel();
                await _notificationTask;
            }
            catch
            {
                // Cancellation is expected
            }
        }
    }
}
