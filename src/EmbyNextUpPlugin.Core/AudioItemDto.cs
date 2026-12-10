namespace EmbyNextUpPlugin.Core
{
    /// <summary>
    /// One Audio item from the audiobooks library, flattened to the
    /// fields the next-up rules read, plus the requesting user's own
    /// progress on it. Mirrors the EmbyItem/UserDataDto pair the
    /// Flutter app consumes (lib/emby_api.dart).
    /// </summary>
    public sealed class AudioItemDto
    {
        /// <summary>Emby internal item id (used for playlist operations).</summary>
        public long Id { get; set; }

        public string Name { get; set; }

        /// <summary>Full file path on the server, may be null.</summary>
        public string Path { get; set; }

        /// <summary>Internal id of the owning MusicAlbum, null when the item has none.</summary>
        public long? AlbumId { get; set; }

        /// <summary>The album title as stored on the item (item.Album), may be null.</summary>
        public string AlbumName { get; set; }

        public int? IndexNumber { get; set; }

        public long? RunTimeTicks { get; set; }

        /// <summary>True when a user-data record exists for this user and item.</summary>
        public bool HasUserData { get; set; }

        public long PlaybackPositionTicks { get; set; }

        public bool Played { get; set; }

        public int PlayCount { get; set; }
    }

    /// <summary>One "Next Up in Series" pick: the next book for one series.</summary>
    public sealed class NextUpPick
    {
        public string SeriesName { get; set; }

        public double BookNumber { get; set; }

        /// <summary>Display label, e.g. "Book 6" or "Book 3.5".</summary>
        public string BookLabel { get; set; }

        public AudioItemDto Item { get; set; }
    }
}
