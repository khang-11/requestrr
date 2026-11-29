namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>
    /// One audiobook, as AudioBookRequest sees it (an Audible catalogue entry
    /// with the request/availability state attached).
    /// </summary>
    public class Audiobook
    {
        public string DownloadClientId { get; set; }

        /// <summary>Audible ASIN — the identity used by AudioBookRequest.</summary>
        public string Asin { get; set; }
        public string Title { get; set; }
        public string Author { get; set; }
        public string Narrator { get; set; }
        public string Overview { get; set; }
        public string CoverUrl { get; set; }
        public string ReleaseDate { get; set; }
        public int RuntimeMinutes { get; set; }

        /// <summary>The book is already in the Audiobookshelf library.</summary>
        public bool Available { get; set; }

        /// <summary>Somebody has already requested it.</summary>
        public bool Requested { get; set; }

        /// <summary>queued | downloading | complete | error, as reported by AudioBookRequest.</summary>
        public string DownloadState { get; set; }

        /// <summary>0.0 - 1.0 progress from the download client, when one is tracked.</summary>
        public double? DownloadProgress { get; set; }
    }
}
