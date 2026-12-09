using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EmbyNextUpPlugin.Core;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Model.Logging;

namespace EmbyNextUpPlugin
{
    /// <summary>
    /// The Emby-facing adapter: maps Emby items, users and user data
    /// onto the pure DTOs the rules engine reads, then reconciles the
    /// user's "Next Up in Series" playlist with the computed picks.
    ///
    /// Reconciliation is idempotent: the playlist is created when
    /// missing, entries that are no longer next-up are removed, new
    /// picks are added, order is restored, and duplicates are never
    /// introduced. Only the one playlist this plugin manages for the
    /// user is ever touched (see ManagedPlaylistStore).
    /// </summary>
    public sealed class NextUpPlaylistRefresher
    {
        public const string PlaylistName = "Next Up in Series";

        private static ManagedPlaylistStore _sharedStore;
        private static readonly object _storeLock = new object();

        private readonly ILibraryManager _libraryManager;
        private readonly IUserDataManager _userDataManager;
        private readonly IPlaylistManager _playlistManager;
        private readonly ILogger _logger;
        private readonly ManagedPlaylistStore _store;

        public NextUpPlaylistRefresher(
            ILibraryManager libraryManager,
            IUserDataManager userDataManager,
            IPlaylistManager playlistManager,
            ILogger logger,
            string dataFolderPath)
        {
            _libraryManager = libraryManager;
            _userDataManager = userDataManager;
            _playlistManager = playlistManager;
            _logger = logger;
            _store = GetSharedStore(dataFolderPath);
        }

        private static ManagedPlaylistStore GetSharedStore(string dataFolderPath)
        {
            lock (_storeLock)
            {
                if (_sharedStore == null)
                {
                    var path = string.IsNullOrEmpty(dataFolderPath)
                        ? null
                        : Path.Combine(dataFolderPath, "managed-playlists.txt");
                    _sharedStore = new ManagedPlaylistStore(path);
                }
                return _sharedStore;
            }
        }

        /// <summary>Refresh one user's playlist from their current progress.</summary>
        public async Task RefreshUserAsync(User user, CancellationToken cancellationToken)
        {
            var libraryIds = GetAudiobookLibraryIds();
            if (libraryIds.Count == 0)
            {
                _logger.Warn("Next Up in Series: no library with collection type 'audiobooks' found; skipping user {0}", user.Name);
                return;
            }

            var items = new List<BaseItem>();
            foreach (var libraryId in libraryIds)
            {
                var found = _libraryManager.GetItemList(new InternalItemsQuery
                {
                    ParentIds = new[] { libraryId },
                    Recursive = true,
                    IncludeItemTypes = new[] { "Audio" }
                });
                if (found != null) items.AddRange(found);
            }
            if (items.Count == 0) return;

            var dtos = new List<AudioItemDto>(items.Count);
            foreach (var item in items)
            {
                UserItemData ud = null;
                try { ud = _userDataManager.GetUserData(user, item); }
                catch { /* an item without readable user data counts as untouched */ }

                dtos.Add(new AudioItemDto
                {
                    Id = item.InternalId,
                    Name = item.Name,
                    Path = item.Path,
                    AlbumId = item.AlbumId == 0 ? (long?)null : item.AlbumId,
                    AlbumName = item.Album,
                    IndexNumber = item.IndexNumber,
                    RunTimeTicks = item.RunTimeTicks,
                    HasUserData = ud != null,
                    PlaybackPositionTicks = ud != null ? ud.PlaybackPositionTicks : 0,
                    Played = ud != null && ud.Played,
                    PlayCount = ud != null ? ud.PlayCount : 0
                });
            }

            // Users with no audiobook progress at all are skipped:
            // no playlist is created for them and nothing is touched.
            if (!dtos.Any(d => d.HasUserData && (d.Played || d.PlaybackPositionTicks > 0 || d.PlayCount > 0)))
                return;

            var inProgressIds = new HashSet<long>(
                dtos.Where(d => d.PlaybackPositionTicks > 0).Select(d => d.Id));

            var picks = NextUpEngine.ComputeNextUp(dtos, inProgressIds);
            var desiredIds = picks.Select(p => p.Item.Id).ToArray();

            var playlist = ResolveManagedPlaylist(user);

            if (desiredIds.Length == 0)
            {
                if (playlist != null)
                {
                    await ClearPlaylistAsync(playlist).ConfigureAwait(false);
                    _logger.Info("Next Up in Series: {0} has no in-progress series left; playlist emptied", user.Name);
                }
                return;
            }

            if (playlist == null)
            {
                var result = await _playlistManager.CreatePlaylist(new PlaylistCreationRequest
                {
                    Name = PlaylistName,
                    User = user,
                    MediaType = "Audio",
                    IsPublic = false,
                    ItemIdList = desiredIds
                }).ConfigureAwait(false);

                var created = ResolveManagedPlaylist(user) ?? FindPlaylistByResultId(result != null ? result.Id : null);
                if (created != null) _store.SetPlaylistId(user.InternalId, created.InternalId);
                _logger.Info("Next Up in Series: created playlist for {0} with {1} item(s)", user.Name, desiredIds.Length);
                return;
            }

            await ReconcileAsync(playlist, desiredIds, user, cancellationToken).ConfigureAwait(false);
        }

        private List<long> GetAudiobookLibraryIds()
        {
            var ids = new List<long>();
            List<MediaBrowser.Model.Entities.VirtualFolderInfo> folders;
            try { folders = _libraryManager.GetVirtualFolders(); }
            catch (Exception ex)
            {
                _logger.ErrorException("Next Up in Series: GetVirtualFolders failed", ex);
                return ids;
            }
            if (folders == null) return ids;

            foreach (var folder in folders)
            {
                if (!string.Equals(folder.CollectionType, "audiobooks", StringComparison.OrdinalIgnoreCase))
                    continue;

                long internalId;
                if (long.TryParse(folder.ItemId, out internalId))
                {
                    ids.Add(internalId);
                    continue;
                }
                Guid guid;
                if (Guid.TryParse(folder.ItemId, out guid))
                {
                    var item = _libraryManager.GetItemById(guid);
                    if (item != null) ids.Add(item.InternalId);
                }
            }
            return ids;
        }

        /// <summary>
        /// Find the playlist this plugin manages for the user: first
        /// the one recorded in the store, otherwise the user's
        /// playlist with the exact name (adopted and recorded).
        /// </summary>
        private Playlist ResolveManagedPlaylist(User user)
        {
            long knownId;
            if (_store.TryGetPlaylistId(user.InternalId, out knownId))
            {
                var byId = _libraryManager.GetItemById(knownId) as Playlist;
                if (byId != null && byId.Name == PlaylistName) return byId;
                _store.Forget(user.InternalId);
            }

            var playlists = _libraryManager.GetItemList(new InternalItemsQuery
            {
                IncludeItemTypes = new[] { "Playlist" },
                Recursive = true,
                User = user
            });
            if (playlists == null) return null;

            var match = playlists.OfType<Playlist>()
                .FirstOrDefault(p => p.Name == PlaylistName);
            if (match != null) _store.SetPlaylistId(user.InternalId, match.InternalId);
            return match;
        }

        private Playlist FindPlaylistByResultId(string resultId)
        {
            if (string.IsNullOrEmpty(resultId)) return null;
            long internalId;
            if (long.TryParse(resultId, out internalId))
                return _libraryManager.GetItemById(internalId) as Playlist;
            Guid guid;
            if (Guid.TryParse(resultId, out guid))
                return _libraryManager.GetItemById(guid) as Playlist;
            return null;
        }

        private List<BaseItem> GetPlaylistEntries(Playlist playlist)
        {
            var children = _libraryManager.GetItemList(new InternalItemsQuery
            {
                ParentIds = new[] { playlist.InternalId }
            });
            return children != null ? children.ToList() : new List<BaseItem>();
        }

        private async Task ClearPlaylistAsync(Playlist playlist)
        {
            var entries = GetPlaylistEntries(playlist);
            if (entries.Count == 0) return;
            var entryIds = entries.Select(e => e.ListItemEntryId).Where(id => id != 0).ToArray();
            if (entryIds.Length > 0)
                await _playlistManager.RemoveFromPlaylist(playlist, entryIds).ConfigureAwait(false);
        }

        private async Task ReconcileAsync(Playlist playlist, long[] desiredIds, User user, CancellationToken cancellationToken)
        {
            var desiredSet = new HashSet<long>(desiredIds);
            var entries = GetPlaylistEntries(playlist);

            // Remove entries that are no longer next-up, and any
            // duplicate of a kept entry.
            var seen = new HashSet<long>();
            var removeEntryIds = new List<long>();
            foreach (var entry in entries)
            {
                if (!desiredSet.Contains(entry.InternalId) || !seen.Add(entry.InternalId))
                {
                    if (entry.ListItemEntryId != 0) removeEntryIds.Add(entry.ListItemEntryId);
                }
            }
            if (removeEntryIds.Count > 0)
                await _playlistManager.RemoveFromPlaylist(playlist, removeEntryIds.ToArray()).ConfigureAwait(false);

            // Add picks that are not present yet (appended; order is
            // fixed by the reorder pass below).
            var present = new HashSet<long>(GetPlaylistEntries(playlist).Select(e => e.InternalId));
            var missing = desiredIds.Where(id => !present.Contains(id)).ToArray();
            if (missing.Length > 0)
                await _playlistManager.AddToPlaylist(playlist, missing, true, user, cancellationToken).ConfigureAwait(false);

            // Restore the shelf order (alphabetical by series, the
            // app's shelf order) with move operations.
            var current = GetPlaylistEntries(playlist);
            for (var i = 0; i < desiredIds.Length && i < current.Count; i++)
            {
                if (current[i].InternalId == desiredIds[i]) continue;
                var j = current.FindIndex(i + 1, e => e.InternalId == desiredIds[i]);
                if (j < 0) continue;
                var entry = current[j];
                if (entry.ListItemEntryId == 0) continue;
                await _playlistManager.MoveItem(playlist, entry.ListItemEntryId, i).ConfigureAwait(false);
                current.RemoveAt(j);
                current.Insert(i, entry);
            }

            _logger.Debug("Next Up in Series: playlist for {0} reconciled to {1} item(s)", user.Name, desiredIds.Length);
        }
    }
}
