namespace Requestrr.WebApi.RequestrrBot.DownloadClients.AudioBookRequest
{
    public class AudiobookRequestSettingsProvider
    {
        public AudiobookRequestSettings Provider()
        {
            dynamic settings = SettingsFile.Read();

            var client = settings.DownloadClients.AudioBookRequest;

            return new AudiobookRequestSettings
            {
                Hostname = client.Hostname,
                Port = client.Port != null ? (int)client.Port : 8000,
                BaseUrl = client.BaseUrl ?? string.Empty,
                ApiKey = client.ApiKey,
                UseSSL = client.UseSSL != null && (bool)client.UseSSL,
                MaxResults = client.MaxResults != null ? (int)client.MaxResults : 10,
            };
        }
    }
}
