namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public class AudiobookRequest
    {
        public int CategoryId { get; }
        public AudiobookUserRequester User { get; }

        public AudiobookRequest(AudiobookUserRequester user, int categoryId)
        {
            User = user;
            CategoryId = categoryId;
        }
    }
}
