namespace Requestrr.WebApi.RequestrrBot.DownloadClients.ProwlarrEbooks
{
    public class ProwlarrEbookSettingsProvider
    {
        public ProwlarrEbookSettings Provider()
        {
            dynamic settings = SettingsFile.Read();

            var client = settings.DownloadClients.ProwlarrEbooks;

            return new ProwlarrEbookSettings
            {
                Hostname = client.Hostname,
                Port = client.Port != null ? (int)client.Port : 9696,
                BaseUrl = client.BaseUrl ?? string.Empty,
                ApiKey = client.ApiKey,
                UseSSL = client.UseSSL != null && (bool)client.UseSSL,
                MaxResults = client.MaxResults != null ? (int)client.MaxResults : 5,
                CalibreWebHostname = client.CalibreWebHostname,
                CalibreWebPort = client.CalibreWebPort != null ? (int)client.CalibreWebPort : 8083,
                CalibreWebBaseUrl = client.CalibreWebBaseUrl ?? string.Empty,
                CalibreWebUsername = client.CalibreWebUsername,
                CalibreWebPassword = client.CalibreWebPassword,
                CalibreWebUseSSL = client.CalibreWebUseSSL != null && (bool)client.CalibreWebUseSSL,
            };
        }
    }
}
