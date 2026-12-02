namespace Requestrr.WebApi.RequestrrBot.DownloadClients.BookOrbitEbooks
{
    public class BookOrbitEbookSettings
    {
        /// <summary>Host only (no scheme), e.g. bookorbit.bookorbit.svc.cluster.local</summary>
        public string Hostname { get; set; }
        public int Port { get; set; }
        public string BaseUrl { get; set; }

        /// <summary>A BookOrbit API key (bok_…), created by the bookorbit-init Job.</summary>
        public string ApiKey { get; set; }

        public bool UseSSL { get; set; }

        /// <summary>How many distinct books a search offers in the picker.</summary>
        public int MaxResults { get; set; }

        /// <summary>
        /// Destination library for a request. 0 = let BookOrbit decide (its own
        /// default destination), which is what the automation setting is for.
        /// </summary>
        public int LibraryId { get; set; }
    }
}
