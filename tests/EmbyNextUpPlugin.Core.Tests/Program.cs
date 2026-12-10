using System;
using System.Collections.Generic;
using System.Linq;
using EmbyNextUpPlugin.Core;

// Fixture harness for NextUpEngine. Every fixture encodes a case
// verified against Timothy's real library or the app's source
// (lib/series.dart). Exit code is non-zero when any check fails.
internal static class Program
{
    private static int _failures;
    private static long _nextId = 1;

    private const long Hour = 36000000000L; // 1h in 100ns ticks

    private static AudioItemDto Item(
        string path,
        long? albumId = null,
        string albumName = null,
        int? index = null,
        long? runtimeTicks = null,
        bool played = false,
        long position = 0,
        int playCount = 0,
        bool hasUserData = true)
    {
        return new AudioItemDto
        {
            Id = _nextId++,
            Name = path == null ? "item" : path.Split('/').Last(),
            Path = path,
            AlbumId = albumId,
            AlbumName = albumName,
            IndexNumber = index,
            RunTimeTicks = runtimeTicks,
            HasUserData = hasUserData,
            Played = played,
            PlaybackPositionTicks = position,
            PlayCount = playCount
        };
    }

    private static void Check(string name, bool cond, string detail = "")
    {
        Console.WriteLine((cond ? "PASS  " : "FAIL  ") + name + (cond ? "" : "  -- " + detail));
        if (!cond) _failures++;
    }

    private static void ExpectPick(string name, List<NextUpPick> picks, string series, double number)
    {
        var p = picks.FirstOrDefault(x => x.SeriesName == series);
        Check(name, p != null && Math.Abs(p.BookNumber - number) < 0.001,
            p == null ? "no pick for " + series + " (picks: " + string.Join(", ", picks.Select(x => x.SeriesName + " " + x.BookLabel)) + ")"
                      : "got " + p.BookLabel);
    }

    private static void ExpectNoPick(string name, List<NextUpPick> picks, string series)
    {
        Check(name, picks.All(x => x.SeriesName != series),
            "unexpected pick: " + string.Join(", ", picks.Where(x => x.SeriesName == series).Select(x => x.BookLabel)));
    }

    private static int Main()
    {
        var none = new HashSet<long>();

        // 1. Album route, Star Force shape: one MusicAlbum, IndexNumber
        //    children, all >= 4h, file names carry no series pattern.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 6; i++)
                items.Add(Item($"/AudioBooks/Author/{i:D2} - Book {i} [ASIN].m4b",
                    albumId: 100, albumName: "Star Force Universe", index: i,
                    runtimeTicks: 6 * Hour, played: i <= 2));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("album route: played 1-2 of 6 -> Book 3", picks, "Star Force Universe", 3);
        }

        // 2. Path route with a decimal book number.
        {
            var items = new List<AudioItemDto>
            {
                Item("/AudioBooks/Saga/Saga, Book 3 [A].m4b", albumId: 201, albumName: "Saga, Book 3", runtimeTicks: 8 * Hour, played: true),
                Item("/AudioBooks/Saga/Saga, Book 3.5 [A].m4b", albumId: 202, albumName: "Saga, Book 3.5", runtimeTicks: 5 * Hour),
                Item("/AudioBooks/Saga/Saga, Book 4 [A].m4b", albumId: 203, albumName: "Saga, Book 4", runtimeTicks: 9 * Hour)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("path route: played Book 3 -> Book 3.5", picks, "Saga", 3.5);
            Check("path route: label renders decimal", picks.Count == 1 && picks[0].BookLabel == "Book 3.5",
                picks.Count == 1 ? picks[0].BookLabel : "count " + picks.Count);
        }

        // 3. Chapter-split book must NOT become a series: one album of
        //    short chapter files (< 4h each), first chapter played.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 8; i++)
                items.Add(Item($"/AudioBooks/Wheel/Chapter {i}.m4b",
                    albumId: 300, albumName: "A Chapter-Split Book", index: i,
                    runtimeTicks: 45 * 600000000L, played: i == 1));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("chapter-split album (<4h parts) yields no pick", picks.Count == 0,
                "picks: " + picks.Count);
        }

        // 4. Out-of-order Played item that is NOT a member of either
        //    route (the real Reclaimers case: 3.97h, so the album
        //    route's >=4h gate excludes it, and its file name carries
        //    no "Series, Book N"): the pick stays at the user's actual
        //    position instead of jumping past it.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 6; i++)
                items.Add(Item($"/AudioBooks/Author/{i:D2} - Book {i} [ASIN].m4b",
                    albumId: 100, albumName: "Star Force Universe", index: i,
                    runtimeTicks: 6 * Hour, played: i <= 2));
            items.Add(Item("/AudioBooks/Author/80 - Far Ahead Book [ASIN].m4b",
                albumId: 100, albumName: "Star Force Universe", index: 80,
                runtimeTicks: (long)(3.97 * Hour), played: true));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("out-of-order played non-member does not move the pick", picks, "Star Force Universe", 3);
        }

        // 5. The literal app rule when the far-ahead item IS a full
        //    series member: "next" is measured from the furthest book
        //    started (series.dart: furthest = max of started). This
        //    fixture documents that exact behaviour.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 7; i++)
                items.Add(Item($"/AudioBooks/Author/{i:D2} - Book {i} [ASIN].m4b",
                    albumId: 100, albumName: "Star Force Universe", index: i,
                    runtimeTicks: 6 * Hour, played: i <= 2 || i == 6));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("literal rule: furthest started member is 6 -> Book 7", picks, "Star Force Universe", 7);
        }

        // 6. Completed series: everything played -> no pick.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 3; i++)
                items.Add(Item($"/AudioBooks/Author/{i:D2} - Book {i} [ASIN].m4b",
                    albumId: 100, albumName: "Done Series", index: i,
                    runtimeTicks: 6 * Hour, played: true));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("completed series yields no pick", picks.Count == 0, "picks: " + picks.Count);
        }

        // 7. Mid-book progress: Book 2 is in progress (position > 0,
        //    not played). In the app that book is Continue Listening;
        //    Next Up is the FOLLOWING book.
        {
            var items = new List<AudioItemDto>();
            var b1 = Item("/AudioBooks/Author/01 - Book 1 [ASIN].m4b", albumId: 100, albumName: "Mid Series", index: 1, runtimeTicks: 6 * Hour, played: true);
            var b2 = Item("/AudioBooks/Author/02 - Book 2 [ASIN].m4b", albumId: 100, albumName: "Mid Series", index: 2, runtimeTicks: 6 * Hour, position: Hour / 2);
            var b3 = Item("/AudioBooks/Author/03 - Book 3 [ASIN].m4b", albumId: 100, albumName: "Mid Series", index: 3, runtimeTicks: 6 * Hour);
            items.AddRange(new[] { b1, b2, b3 });
            var picks = NextUpEngine.ComputeNextUp(items, new HashSet<long> { b2.Id });
            ExpectPick("mid-book progress -> next is the following book", picks, "Mid Series", 3);
        }

        // 8. Candidate suppressed when it is in the in-progress set
        //    (the app builds that set from a separate Resume query, so
        //    it can name a candidate the scan shows as untouched; the
        //    whole series is then skipped, per series.dart).
        {
            var items = new List<AudioItemDto>();
            var b1 = Item("/AudioBooks/Author/01 - Book 1 [ASIN].m4b", albumId: 100, albumName: "Skip Series", index: 1, runtimeTicks: 6 * Hour, played: true);
            var b2 = Item("/AudioBooks/Author/02 - Book 2 [ASIN].m4b", albumId: 100, albumName: "Skip Series", index: 2, runtimeTicks: 6 * Hour);
            var b3 = Item("/AudioBooks/Author/03 - Book 3 [ASIN].m4b", albumId: 100, albumName: "Skip Series", index: 3, runtimeTicks: 6 * Hour);
            items.AddRange(new[] { b1, b2, b3 });
            var picks = NextUpEngine.ComputeNextUp(items, new HashSet<long> { b2.Id });
            ExpectNoPick("candidate in in-progress set -> series skipped", picks, "Skip Series");
        }

        // 9. Both routes name the same series: the path route wins
        //    (its numbers cover more of the series).
        {
            var items = new List<AudioItemDto>
            {
                // Path route: books 1-3, played 1-2 -> pick 3.
                Item("/AudioBooks/Dual/Dual Saga, Book 1 [A].m4b", albumId: 401, albumName: "Dual Saga, Book 1", runtimeTicks: 8 * Hour, played: true),
                Item("/AudioBooks/Dual/Dual Saga, Book 2 [A].m4b", albumId: 402, albumName: "Dual Saga, Book 2", runtimeTicks: 8 * Hour, played: true),
                Item("/AudioBooks/Dual/Dual Saga, Book 3 [A].m4b", albumId: 403, albumName: "Dual Saga, Book 3", runtimeTicks: 8 * Hour),
                // Album route on the same display name: played only 1
                // -> would pick 2 if it ran.
                Item("/AudioBooks/Dual/x1.m4b", albumId: 400, albumName: "Dual Saga", index: 1, runtimeTicks: 8 * Hour, played: true),
                Item("/AudioBooks/Dual/x2.m4b", albumId: 400, albumName: "Dual Saga", index: 2, runtimeTicks: 8 * Hour),
                Item("/AudioBooks/Dual/x3.m4b", albumId: 400, albumName: "Dual Saga", index: 3, runtimeTicks: 8 * Hour)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("dual-route series appears once", picks.Count(p => p.SeriesName == "Dual Saga") == 1,
                "count " + picks.Count(p => p.SeriesName == "Dual Saga"));
            ExpectPick("path route wins over album route", picks, "Dual Saga", 3);
        }

        // 10. No progress anywhere -> no picks.
        {
            var items = new List<AudioItemDto>();
            for (var i = 1; i <= 3; i++)
                items.Add(Item($"/AudioBooks/Author/{i:D2} - Book {i} [ASIN].m4b",
                    albumId: 100, albumName: "Untouched Series", index: i, runtimeTicks: 6 * Hour));
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("unstarted series yields no pick", picks.Count == 0, "picks: " + picks.Count);
        }

        // 11. A single book is not a series.
        {
            var items = new List<AudioItemDto>
            {
                Item("/AudioBooks/Author/only.m4b", albumId: 100, albumName: "Standalone", index: 1, runtimeTicks: 6 * Hour, played: true)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("single book yields no pick", picks.Count == 0, "picks: " + picks.Count);
        }

        // 12. Multi-file book on the path route: two files share one
        //     book number; the series still needs a second distinct
        //     number, and the pick is a single item.
        {
            var items = new List<AudioItemDto>
            {
                Item("/AudioBooks/Parts/Parts Saga, Book 1 [A].m4b", albumId: 501, albumName: "Parts Saga, Book 1", runtimeTicks: 2 * Hour, played: true),
                Item("/AudioBooks/Parts/Parts Saga, Book 1 [B].m4b", albumId: 501, albumName: "Parts Saga, Book 1", runtimeTicks: 2 * Hour, played: true),
                Item("/AudioBooks/Parts/Parts Saga, Book 2 [A].m4b", albumId: 502, albumName: "Parts Saga, Book 2", runtimeTicks: 2 * Hour)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("same-number parts collapse; pick is Book 2", picks, "Parts Saga", 2);
        }

        // 13. Shelf ordering is alphabetical by series name (the app
        //     sorts its shelf the same way).
        {
            var items = new List<AudioItemDto>();
            foreach (var s in new[] { "Zeta Tales", "Alpha Tales" })
            {
                items.Add(Item($"/AudioBooks/{s}/{s}, Book 1 [A].m4b", albumId: null, runtimeTicks: 8 * Hour, played: true));
                items.Add(Item($"/AudioBooks/{s}/{s}, Book 2 [A].m4b", albumId: null, runtimeTicks: 8 * Hour));
            }
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("picks sorted by series name", picks.Count == 2 && picks[0].SeriesName == "Alpha Tales" && picks[1].SeriesName == "Zeta Tales",
                string.Join(", ", picks.Select(p => p.SeriesName)));
        }

        // 14. PlayCount alone counts as started (series.dart _started).
        {
            var items = new List<AudioItemDto>
            {
                Item("/AudioBooks/Author/01 - Book 1 [ASIN].m4b", albumId: 100, albumName: "Count Series", index: 1, runtimeTicks: 6 * Hour, playCount: 1),
                Item("/AudioBooks/Author/02 - Book 2 [ASIN].m4b", albumId: 100, albumName: "Count Series", index: 2, runtimeTicks: 6 * Hour)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            ExpectPick("playCount > 0 counts as started", picks, "Count Series", 2);
        }

        // 15. No user-data record at all -> not started.
        {
            var items = new List<AudioItemDto>
            {
                Item("/AudioBooks/Author/01 - Book 1 [ASIN].m4b", albumId: 100, albumName: "Ghost Series", index: 1, runtimeTicks: 6 * Hour, played: true, hasUserData: false),
                Item("/AudioBooks/Author/02 - Book 2 [ASIN].m4b", albumId: 100, albumName: "Ghost Series", index: 2, runtimeTicks: 6 * Hour)
            };
            var picks = NextUpEngine.ComputeNextUp(items, none);
            Check("missing user-data record means not started", picks.Count == 0, "picks: " + picks.Count);
        }

        Console.WriteLine();
        Console.WriteLine(_failures == 0 ? "ALL CHECKS PASSED" : _failures + " CHECK(S) FAILED");
        return _failures == 0 ? 0 : 1;
    }
}
