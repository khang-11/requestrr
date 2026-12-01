namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public class EbooksSettingsProvider
    {
        public EbooksSettings Provide()
        {
            dynamic settings = SettingsFile.Read();

            return new EbooksSettings
            {
                Client = settings.Ebooks.Client
            };
        }
    }
}
