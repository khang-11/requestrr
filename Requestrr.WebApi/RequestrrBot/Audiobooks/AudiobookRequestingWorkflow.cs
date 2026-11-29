using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Requestrr.WebApi.RequestrrBot.Audiobooks
{
    /// <summary>
    /// The audiobook equivalent of MusicRequestingWorkflow: search -> selection ->
    /// details -> request, with the same "already available / already requested"
    /// short-circuits.
    /// </summary>
    public class AudiobookRequestingWorkflow
    {
        private readonly int _categoryId;
        private readonly AudiobookUserRequester _user;
        private readonly IAudiobookSearcher _searcher;
        private readonly IAudiobookRequester _requester;
        private readonly IAudiobookUserInterface _userInterface;
        private readonly IAudiobookNotificationWorkflow _notificationWorkflow;

        public AudiobookRequestingWorkflow(
            AudiobookUserRequester user,
            int categoryId,
            IAudiobookSearcher searcher,
            IAudiobookRequester requester,
            IAudiobookUserInterface userInterface,
            IAudiobookNotificationWorkflow notificationWorkflow)
        {
            _categoryId = categoryId;
            _user = user;
            _searcher = searcher;
            _requester = requester;
            _userInterface = userInterface;
            _notificationWorkflow = notificationWorkflow;
        }

        public async Task SearchAudiobooksAsync(string query)
        {
            IReadOnlyList<Audiobook> results = await _searcher.SearchAudiobooksAsync(new AudiobookRequest(_user, _categoryId), query);

            if (!results.Any())
            {
                await _userInterface.WarnNoAudiobookFoundAsync(query);
                return;
            }

            if (results.Count == 1)
            {
                await HandleAudiobookSelectionAsync(results.Single());
                return;
            }

            await _userInterface.ShowAudiobookSelection(new AudiobookRequest(_user, _categoryId), results);
        }

        public async Task HandleAudiobookSelectionAsync(string asin)
        {
            await HandleAudiobookSelectionAsync(await _searcher.GetAudiobookAsync(new AudiobookRequest(_user, _categoryId), asin));
        }

        private async Task HandleAudiobookSelectionAsync(Audiobook audiobook)
        {
            if (!audiobook.Available && !audiobook.Requested)
            {
                // Show the releases AudioBookRequest knows about, with their real
                // seeder/leecher counts, so a dead torrent can be spotted up front.
                var sources = await _requester.GetSourcesAsync(audiobook);

                if (sources.Any())
                    await _userInterface.ShowSourceSelection(new AudiobookRequest(_user, _categoryId), audiobook, sources);
                else
                    await _userInterface.DisplayAudiobookDetailsAsync(new AudiobookRequest(_user, _categoryId), audiobook);
            }
            else if (audiobook.Available)
            {
                await _userInterface.WarnAudiobookAlreadyAvailableAsync(audiobook);
            }
            else
            {
                await _userInterface.WarnAudiobookAlreadyRequestedAsync(audiobook);
                await _notificationWorkflow.NotifyForExistingRequestAsync(_user.UserId, audiobook);
            }
        }

        /// <summary>Grab the release the user picked from the source list.</summary>
        public async Task RequestSourceAsync(string asin, int index)
        {
            Audiobook audiobook = await _searcher.GetAudiobookAsync(new AudiobookRequest(_user, _categoryId), asin);
            var sources = await _requester.GetSourcesAsync(audiobook);

            if (index < 0 || index >= sources.Count)
            {
                await _userInterface.WarnNoSourcesAsync(audiobook);
                return;
            }

            var source = sources[index];

            if (await _requester.RequestSourceAsync(audiobook, source))
            {
                await _userInterface.DisplaySourceRequestSuccessAsync(audiobook, source);
                await _notificationWorkflow.NotifyForNewRequestAsync(_user.UserId, audiobook);
            }
            else
            {
                await _userInterface.DisplaySourceRequestFailedAsync(audiobook);
            }
        }

        public async Task RequestAudiobookAsync(string asin)
        {
            Audiobook audiobook = await _searcher.GetAudiobookAsync(new AudiobookRequest(_user, _categoryId), asin);
            AudiobookRequestResult result = await _requester.RequestAudiobookAsync(new AudiobookRequest(_user, _categoryId), audiobook);

            if (result.WasDenied)
            {
                await _userInterface.DisplayAudiobookRequestDeniedAsync(audiobook);
                return;
            }

            await _userInterface.DisplayAudiobookRequestSuccessAsync(audiobook);
            await _notificationWorkflow.NotifyForNewRequestAsync(_user.UserId, audiobook);
        }
    }
}
