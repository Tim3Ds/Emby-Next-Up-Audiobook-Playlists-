using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Serialization;

namespace EmbyNextUpPlugin
{
    /// <summary>
    /// Next Up in Series playlists: keeps a per-user "Next Up in
    /// Series" playlist in step with each user's audiobook progress,
    /// mirroring the shelf in the Emby Audiobook Player app.
    ///
    /// Refresh happens three ways: at server startup and every 6
    /// hours via the scheduled task, and shortly after a user makes
    /// listening progress (debounced UserDataSaved events, below).
    /// </summary>
    public class Plugin : BasePlugin<PluginConfiguration>
    {
        private static readonly TimeSpan DebounceDelay = TimeSpan.FromSeconds(90);

        private readonly IUserDataManager _userDataManager;
        private readonly ILibraryManager _libraryManager;
        private readonly IPlaylistManager _playlistManager;
        private readonly ILogger _logger;
        private readonly Dictionary<long, Timer> _pendingRefreshes = new Dictionary<long, Timer>();
        private readonly object _pendingLock = new object();

        public Plugin(
            IApplicationPaths applicationPaths,
            IXmlSerializer xmlSerializer,
            ILibraryManager libraryManager,
            IUserDataManager userDataManager,
            IPlaylistManager playlistManager,
            ILogManager logManager)
            : base(applicationPaths, xmlSerializer)
        {
            Instance = this;
            _libraryManager = libraryManager;
            _userDataManager = userDataManager;
            _playlistManager = playlistManager;
            _logger = logManager.GetLogger("EmbyNextUpPlugin");

            _userDataManager.UserDataSaved += OnUserDataSaved;
        }

        public static Plugin Instance { get; private set; }

        public override string Name => "Next Up in Series Playlists";

        public override string Description =>
            "Maintains a per-user 'Next Up in Series' playlist of audiobooks: the next book in every series the user has started, using the same series rules as the Emby Audiobook Player app.";

        public override Guid Id => new Guid("41EB9895-F55C-4190-BDA7-AB43129D52F6");

        // Note: in Emby 4.10 BasePlugin.Version is not overridable;
        // the reported version comes from the assembly version,
        // which the project pins to 0.1.1.

        private void OnUserDataSaved(object sender, UserDataSaveEventArgs e)
        {
            if (e == null || e.User == null || e.Item == null) return;
            if (!(e.Item is Audio)) return;

            switch (e.SaveReason)
            {
                case UserDataSaveReason.PlaybackStart:
                case UserDataSaveReason.PlaybackProgress:
                case UserDataSaveReason.PlaybackFinished:
                case UserDataSaveReason.TogglePlayed:
                    break;
                default:
                    return;
            }

            ScheduleRefresh(e.User);
        }

        private void ScheduleRefresh(MediaBrowser.Controller.Entities.User user)
        {
            lock (_pendingLock)
            {
                Timer existing;
                if (_pendingRefreshes.TryGetValue(user.InternalId, out existing))
                {
                    existing.Dispose();
                }
                _pendingRefreshes[user.InternalId] = new Timer(
                    state => RunScheduledRefresh(user),
                    null,
                    DebounceDelay,
                    Timeout.InfiniteTimeSpan);
            }
        }

        private void RunScheduledRefresh(MediaBrowser.Controller.Entities.User user)
        {
            lock (_pendingLock)
            {
                Timer t;
                if (_pendingRefreshes.TryGetValue(user.InternalId, out t))
                {
                    t.Dispose();
                    _pendingRefreshes.Remove(user.InternalId);
                }
            }

            Task.Run(async () =>
            {
                try
                {
                    var refresher = new NextUpPlaylistRefresher(
                        _libraryManager, _userDataManager, _playlistManager, _logger, DataFolderPath);
                    await refresher.RefreshUserAsync(user, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("Next Up in Series: refresh failed for user " + user.Name, ex);
                }
            });
        }

        public override void OnUninstalling()
        {
            _userDataManager.UserDataSaved -= OnUserDataSaved;
            lock (_pendingLock)
            {
                foreach (var t in _pendingRefreshes.Values) t.Dispose();
                _pendingRefreshes.Clear();
            }
            base.OnUninstalling();
        }
    }
}
