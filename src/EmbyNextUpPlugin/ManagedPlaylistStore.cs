using System;
using System.Collections.Generic;
using System.IO;

namespace EmbyNextUpPlugin
{
    /// <summary>
    /// Remembers which playlist (by internal id) this plugin created
    /// or adopted for each user, so refreshes only ever touch a
    /// playlist the plugin manages. Stored as plain "userId=playlistId"
    /// lines in the plugin's data folder. If the file is lost, the
    /// refresher falls back to adopting the user's playlist with the
    /// exact name "Next Up in Series" (see README, known limitations).
    /// </summary>
    internal sealed class ManagedPlaylistStore
    {
        private readonly string _filePath;
        private readonly Dictionary<long, long> _map = new Dictionary<long, long>();
        private readonly object _lock = new object();

        public ManagedPlaylistStore(string filePath)
        {
            _filePath = filePath;
            Load();
        }

        public bool TryGetPlaylistId(long userId, out long playlistId)
        {
            lock (_lock)
            {
                return _map.TryGetValue(userId, out playlistId);
            }
        }

        public void SetPlaylistId(long userId, long playlistId)
        {
            lock (_lock)
            {
                _map[userId] = playlistId;
                Save();
            }
        }

        public void Forget(long userId)
        {
            lock (_lock)
            {
                if (_map.Remove(userId)) Save();
            }
        }

        private void Load()
        {
            try
            {
                if (_filePath == null || !File.Exists(_filePath)) return;
                foreach (var line in File.ReadAllLines(_filePath))
                {
                    var parts = line.Split('=');
                    long u, p;
                    if (parts.Length == 2 &&
                        long.TryParse(parts[0], out u) &&
                        long.TryParse(parts[1], out p))
                    {
                        _map[u] = p;
                    }
                }
            }
            catch
            {
                // A corrupt state file must never break refreshes; the
                // adopt-by-name fallback covers the gap.
            }
        }

        private void Save()
        {
            try
            {
                if (_filePath == null) return;
                var dir = Path.GetDirectoryName(_filePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                var lines = new List<string>();
                foreach (var kv in _map) lines.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(_filePath, lines.ToArray());
            }
            catch
            {
                // Persistence is best-effort; see Load.
            }
        }
    }
}
