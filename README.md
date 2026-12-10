# Next Up in Series — Emby Server Plugin

An Emby Server plugin that maintains, for **each user**, a playlist named
**Next Up in Series**: the next book in every audiobook series that user has
started. It is a server-side port of the "Next Up in Series" shelf from the
Emby Audiobook Player app — same series rules, same picks — so the shelf now
exists in Emby itself (web UI, Emby apps) for every account, each computed
from that account's own listening progress.

- Plugin version: 0.1.1
- Target server: Emby Server 4.10 (developed against the 4.10.0.24-beta2
  reference assemblies; TK Emby runs 4.10.3.0)
- Plugin GUID: `41EB9895-F55C-4190-BDA7-AB43129D52F6`

## What it does

On every refresh, for every user who has any progress in the **audiobooks
library** (collection type `audiobooks`):

1. All Audio items in that library are scanned, with the user's own
   played / position / play-count data.
2. The series rules below compute at most one next-up book per
   in-progress series.
3. The user's playlist **Next Up in Series** is reconciled with those
   picks: created if missing, stale entries removed, new picks added,
   order restored. Reconciliation is idempotent — running it twice
   changes nothing the second time — and it never touches any other
   playlist.

Behaviour details:

- Users with **no** audiobook progress are skipped entirely; no playlist
  is created for them.
- If a user previously had picks and now has none (e.g. every started
  series is finished), their existing playlist is **emptied but kept**,
  not deleted.
- Playlist entries are ordered alphabetically by series name — the same
  order as the app's shelf.
- One entry per series: the pick is a single Audio item, exactly as in
  the app. (On this server every book is a single file; multi-file
  "books" are album chapter splits, which the rules deliberately keep
  out — see below.)

## The series rules (ported from the app)

Emby stores no series metadata for these books, so series are derived
two ways, exactly as in `lib/series.dart` of the app:

- **Album route** — Audio items sharing one MusicAlbum, each carrying
  an IndexNumber, form a series ordered by IndexNumber — **but only
  when every item runs ≥ 4 hours**. A multi-file book is also an
  "album", yet its files are chapters/parts (on this server they top
  out near 100 minutes), so the 4-hour gate is what keeps chapter-split
  books from masquerading as series. (Star Force Universe is the album
  route's showcase: one album, 93 numbered children.)
- **Path route** — Audible-style file names containing
  `Series Name, Book N` (an optional `Series` word before the comma;
  decimals like `Book 3.5` allowed) are parsed from the file name —
  the only place the series lives for those books.

Where both routes name the same series, the **path route wins** (its
numbers cover more of the series); the album route only contributes
series the path route did not name.

For each series with at least two books (and two distinct numbers):

- A book counts as **started** when the user has a saved position, the
  played flag, or a play count on it.
- **Next** is the first unstarted book after the **furthest** started
  book. A book currently in progress (saved position) is Continue
  Listening, not Next Up — the pick is the book after it.
- A candidate that is itself in progress is not proposed.

## Refresh triggers

- **Startup**: once when the server starts.
- **Scheduled**: every 6 hours. The task appears in
  Dashboard → Scheduled Tasks (Library category) as
  **"Refresh Next Up in Series playlists"** — running it there is the
  manual refresh.
- **On progress**: when a user starts, advances, finishes, or
  marks/unmarks an audiobook, that user's playlist refreshes after a
  90-second quiet period (debounced, so a listening session doesn't
  trigger a rebuild per progress report).

## Install

The plugin is a **single self-contained DLL** — the rules engine is
compiled into it. (v0.1.0 shipped the engine as a second
`EmbyNextUpPlugin.Core.dll`; Emby loads plugins-folder DLLs in
isolation, the cross-reference never resolved, and every refresh
failed with `FileNotFoundException` — no playlists were created.
v0.1.1 fixes that by shipping one assembly.)

1. Take `EmbyNextUpPlugin-v0.1.1.dll` from `dist/` (or the release
   zip, which contains just that DLL and this README).
2. **Upgrading from v0.1.0?** First delete
   `EmbyNextUpPlugin-v0.1.0.dll` **and** `EmbyNextUpPlugin.Core.dll`
   from the plugins folder, so only the new single DLL remains.
3. Copy the DLL into Emby's **plugins folder**: the `plugins`
   directory inside Emby's config/data folder (Dashboard → Settings →
   Paths shows the exact location on your install; on tkserver it is
   the `plugins` folder under the Emby config directory).
   The DLL may be renamed to `EmbyNextUpPlugin.dll` if preferred;
   its identity is internal.
4. **Restart Emby Server.** The startup refresh should create the
   per-user **Next Up in Series** playlists on its own.
5. Check Dashboard → Plugins for **Next Up in Series Playlists**, and
   the server log for lines tagged `EmbyNextUpPlugin`. If the
   playlists don't appear, run the scheduled task manually
   (Dashboard → Scheduled Tasks → "Refresh Next Up in Series
   playlists") and check the log again.

To uninstall: remove the DLL from the plugins folder and restart.
The playlists it created stay behind (they are ordinary playlists —
delete them in Emby if unwanted). A small state file,
`managed-playlists.txt`, is kept in the plugin's data folder; it only
records which playlist id belongs to which user.

## Which playlist is "ours"?

The plugin manages, per user, the playlist it created. It records the
playlist id in its state file; if that record is missing (first run,
state lost), it **adopts** the user's existing playlist with the exact
name "Next Up in Series". Consequence: if you keep a hand-made
playlist with that exact name, the plugin will adopt and manage it.
Rename yours if you want it left alone.

## Known limitations

- **Verified live on tkserver (2026-12-10).** v0.1.0's first live
  install is what exposed the two-DLL loading failure described
  under Install; the plugin loaded and its task ran, but no refresh
  could complete. v0.1.1 (single assembly) was then installed and
  the server restarted: the plugin loaded as 0.1.1.0, the startup
  refresh completed, and the owner's "Next Up in Series" playlist
  was created with 6 books. Also verified by compilation against
  the real Emby 4.10 assemblies, a reflection smoke check of the
  built DLL (including: no reference to a separate Core assembly,
  engine types present inside the plugin assembly), and a fixture
  test-suite for the rules engine (17 checks, including every case
  below).
- **Faithful to the app, quirks included.** On the real library
  (checked 2026-12-09), Star Force Universe's pick is Book 35, not
  Book 32: the files for Books 32–34 don't carry the
  "Series, Book N" pattern in their names, and Book 32 (2.9 h) is
  under the album route's 4-hour gate, so both routes skip past
  them. The app has the same behaviour for the same reason; fixing
  it means changing the shared rule, deliberately not done here.
  Relatedly, the out-of-order played Book 80 (Reclaimers, 3.97 h)
  does **not** disturb the pick: at 3.97 h it fails the album
  route's gate and its file name doesn't parse, so it is not a
  member of either route. If a far-ahead book *is* a full member of
  a series and is marked played, the app rule measures "next" from
  it (furthest started wins) — that literal behaviour is preserved
  and covered by a test fixture.
- Removal/reorder reconciliation relies on playlist entry ids as
  returned by Emby's item queries (`ListItemEntryId`).
- The scan is a full pass over the audiobooks library per user
  (about 3.5k items on tkserver) — trivial at the 6-hour cadence and
  for one user per progress event, but it is not incremental.
- No configuration UI in 0.1.1: the playlist name, rules and cadence
  are fixed, mirroring the app.

## Building

Requires the .NET 8 SDK.

```sh
dotnet build EmbyNextUpPlugin.sln -c Release
dotnet run --project tests/EmbyNextUpPlugin.Core.Tests -c Release
```

Layout:

- `src/EmbyNextUpPlugin.Core` — the pure rules engine (no Emby
  references): DTOs + `NextUpEngine`, a line-for-line port of the
  app's `computeNextUp`. This project is the engine's single source
  and what the tests exercise; it is **not** shipped as its own DLL.
- `src/EmbyNextUpPlugin` — the Emby adapter: `Plugin` (entry point,
  progress-event debounce), `RefreshNextUpTask` (the scheduled task),
  `NextUpPlaylistRefresher` (item/user mapping + playlist
  reconciliation). The Core sources are linked into this project and
  compiled into the one shipped assembly (see Install for why).
- `tests/EmbyNextUpPlugin.Core.Tests` — console fixture harness for
  the rules (album route, decimal path books, chapter-split
  exclusion, out-of-order played items, completed series, mid-book
  progress, route precedence, ordering).
- `tools/SmokeCheck` — reflection-only verification of the built
  plugin assembly against the Emby 4.10 references.

## Changelog

- **0.1.1** — Fixed: single-assembly build. v0.1.0 shipped the rules
  engine as a separate `EmbyNextUpPlugin.Core.dll`, which Emby could
  not resolve at runtime (plugins-folder DLLs load in isolation), so
  every refresh threw `FileNotFoundException` and no playlists were
  created. The engine is now compiled into the one plugin DLL.
- **0.1.0** — Initial release (two-DLL packaging; superseded).
