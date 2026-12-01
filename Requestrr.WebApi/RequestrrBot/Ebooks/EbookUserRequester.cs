namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public class EbookUserRequester
    {
        public string UserId { get; }
        public string Username { get; }

        public EbookUserRequester(string userId, string username)
        {
            UserId = userId;
            Username = username;
        }
    }
}
