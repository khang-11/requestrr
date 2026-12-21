namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    public class EbookRequest
    {
        public int CategoryId { get; }
        public EbookUserRequester User { get; }

        /// <summary>The Discord server this request came from (null in DMs).</summary>
        public string GuildId { get; }

        /// <summary>The BookOrbit library configured for that server, if any.</summary>
        public EbookLibrary Library { get; }

        public int LibraryId => Library?.Id ?? 0;
        public string LibraryName => Library?.Name;

        public EbookRequest(EbookUserRequester user, int categoryId, string guildId = null, EbookLibrary library = null)
        {
            User = user;
            CategoryId = categoryId;
            GuildId = guildId;
            Library = library;
        }
    }
}
