using Requestrr.WebApi.RequestrrBot.Audiobooks;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Requestrr.WebApi.RequestrrBot.Notifications.Audiobooks
{
    /// <summary>
    /// Who wants to be pinged about which ASIN. Persisted to notifications.json
    /// (written on a 1 minute timer by NotificationsFile).
    /// </summary>
    public class AudiobooksNotificationsRepository
    {
        private class Notification
        {
            public string UserId { get; }
            public string Asin { get; }

            public Notification(string userId, string asin)
            {
                UserId = userId;
                Asin = asin;
            }

            public override bool Equals(object obj)
            {
                return obj is Notification notification &&
                    UserId == notification.UserId &&
                    Asin == notification.Asin;
            }

            public override int GetHashCode()
            {
                return HashCode.Combine(UserId, Asin);
            }
        }

        private HashSet<Notification> _notifications = new HashSet<Notification>();
        private object _lock = new object();

        public AudiobooksNotificationsRepository()
        {
            var stored = NotificationsFile.Read().Audiobooks;

            if (stored != null)
            {
                foreach (var notification in stored)
                {
                    foreach (var asin in notification.AudiobookIds)
                    {
                        _notifications.Add(new Notification(notification.UserId.ToString(), (string)asin));
                    }
                }
            }
        }

        public void AddNotification(string userId, string asin)
        {
            lock (_lock)
            {
                if (_notifications.Add(new Notification(userId, asin)))
                    Save();
            }
        }

        public void RemoveNotification(string userId, string asin)
        {
            lock (_lock)
            {
                if (_notifications.Remove(new Notification(userId, asin)))
                    Save();
            }
        }

        public bool HasNotification(string userId, string asin)
        {
            lock (_lock)
            {
                return _notifications.Contains(new Notification(userId, asin));
            }
        }

        public Dictionary<string, HashSet<string>> GetAllAudiobookNotifications()
        {
            lock (_lock)
            {
                return _notifications
                    .GroupBy(x => x.Asin)
                    .ToDictionary(x => x.Key, x => new HashSet<string>(x.Select(y => y.UserId)));
            }
        }

        private void Save()
        {
            NotificationsFile.WriteAudiobooks(_notifications
                .GroupBy(x => x.UserId)
                .ToDictionary(x => x.Key, x => x.Select(y => y.Asin).ToArray()));
        }
    }
}
