namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public class AudiobooksSettingsProvider
    {
        public AudiobooksSettings Provide()
        {
            dynamic settings = SettingsFile.Read();

            return new AudiobooksSettings
            {
                Client = settings.Audiobooks.Client
            };
        }
    }
}
