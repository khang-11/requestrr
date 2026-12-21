using System.Collections.Generic;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>Where a request has got to, as its client reports it.</summary>
    public enum EbookProgressState
    {
        /// <summary>Accepted, nothing has been searched for yet.</summary>
        Requested,

        /// <summary>Looking for a release that is this book.</summary>
        Searching,

        /// <summary>Found one, fetching it. <see cref="EbookProgress.Percent"/> is the download.</summary>
        Downloading,

        /// <summary>Downloaded, filing it into the library.</summary>
        Importing,

        /// <summary>On the shelf.</summary>
        Available,

        /// <summary>Gave up. The request may still be retried by the client; say so, do not promise.</summary>
        Failed,

        /// <summary>
        /// Still open, but nothing will happen without a person: BookOrbit found
        /// releases and none scored well enough, or the request is waiting for
        /// approval. The only way forward is the app, so the message has to say that
        /// instead of pretending to search forever.
        /// </summary>
        NeedsAttention,
    }

    public class EbookProgress
    {
        public EbookProgressState State { get; set; }

        /// <summary>The book's title as the client has it, when it knows.</summary>
        public string Title { get; set; }

        /// <summary>0-100. Only meaningful while <see cref="State"/> is <c>Downloading</c>.</summary>
        public int Percent { get; set; }

        /// <summary>Extra wording for the message, e.g. "no release scored well enough".</summary>
        public string Detail { get; set; }
    }

    /// <summary>
    /// Clients that can say how a request is going, for the live message edits.
    ///
    /// Separate from <see cref="IEbookSearcher"/> because only a catalogue-backed
    /// client (BookOrbit) knows: a release-based one (Prowlarr) hands a torrent over
    /// and loses sight of it, and the slice then falls back to the arrival DM alone.
    /// </summary>
    public interface IEbookProgressSource
    {
        /// <summary>The state of the last request made for this normalised query, or null.</summary>
        Task<EbookProgress> GetProgressAsync(string query, int libraryId = 0);

        /// <summary>
        /// The id the client gave the request, so a watch survives a bot restart: the
        /// id is what a progress look-up needs, and it is the one thing the client keeps
        /// only in memory.
        /// </summary>
        int? RequestIdFor(string query, int libraryId = 0);

        /// <summary>Teach the client an id again after a restart, before the next look-up.</summary>
        void Remember(string query, int requestId, int libraryId = 0);
    }

    /// <summary>One release a source offered for a request that was handed back.</summary>
    public class EbookRelease
    {
        /// <summary>Short digest; the select-menu value and the grab's handle.</summary>
        public string Id { get; set; }
        public string Title { get; set; }
        public string Format { get; set; }
        public long? SizeBytes { get; set; }
        public int Score { get; set; }
        public string Language { get; set; }
    }

    /// <summary>What a held import can lead to, once a person has decided.</summary>
    public class EbookReviewResult
    {
        public bool Ok { get; set; }
        /// <summary>Set when the book is on the shelf now (a filed import).</summary>
        public string Title { get; set; }
        /// <summary>The normalised query, so the caller can keep editing the message.</summary>
        public string Query { get; set; }
        public string Detail { get; set; }
    }

    public class EbookGrabResult
    {
        public bool Ok { get; set; }
        /// <summary>The normalised query the grabbed request answers, for resuming progress edits.</summary>
        public string Query { get; set; }
        /// <summary>Which library's request it was, so progress stays scoped to it.</summary>
        public int LibraryId { get; set; }
        public string Title { get; set; }
    }

    /// <summary>
    /// Clients that can resolve a *held* import: the file downloaded, but the client's
    /// verification did not trust it (a title the request does not spell), so it waits
    /// for somebody to say "file it anyway" or "that is the wrong book".
    ///
    /// Separate from <see cref="IEbookReleasePicker"/> because it needs different rights
    /// on the client side: filing a held import is a moderation action there, not a
    /// self-service one.
    /// </summary>
    public interface IEbookRequestReview
    {
        /// <summary>File the held import, whatever the score said.</summary>
        Task<EbookReviewResult> FileHeldImportAsync(string query, int libraryId = 0);

        /// <summary>Throw the held import away; the request is then free to be searched again.</summary>
        Task<EbookReviewResult> DiscardHeldImportAsync(string query, int libraryId = 0);
    }

    /// <summary>
    /// Clients that can list the releases behind a hand-back and grab the one the
    /// user picked — "nothing scored high enough, here are the candidates, choose".
    ///
    /// Only a client with a server-side request queue can do this (BookOrbit: the
    /// self-fulfilment routes, which resolve the download link itself, so no URL and
    /// no credential ever leaves the server).
    /// </summary>
    public interface IEbookReleasePicker
    {
        /// <summary>Ranked releases for the last request made for this query.</summary>
        Task<IReadOnlyList<EbookRelease>> GetReleasesAsync(string query, int libraryId = 0);

        /// <summary>Grab one, by the id this client handed out.</summary>
        Task<EbookGrabResult> GrabReleaseAsync(string releaseId);
    }
}
