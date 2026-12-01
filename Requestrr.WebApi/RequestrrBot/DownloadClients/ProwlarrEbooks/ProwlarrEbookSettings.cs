namespace Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks
{
    public class ProwlarrEbookSettings
    {
        /// <summary>Prowlarr host only (no scheme), e.g. prowlarr.downloads.svc.cluster.local</summary>
        public string Hostname { get; set; }
        public int Port { get; set; }
        public string BaseUrl { get; set; }
        public string ApiKey { get; set; }
        public bool UseSSL { get; set; }

        /// <summary>How many releases to show per search.</summary>
        public int MaxResults { get; set; }

        /// <summary>
        /// Calibre-Web (Calibre-Web-Automated), used as the library oracle: a grab is
        /// only "done" when OPDS can find the book. Same host as the reader UI.
        /// </summary>
        public string CalibreWebHostname { get; set; }
        public int CalibreWebPort { get; set; }
        public string CalibreWebBaseUrl { get; set; }
        public string CalibreWebUsername { get; set; }
        public string CalibreWebPassword { get; set; }
        public bool CalibreWebUseSSL { get; set; }
    }
}
