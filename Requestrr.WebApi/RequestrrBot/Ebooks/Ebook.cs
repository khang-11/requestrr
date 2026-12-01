using System;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// One ebook release, as Prowlarr reports it. Unlike the audiobook slice there
    /// is no catalogue behind it: for ebooks Prowlarr *is* the search (it fans out
    /// to whatever book indexers are configured), so a search result is a release
    /// and the picker is a release picker.
    /// </summary>
    public class Ebook
    {
        /// <summary>Prowlarr's release guid — also the key of the grab cache.</summary>
        public string Id { get; set; }

        public string Title { get; set; }
        public string Indexer { get; set; }
        public long SizeBytes { get; set; }
        public int Seeders { get; set; }
        public int Leechers { get; set; }
        public string Published { get; set; }

        /// <summary>
        /// The user's search, normalised. This is what the notification engine
        /// looks up in Calibre-Web, because the library title comes from metadata
        /// and will not match the release name.
        /// </summary>
        public string Query { get; set; }

        /// <summary>The book was already in the Calibre library when we searched.</summary>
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
