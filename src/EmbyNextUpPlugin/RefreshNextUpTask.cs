using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Tasks;

namespace EmbyNextUpPlugin
{
    /// <summary>
    /// Scheduled refresh of every user's "Next Up in Series"
    /// playlist. Runs at server startup and then every 6 hours by
    /// default; can also be run on demand from Dashboard ->
    /// Scheduled Tasks, which is the manual refresh path.
    /// </summary>
    public class RefreshNextUpTask : IScheduledTask
    {
        private readonly ILibraryManager _libraryManager;
        private readonly IUserManager _userManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IPlaylistManager _playlistManager;
        private readonly ILogger _logger;

        public RefreshNextUpTask(
            ILibraryManager libraryManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            IPlaylistManager playlistManager,
            ILogManager logManager)
        {
            _libraryManager = libraryManager;
            _userManager = userManager;
            _userDataManager = userDataManager;
            _playlistManager = playlistManager;
            _logger = logManager.GetLogger("EmbyNextUpPlugin");
        }

        public string Name => "Refresh Next Up in Series playlists";

        public string Key => "NextUpInSeriesRefresh";

        public string Description =>
            "Rebuilds each user's 'Next Up in Series' audiobook playlist from their current listening progress.";

        public string Category => "Library";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return new[]
            {
                new TaskTriggerInfo { Type = TaskTriggerInfo.TriggerStartup },
                new TaskTriggerInfo
                {
                    Type = TaskTriggerInfo.TriggerInterval,
                    IntervalTicks = TimeSpan.FromHours(6).Ticks
                }
            };
        }

        public async Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var users = _userManager.GetUserList(new MediaBrowser.Model.Querying.UserQuery())
                        ?? new MediaBrowser.Controller.Entities.User[0];
            var refresher = new NextUpPlaylistRefresher(
                _libraryManager,
                _userDataManager,
                _playlistManager,
                _logger,
                Plugin.Instance != null ? Plugin.Instance.DataFolderPath : null);

            for (var i = 0; i < users.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await refresher.RefreshUserAsync(users[i], cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // One user's failure must not stop the others.
                    _logger.ErrorException("Next Up in Series: refresh failed for user " + users[i].Name, ex);
                }
                progress.Report((i + 1) * 100.0 / Math.Max(1, users.Length));
            }
        }
    }
}
