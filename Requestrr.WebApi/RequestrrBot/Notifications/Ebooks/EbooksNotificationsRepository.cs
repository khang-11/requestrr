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
            public int LibraryId { get; }

            public Notification(string userId, string query, int libraryId)
            {
                UserId = userId;
                Query = query;
                LibraryId = libraryId;
            }

            public override bool Equals(object obj)
            {
                return obj is Notification notification &&
                    UserId == notification.UserId &&
                    Query == notification.Query &&
                    LibraryId == notification.LibraryId;
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(UserId, Query, LibraryId);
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
                    // pre-library entries have no LibraryId; 0 means "any library"
                    var libraryId = notification.LibraryId != null ? (int)notification.LibraryId : 0;
                    foreach (var query in notification.EbookQueries)
                    {
                        _notifications.Add(new Notification(notification.UserId.ToString(), (string)query, libraryId));
                    }
                }
            }
        }

        public void AddNotification(string userId, string query, int libraryId = 0)
        {
            if (string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(query))
                return;

            lock (_lock)
            {
                if (_notifications.Add(new Notification(userId, query, libraryId)))
                    Save();
            }
        }

        public void RemoveNotification(string userId, string query, int libraryId = 0)
        {
            lock (_lock)
            {
                if (_notifications.Remove(new Notification(userId, query, libraryId)))
                    Save();
            }
        }

        public Dictionary<(string Query, int LibraryId), HashSet<string>> GetAllEbookNotifications()
        {
            lock (_lock)
            {
                return _notifications
                    .GroupBy(x => (x.Query, x.LibraryId))
                    .ToDictionary(x => x.Key, x => new HashSet<string>(x.Select(y => y.UserId)));
            }
        }

        private void Save()
        {
            NotificationsFile.WriteEbooks(_notifications
                .GroupBy(x => (x.UserId, x.LibraryId))
                .Select(x => (x.Key.UserId, x.Key.LibraryId, x.Select(y => y.Query).ToArray())));
        }
    }
}
