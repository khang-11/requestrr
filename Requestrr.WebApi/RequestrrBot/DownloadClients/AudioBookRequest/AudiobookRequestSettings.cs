namespace Requestrr.WebApi.RequestrrBot.DownloadClients.AudioBookRequest
{
    public class AudiobookRequestSettings
    {
        /// <summary>Host only (no scheme), e.g. audiobookrequest.audiobookrequest.svc.cluster.local</summary>
        public string Hostname { get; set; }
        public int Port { get; set; }
        public string BaseUrl { get; set; }
        public string ApiKey { get; set; }
        public bool UseSSL { get; set; }
        public int MaxResults { get; set; }
    }
}
