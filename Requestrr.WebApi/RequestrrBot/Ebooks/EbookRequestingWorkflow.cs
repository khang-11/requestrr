using Requestrr.WebApi.RequestrrBot.Notifications.Ebooks;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Ebooks
{
    /// <summary>
    /// Search -> pick a release -> grab -> "I'll DM you when it's in the library".
    ///
    /// Every successful grab registers an arrival notification keyed by the
    /// normalised query, so there is no separate "notify me" button: asking for the
    /// book *is* asking to be told. (The audiobook slice needs the button because
    /// AudioBookRequest tracks requests made by other people too.)
    /// </summary>
    public class EbookRequestingWorkflow
    {
        private readonly int _categoryId;
        private readonly EbookUserRequester _user;
        private readonly string _guildId;
        private readonly EbookLibrary _library;
        private readonly IEbookSearcher _searcher;
        private readonly IEbookRequester _requester;
        private readonly IEbookLibraryCatalog _libraryCatalog;
        private readonly IEbookUserInterface _userInterface;
        private readonly EbooksNotificationsRepository _notificationsRepository;
        private readonly EbookProgressWatcher _progressWatcher;

        public EbookRequestingWorkflow(
            EbookUserRequester user,
            int categoryId,
            string guildId,
            EbookLibrary library,
            IEbookSearcher searcher,
            IEbookRequester requester,
            IEbookLibraryCatalog libraryCatalog,
            IEbookUserInterface userInterface,
            EbooksNotificationsRepository notificationsRepository,
            EbookProgressWatcher progressWatcher = null)
        {
            _categoryId = categoryId;
            _user = user;
            _guildId = guildId;
            _library = library;
            _searcher = searcher;
            _requester = requester;
            _libraryCatalog = libraryCatalog;
            _userInterface = userInterface;
            _notificationsRepository = notificationsRepository;
            _progressWatcher = progressWatcher;
        }

        public async Task SearchEbooksAsync(string query)
        {
            if (string.IsNullOrWhiteSpace(_guildId))
            {
                await _userInterface.WarnNoGuildAsync();
                return;
            }

            if (_library == null)
            {
                var libraries = _libraryCatalog == null
                    ? new List<EbookLibrary>()
                    : await _libraryCatalog.GetLibrariesAsync();
                await _userInterface.ShowLibrarySetupAsync(libraries);
                return;
            }

            if (string.IsNullOrWhiteSpace(query))
            {
                await _userInterface.WarnNoEbookFoundAsync(query ?? string.Empty);
                return;
            }

            await _userInterface.BeginSearchAsync();

            IReadOnlyList<Ebook> results = await _searcher.SearchEbooksAsync(CreateRequest(), query);

            if (!results.Any())
            {
                await _userInterface.WarnNoEbookFoundAsync(query);
                return;
            }

            // Nothing to pick: grab the best seeded release straight away, unless the
            // library already has it.
            if (results.Count == 1)
            {
                await HandleSelectionAsync(results.Single().Id);
                return;
            }

            await _userInterface.ShowEbookSelectionAsync(CreateRequest(), results, query);
        }

        /// <summary>Grab the release the user picked (value of the select menu).</summary>
        public async Task HandleSelectionAsync(string releaseId)
        {
            Ebook ebook = await _searcher.GetEbookAsync(CreateRequest(), releaseId);

            if (ebook == null)
            {
                await _userInterface.WarnNoResultSelectedAsync();
                return;
            }

            if (ebook.Available)
            {
                await _userInterface.WarnAlreadyAvailableAsync(ebook);
                return;
            }

            if (!await _requester.RequestEbookAsync(CreateRequest(), ebook))
            {
                await _userInterface.DisplayRequestFailedAsync(ebook);
                return;
            }

            // The arrival ping is the promise made by the success message; the DM is
            // the fallback for when this message can no longer be edited (bot restart,
            // message deleted), which is why both exist.
            _notificationsRepository.AddNotification(_user.UserId, ebook.Query, _library?.Id ?? 0);

            var message = await _userInterface.DisplayRequestSuccessAsync(ebook);

            if (message != null && _progressWatcher != null && ulong.TryParse(_user.UserId, out var userId))
                _progressWatcher.Track(message.ChannelId, message.MessageId, ebook.Query, userId, _library?.Id ?? 0);
        }

        private EbookRequest CreateRequest()
        {
            return new EbookRequest(_user, _categoryId, _guildId, _library);
        }
    }
}
