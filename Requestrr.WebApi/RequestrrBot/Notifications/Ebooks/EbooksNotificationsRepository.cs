using Requestrr.WebApi.RequestrrBot.Ebooks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Ebooks
{
    /// <summary>
    /// Who is waiting on which book. The key is the *normalised search query* the
    /// book was requested with, not a request id: the notification is answered by
    /// the library, which knows titles (and may get the book from anywhere).
    ///
    /// Persisted to notifications.json (written on a 1 minute timer by
    /// NotificationsFile), so a restart does not lose people's pings.
    /// </summary>
    public class EbooksNotificationsRepository
    {
        private class Notification
        {
            public string UserId { get; }
            public string Query { get; }

            public Notification(string userId, string query)
            {
                UserId = userId;
                Query = query;
            }

            public override bool Equals(object obj)
            {
                return obj is Notification notification &&
                    UserId == notification.UserId &&
                    Query == notification.Query;
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(UserId, Query);
            }
        }

        private readonly HashSet<Notification> _notifications = new HashSet<Notification>();
        private readonly object _lock = new object();

        public EbooksNotificationsRepository()
        {
            var stored = NotificationsFile.Read().Ebooks;

            if (stored != null)
            {
                foreach (var notification in stored)
                {
                    foreach (var query in notification.EbookQueries)
                    {
                        _notifications.Add(new Notification(notification.UserId.ToString(), (string)query));
                    }
                }
            }
        }

        public void AddNotification(string userId, string query)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(query))
                return;

            lock (_lock)
            {
                if (_notifications.Add(new Notification(userId, query)))
                    Save();
            }
        }

        public void RemoveNotification(string userId, string query)
        {
            lock (_lock)
            {
                if (_notifications.Remove(new Notification(userId, query)))
                    Save();
            }
        }

        public Dictionary<string, HashSet<string>> GetAllEbookNotifications()
        {
            lock (_lock)
            {
                return _notifications
                    .GroupBy(x => x.Query)
                    .ToDictionary(x => x.Key, x => new HashSet<string>(x.Select(y => y.UserId)));
            }
        }

        private void Save()
        {
            NotificationsFile.WriteEbooks(_notifications
                .GroupBy(x => x.UserId)
                .ToDictionary(x => x.Key, x => x.Select(y => y.Query).ToArray()));
        }
    }
}
