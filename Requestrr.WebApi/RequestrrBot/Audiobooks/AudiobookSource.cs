namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>
    /// One release for an audiobook, as AudioBookRequest reports it (Prowlarr →
    /// Jackett/ABB/MAM). Seeders/leechers are only trustworthy when the indexer
    /// actually measures them - the Jackett ABB fork does, via tracker scrape.
    /// </summary>
    public class AudiobookSource
    {
        public string Guid { get; set; }
        public int IndexerId { get; set; }
        public string Indexer { get; set; }
        public string Title { get; set; }
        public long SizeBytes { get; set; }
        public int Seeders { get; set; }
        public int Leechers { get; set; }
        public string Published { get; set; }

        public double SizeMiB => SizeBytes / 1024.0 / 1024.0;
    }
}
