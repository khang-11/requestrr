namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    public class AudiobookUserRequester
    {
        public string UserId { get; }
        public string Username { get; }

        public AudiobookUserRequester(string userId, string username)
        {
            UserId = userId;
            Username = username;
        }
    }
}
