using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace EmbyNextUpPlugin.Core
{
    /// <summary>
    /// The "Next Up in Series" rules, ported line-for-line from the
    /// Emby Audiobook Player app (lib/series.dart, computeNextUp).
    /// Pure logic over <see cref="AudioItemDto"/>s: no Emby types, so
    /// the exact behaviour the app ships is testable in isolation.
    ///
    /// Two independent series shapes exist on Timothy's server:
    ///  - Album series: many books share one MusicAlbum and carry an
    ///    IndexNumber each (Star Force Universe). Only albums of LONG
    ///    items count: a multi-file book is also an "album", but its
    ///    files are parts/chapters that top out near 100 minutes,
    ///    while real books run 4+ hours, so the album route requires
    ///    >= 4h per item.
    ///  - Path series: each book is its own album, and the series
    ///    name + book number exist only in the file name, in
    ///    Audible style: "...: Series Name, Book 4 [ASIN].m4b".
    ///    Emby stores no SeriesName for these items.
    ///
    /// "Next" is measured from the furthest book started in the
    /// series. A candidate already in progress is not proposed.
    /// </summary>
    public static class NextUpEngine
    {
        /// <summary>4 hours in 100ns ticks (the app's longBookTicks).</summary>
        public const long LongBookTicks = 144000000000L;

        private static readonly Regex BookPattern = new Regex(
            @"^(.+?)(?:\s+Series)?\s*,\s*Book\s+(\d+(?:\.\d+)?)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private sealed class SeriesBook
        {
            public AudioItemDto Item;
            public double Number;
        }

        /// <summary>
        /// Parse (series name, book number) from an Audible-style file
        /// name. The name segment before the extension is split on
        /// ':' and each segment is tried in order, exactly as the app
        /// does. Returns false when the name carries no series.
        /// </summary>
        public static bool TryParsePathSeries(string path, out string seriesName, out double bookNumber)
        {
            seriesName = null;
            bookNumber = 0;
            if (path == null) return false;

            var file = path.Split('/').Last();
            foreach (var rawSegment in file.Split(':'))
            {
                var m = BookPattern.Match(rawSegment.Trim());
                if (m.Success)
                {
                    double n;
                    if (double.TryParse(m.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out n))
                    {
                        seriesName = m.Groups[1].Value.Trim();
                        bookNumber = n;
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool Started(AudioItemDto i)
        {
            if (!i.HasUserData) return false;
            return i.PlaybackPositionTicks > 0 || i.Played || i.PlayCount > 0;
        }

        private static string FmtNum(double n)
        {
            return n == Math.Truncate(n)
                ? ((long)n).ToString(CultureInfo.InvariantCulture)
                : n.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Compute the next book for every series the user has started.
        /// </summary>
        /// <param name="scan">Every Audio item in the audiobooks library.</param>
        /// <param name="inProgressIds">
        /// Ids of items the user currently has in progress (saved
        /// position &gt; 0) — the app's Continue Listening set. A
        /// candidate in this set is not proposed.
        /// </param>
        public static List<NextUpPick> ComputeNextUp(IReadOnlyList<AudioItemDto> scan, ISet<long> inProgressIds)
        {
            var byAlbum = new Dictionary<long, List<SeriesBook>>();
            var byAlbumOrder = new List<long>();
            var bySeries = new Dictionary<string, List<SeriesBook>>();
            var bySeriesOrder = new List<string>();
            var seriesDisplay = new Dictionary<string, string>();

            foreach (var item in scan)
            {
                if (item.AlbumId.HasValue &&
                    item.IndexNumber.HasValue &&
                    (item.RunTimeTicks ?? 0) >= LongBookTicks)
                {
                    List<SeriesBook> list;
                    if (!byAlbum.TryGetValue(item.AlbumId.Value, out list))
                    {
                        list = new List<SeriesBook>();
                        byAlbum[item.AlbumId.Value] = list;
                        byAlbumOrder.Add(item.AlbumId.Value);
                    }
                    list.Add(new SeriesBook { Item = item, Number = item.IndexNumber.Value });
                }

                string name;
                double num;
                if (TryParsePathSeries(item.Path, out name, out num))
                {
                    var key = name.ToLowerInvariant();
                    List<SeriesBook> list;
                    if (!bySeries.TryGetValue(key, out list))
                    {
                        list = new List<SeriesBook>();
                        bySeries[key] = list;
                        bySeriesOrder.Add(key);
                    }
                    list.Add(new SeriesBook { Item = item, Number = num });
                    seriesDisplay[key] = name;
                }
            }

            var results = new Dictionary<string, NextUpPick>();

            void Consider(string display, List<SeriesBook> books)
            {
                if (books.Count < 2) return;
                if (books.Select(b => b.Number).Distinct().Count() < 2) return;
                var started = books.Where(b => Started(b.Item)).ToList();
                if (started.Count == 0) return;
                var furthest = started.Max(b => b.Number);
                var upcoming = books.Where(b => b.Number > furthest)
                    .OrderBy(b => b.Number)
                    .ToList();
                if (upcoming.Count == 0) return;
                var candidate = upcoming[0].Item;
                if (inProgressIds.Contains(candidate.Id)) return;
                if (candidate.PlaybackPositionTicks > 0) return;
                results[display.ToLowerInvariant()] = new NextUpPick
                {
                    SeriesName = display,
                    BookNumber = upcoming[0].Number,
                    BookLabel = "Book " + FmtNum(upcoming[0].Number),
                    Item = candidate
                };
            }

            // The path route runs first: where both routes see the
            // same series, the file-name numbers cover more of the
            // series than the album's long items do, so the album
            // route only contributes series the path route did not
            // name.
            foreach (var key in bySeriesOrder)
            {
                Consider(seriesDisplay[key], bySeries[key]);
            }
            foreach (var albumId in byAlbumOrder)
            {
                var books = byAlbum[albumId];
                var display = books[0].Item.AlbumName ?? "Series";
                if (results.ContainsKey(display.ToLowerInvariant())) continue;
                Consider(display, books);
            }

            var outList = results.Values.ToList();
            outList.Sort((a, b) => string.CompareOrdinal(
                a.SeriesName.ToLowerInvariant(), b.SeriesName.ToLowerInvariant()));
            return outList;
        }
    }
}
