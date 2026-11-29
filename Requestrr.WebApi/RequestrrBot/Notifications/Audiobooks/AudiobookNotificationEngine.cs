using Microsoft.Extensions.Logging;
using Requestrr.WebApi.RequestrrBot.Audiobooks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks
{
    /// <summary>
    /// Polls AudioBookRequest once a minute for the ASINs people are waiting on and
    /// DMs/channel-posts when one becomes fulfilled (i.e. it landed in Audiobookshelf).
    ///
    /// One HTTP request per tick for all ASINs, unlike the Music engine which asks
    /// Lidarr per artist.
    /// </summary>
    public class AudiobookNotificationEngine
    {
        private readonly IAudiobookSearcher _audiobookSearcher;
        private readonly IAudiobookNotifier _notifier;
        private readonly ILogger _logger;
        private readonly AudiobooksNotificationsRepository _notificationsRepository;
        private readonly CancellationTokenSource _tokenSource = new CancellationTokenSource();
        private Task _notificationTask = null;

        public AudiobookNotificationEngine(
            IAudiobookSearcher audiobookSearcher,
            IAudiobookNotifier notifier,
            ILogger logger,
            AudiobooksNotificationsRepository audiobooksNotificationsRepository)
        {
            _audiobookSearcher = audiobookSearcher;
            _notifier = notifier;
            _logger = logger;
            _notificationsRepository = audiobooksNotificationsRepository;
        }

        public void Start()
        {
            _notificationTask = Task.Run(async () =>
            {
                while (!_tokenSource.IsCancellationRequested)
                {
                    try
                    {
                        var currentRequests = _notificationsRepository.GetAllAudiobookNotifications();

                        if (currentRequests.Any())
                        {
                            var available = await _audiobookSearcher.SearchAvailableAudiobooksAsync(new HashSet<string>(currentRequests.Keys), _tokenSource.Token);

                            foreach (var request in currentRequests.Where(x => available.ContainsKey(x.Key)))
                            {
                                if (_tokenSource.IsCancellationRequested)
                                    return;

                                try
                                {
                                    HashSet<string> userNotified = await _notifier.NotifyAudiobookAsync(request.Value.ToArray(), available[request.Key], _tokenSource.Token);

                                    foreach (string userId in userNotified)
                                        _notificationsRepository.RemoveNotification(userId, request.Key);
                                }
                                catch (Exception ex)
                                {
                                    _logger.LogError(ex, "Error while processing audiobook notifications: " + ex.Message);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Error while retrieving audiobook notifications: " + ex.Message);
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
