using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// Which BookOrbit library each Discord server's ebook requests go to.
    ///
    /// Deliberately not in settings.json: that file is overwritten from the
    /// ConfigMap on every bot start. This lives on the config PVC next to
    /// notifications.json, so a library chosen in Discord survives restarts.
    /// </summary>
    public static class GuildEbookLibraries
    {
        private class Entry
        {
            public int LibraryId { get; set; }
            public string LibraryName { get; set; }
        }

        private static readonly object _lock = new object();
        private static Dictionary<string, Entry> _cache;

        public static string FilePath => Path.Combine(SettingsFile.SettingsFolder, "ebook-libraries.json");

        public static EbookLibrary Get(string guildId)
        {
            if (string.IsNullOrWhiteSpace(guildId))
                return null;

            lock (_lock)
            {
                if (Load().TryGetValue(guildId, out var entry))
                    return new EbookLibrary { Id = entry.LibraryId, Name = entry.LibraryName };
                return null;
            }
        }

        public static void Set(string guildId, int libraryId, string libraryName)
        {
            if (string.IsNullOrWhiteSpace(guildId) || libraryId <= 0)
                return;

            lock (_lock)
            {
                Load()[guildId] = new Entry { LibraryId = libraryId, LibraryName = libraryName ?? string.Empty };
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? ".");
                File.WriteAllText(FilePath, JsonConvert.SerializeObject(_cache, Formatting.Indented));
            }
        }

        private static Dictionary<string, Entry> Load()
        {
            if (_cache != null)
                return _cache;

            try
            {
                if (File.Exists(FilePath))
                    _cache = JsonConvert.DeserializeObject<Dictionary<string, Entry>>(File.ReadAllText(FilePath)) ?? new Dictionary<string, Entry>();
                else
                    _cache = new Dictionary<string, Entry>();
            }
            catch
            {
                // an unreadable file means no server is configured yet; the first
                // /request ebook sets it again
                _cache = new Dictionary<string, Entry>();
            }

            return _cache;
        }
    }
}
