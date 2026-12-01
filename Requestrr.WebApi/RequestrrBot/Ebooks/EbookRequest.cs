namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public class EbookRequest
    {
        public int CategoryId { get; }
        public EbookUserRequester User { get; }

        public EbookRequest(EbookUserRequester user, int categoryId)
        {
            User = user;
            CategoryId = categoryId;
        }
    }
}
