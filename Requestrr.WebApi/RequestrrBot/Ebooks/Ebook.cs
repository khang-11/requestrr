using System;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// One search result. With a release-based client (Prowlarr) this is a release;
    /// with a catalogue-backed one (BookOrbit) it is a *book* — the picker then
    /// chooses a work, and the client decides which release is that work.
    /// </summary>
    public class Ebook
    {
        /// <summary>The client's id for this result — also the key of its candidate cache.</summary>
        public string Id { get; set; }

        public string Title { get; set; }

        /// <summary>The book's author(s), for the candidates a catalogue-backed client returns.</summary>
        public string Authors { get; set; }

        /// <summary>Where the record came from: an indexer name, or a metadata provider key.</summary>
        public string Indexer { get; set; }
        public long SizeBytes { get; set; }
        public int Seeders { get; set; }
        public int Leechers { get; set; }
        public string Published { get; set; }

        /// <summary>
        /// The user's search, normalised. This is what the notification engine
        /// looks up in the library, because the stored title comes from metadata
        /// and will not match what the user typed.
        /// </summary>
        public string Query { get; set; }

        /// <summary>The book was already in the library when we searched.</summary>
        public bool Available { get; set; }

        public double SizeMiB => SizeBytes / 1024.0 / 1024.0;

        public string Year => !string.IsNullOrWhiteSpace(Published) && Published.Length >= 4
            ? Published.Substring(0, 4)
            : "?";

        /// <summary>Collapse a query to the form used as a notification key.</summary>
        public static string NormalizeQuery(string query)
        {
            if (string.IsNullOrWhiteSpace(query))
                return string.Empty;

            var builder = new System.Text.StringBuilder(query.Length);
            var lastWasSpace = true;

            foreach (var character in query.ToLowerInvariant())
            {
                if (char.IsLetterOrDigit(character))
                {
                    builder.Append(character);
                    lastWasSpace = false;
                }
                else if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
            }

            return builder.ToString().Trim();
        }
    }
}
