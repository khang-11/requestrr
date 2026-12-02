namespace Requestrr.WebApi.RequestrrBot.DownloadClients.BookOrbitEbooks
{
    public class BookOrbitEbookSettingsProvider
    {
        public BookOrbitEbookSettings Provider()
        {
            dynamic settings = SettingsFile.Read();

            var client = settings.DownloadClients.BookOrbitEbooks;

            if (client == null)
                return null;

            return new BookOrbitEbookSettings
            {
                Hostname = client.Hostname,
                Port = client.Port != null ? (int)client.Port : 3000,
                BaseUrl = client.BaseUrl ?? string.Empty,
                ApiKey = client.ApiKey,
                UseSSL = client.UseSSL != null && (bool)client.UseSSL,
                MaxResults = client.MaxResults != null && (int)client.MaxResults > 0 ? (int)client.MaxResults : 5,
                LibraryId = client.LibraryId != null ? (int)client.LibraryId : 0,
            };
        }
    }
}
