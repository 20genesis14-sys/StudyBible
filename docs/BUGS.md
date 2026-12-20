# BUGS.md — log of fixed bugs and flaws

Format: date, symptom, cause/fix, commit. New entries on top.
If the agent could have caught or prevented the bug, add a
`harness-gap:` line naming the missing rule/check/skill — it feeds
the improvement loop ([AGENT-HARNESS.md](AGENT-HARNESS.md)).

## 2026-12-20

- **.NET (Stage 1–2) — lost updates in `ChapterNavigationLoader`** under parallel
  continuations: plain counter increments raced; fixed with `Interlocked` counters
  (`c5a34f4`), proven by a 20/20 flaky-test run and three full-suite runs.
- **.NET Stage 2 — non-writable `.sbcache` directory** surfaced as a raw failure
  instead of a clean `ModuleException Io`; fixed in `e959032`, covered by
  `0cfa188`. The headless host now catches `ModuleException`/`IOException` at the
  top level and exits with code 2 (`91e233c`).
- **.NET canonical meta hashed by UTF-16 code units** instead of UTF-8 bytes
  (`d878a6d`); fixed by sorting canonical meta as UTF-8 bytes.
- **Headless golden renders (M6 review, `4406772`)**: superscript verse numbers
  and unnumbered italic superscriptions were wrong, self-checks hardened.
- **Stage 2 review fixes**: strict userdata archive validation and scalar-accurate
  stamping (`d5f1fd6`); xref end recovery, window saturation and index count width
  (`47acee0`).
- Stage 2 on-device verification found no defects: linux-x64 integrated run 6/6
  PASS, PKJ110 final run 9/9 byte-identical to the host oracle (journals in the
  archive, see [HISTORY.md](HISTORY.md)).

## 2026-12-16

- **Interlinear (shipped Flutter app)**: `ui.Paragraph` was rebuilt per frame —
  LRU cache with `dispose` and `font_id=0` validation (`050da3b`), exact font-size
  cache key (`6e6d387`); chapter-switch race guarded by a generation counter
  (`ec0e599`); landscape overflow of the scrolling header removed (`1091e93`);
  unfoldingWord prefixes in Strong's numbers cleaned before lookup (`4274607`).
- **Thematic search**: word-form stem anchor plus substantive FTS evidence and
  the "By books" scroll (`93aa2bd`); function words no longer count as evidence in
  the anchor or in FTS (`da961b5`); scroll reset on a new query and a threshold for
  an empty topic result (`1cf868e`).
- The same day's UI audit findings (resources, crashes, stuck states, recognizer
  ownership) were fixed under the audit lanes; the audit report and bug-fix report
  are archived (see [HISTORY.md](HISTORY.md)).

## 2026-12-14

- **Active chapter switching accumulated Dart/UI and module-cache memory on
  Android** — on OPPO PKJ110 the repeated scenario (start, open Isaiah 63,
  scroll, fourteen forward chapter switches to Jeremiah 11) grew TOTAL PSS
  from about 300 MB to 553 MB; Unknown reached 255.5 MB, Native Heap 108 MB
  and the Dart heap after an explicit VM-service GC 83.8 MB. Cause: several
  independent caches were formally present but too loose or unbounded for a
  phone: 512 chapters per lazy module, unbounded single-verse text and note
  text memoization, an entry-unbounded line cache, an unbounded native
  `MODULES` connection map and a 64 MiB SQLite mmap window per file-backed
  connection. Fixed under the owner-approved memory-bounds contract in
  DECISIONS 2026-12-14: lazy chapters 64/module with access-order eviction;
  verse texts 1024/module and note text futures 256 globally, both LRU;
  rendered lines 512/pane with deferred recognizer disposal preserved;
  native module connections 6 LRU; SQLite `mmap_size` 8 MiB plus
  `cache_size=-2000` (2 MiB). Profile builds are signed with the release
  key when `key.properties` exists so the measurement APK installs over the
  owner's app without deleting userdata. Regressions:
  `test/chapter_lru_test.dart`, `test/line_cache_test.dart`,
  `crates/studybible-store/tests/it/module.rs` and
  `api::module::tests::module_connections_are_access_order_bounded`.
  Verification: `cargo test -p studybible-store` 28 passed,
  `cargo test -p studybible_flutter_bridge` 8 passed, `flutter test`
  57 passed + 20 skipped, `flutter analyze` only the five pre-existing
  bench infos.

  Same-device repeat, profile arm64 APK SHA-256 `e5471a2d…814b1f5d`,
  installed with `adb install -r` (no uninstall; userdata kept). The UI
  ended exactly at Jeremiah 11 after the same fourteen swipes:

  | point | Unknown | Native Heap | TOTAL PSS | Dart heap after GC |
  |---|---:|---:|---:|---:|
  | before fix, start | ~112–115 MB | 39.5 MB | ~300 MB | 14.7 MB |
  | before fix, after 14 switches | 255.5 MB | 108 MB | 553 MB | 83.8 MB |
  | after fix, start/home | 24.0 MB | 39.2 MB | 220.6 MB | 15.6 MB |
  | after fix, reader opened | 53.7 MB | 54.9 MB | 341.9 MB | 26.3 MB |
  | after fix, after 14 switches | 59.5 MB | 106.2 MB | 383.9 MB | 29.9 MB |
  | after fix, settled 20 s later | 58.5 MB | 107.0 MB | 383.8 MB | 29.7 MB |

  Endpoint-to-endpoint the fix removes 169.1 MB of TOTAL PSS growth
  (-30.6%), 196.0 MB of Unknown (-76.7%) and 53.9 MB of retained Dart heap
  (-64.3%). Native Heap at the endpoint is unchanged within noise
  (108 → 106.2 MB); the remaining native footprint is not attributed to the
  removed unbounded Dart/UI caches and needs a separate native allocator
  profile before further tuning. Raw meminfo/VM-service captures are in the
  local run artifacts, not in the repository.
  `harness-gap:` memory decisions were previously justified by cache
  existence and desktop tests; require a same-device before/after table for
  any cache-cap change that claims a mobile memory effect.

## 2026-11-19

- **Switching the text layout lost the reading position; the Book feed
  label went stale** — found in the device pass (compact phone, two panes).
  (1) Paragraphs ↔ Book feed replaces the pane's scroll view (the feed is a
  different `ListView`), so the scroll position reset and the feed opened at
  chapter 1. Fix: the reading screen watches `settings.layoutMode`; on a
  change it snapshots every pane's visible position (the notification fires
  before the rebuild frame, while the old scrolls are still attached) and
  seeks the panes back after the new lists build. (2) In the Book feed the
  pane label showed the navigation chapter (`_ch`), which only updates on
  tap, so scrolling left the label on an old chapter. Fix: in feed mode the
  label shows the chapter at the reading line, refreshed once per chapter
  boundary on scroll end. Regressions: `test/layout_switch_test.dart`,
  `test/book_feed_label_test.dart`. Related, recorded not fixed: "Unknown"
  private dirty grows ~16 -> ~134 MB over an active session; app-side
  collections are bounded by design (chapter LRU 512/module, note prefetch
  ~300 chapters, history 250) — the residue is Dart-VM heap retention;
  needs on-device profiling before any change.
  `harness-gap:` the deleted layout-switch coverage (ADR 0042) was the only
  test that changed `layoutMode` while a reader was mounted; keep a
  layout-switch regression whenever reader boot tests exist.

- **Android settings did not survive a restart** — after an app restart the
  Settings screen showed defaults, and changes such as word highlight or the
  module cache size were lost. Cause: settings, progress and workspace load in
  parallel at startup; each first call opened its own `userdata.db`
  connection, and the migrating opens raced on the write lock. The loser got
  "database is locked", the bridge guard swallowed it, and Settings fell back
  to defaults. The race was older (opens always wrote), but the transactional
  migration open (98093be) widened it. Fix: the bridge opens a path once under
  the cache lock, and `UserData::open` sets a 5 s busy timeout. Regression:
  `concurrent_first_opens_share_one_connection` failed with "database is
  locked" before the fix and passes after it; device check below.
  `harness-gap:` bridge errors go to stderr only, so the in-app error log
  showed "no errors"; record-level tests never opened userdata concurrently.
## 2026-11-10

- **Linked reader stays still during Android scrolling, then jumps** —
  coordinate conversion was correct, but every scroll event restarted a
  trailing 150 ms timer. Following then used iterative verse jumps and
  suppressed the follower as an input source for 1.5 s. Fixed in `2b5512a`:
  coalesce current position per frame, map adjacent verse markers and their
  measured local progress, cache bounded mapping results, suppress echo by
  input ownership and cancel obsolete lazy seeks. Preserve chapter/verse
  conversion rather than matching whole-chapter percentages.
  The held-drag regression failed on the old code with peer offset 0, then
  passed after the fix. Seven new regressions cover continuous/intra-verse
  motion, immediate leadership reversal, unequal translations, unlink during
  drag, the final verse, fling motion and peer closure. Full Flutter suite:
  234/234 passed; analyzer has only the five existing bench-test infos.
  Android device confirmation and real-device resource checks remain pending.
  `harness-gap:` earlier tests checked only eventual coordinates after waiting,
  not the follower's movement while a gesture or fling was still active.

## 2026-10-19

- **Three Strong's layers were packed in a foreign container and were
  silently dead** — `russyn-strongs.sbz`, `rusb-strongs.sbz`,
  `engbsb-strongs.sbz` (in `STUDYBIBLE_DATA/modules` and
  `work/strongs/layers`) began with zlib magic `78 DA` instead of `SBZ1`.
  `sbz::is_sbz` requires `SBZ1`, so `Module::open` failed with "file is
  not a database" — and `find_strongs_layer` returned the first *existing*
  path, so the broken `.sbz` shadowed a working `.sb` sibling: the
  layer simply did not apply, without a single trace in the log. The
  flagship Russian layer (`russyn-strongs`, 570 792 links) was affected.
  Fixed: `find_strongs_layer` accepts only a readable container and
  reports skipped candidates through `@layer_status:<id>` into
  «Diagnostics»; `studybible module reindex` repairs the container on a
  copy (backup + atomic rename) and prints a receipt with the logical
  digest of `links` before and after. All three repaired, digests
  unchanged; no non-SBZ1 container is left in the data directory.
  `harness-gap:` the harness had no check that a produced artifact is
  *readable by our own reader* — a `module check` run over every artifact
  in the data directory would have caught it the day it appeared.
- **The indexed pass lost verses of a multi-number cell** — the first
  version of the fast path compared the whole `links.strong` cell with
  the queried code, so the verse `JOS 17:15` (`H1254A H0776G`) was
  missing from the output of `H1254A` (43 verses instead of 44). Caught
  by the old-vs-new differential run before acceptance, not by the user.
  Fixed: a suffixed key uses two patterns (`H1254A`, `H1254A *`), and the
  `links_extra` table supplies numbers standing in a cell not first.
  Regression tests: `strong_fast_path_matches_scan` (both cell shapes,
  scan vs index), `strong_window_pages_match_full_list`,
  `strong_noncanonical_codes_fall_back_to_scan`.
  `harness-gap:` a behaviour-preserving optimisation needs a differential
  oracle (old path vs new path over real data) as an acceptance
  condition; the plan carried one, which is why the defect was found.
- **The indexed pass found only the zero-padded spelling of a number** —
  the fast path built its prefix pattern from the canonical form
  (`H0430*`), while 280 cells in `engbsb-strongs` are written without
  padding (`H430`); the scan compares the *number* and finds both. The
  verses ECC 3:13 and EZR 3:9 silently disappeared from the answer to
  `H0430` (2227 instead of 2229), and the empty-result rescan did not
  fire because the answer was not empty. Found by widening the
  differential run from 5 codes on one layer to 18 codes on all six
  layers — the first, narrower run had missed it. Fixed: a key now
  builds patterns for both spellings (deduplicated); a measurement over
  all six layers confirmed the cells use only these two forms, so the
  set is complete. Regression test
  `strong_unpadded_cells_found_by_both_paths` (both spellings, both
  directions, against the scan).
  `harness-gap:` a differential oracle must cover **every** artifact and
  a code set that includes the awkward spellings (unpadded, 5-digit uW,
  lowercase aliases), not the first few codes on one layer.
- **Reverse Strong's search wrote a tens-of-megabytes `.idx` cache it
  never read** — `module_strong_search` opened `SearchIndex` with
  `'$modulePath.idx'`, which for a `.sbz` is a fresh cache file next to
  the module (and a rebuild on any hash change); `search_strong` reads
  the module tables directly and never touches that cache. Fixed:
  `SearchIndex::without_cache` on the bridge path and in the CLI.

## 2026-10-18

- **Desktop notes panel lost scroll position on every rebuild** —
  the side panel's `ScrollController()` was created inline in
  `build()`; hiding the control bar, a TTS tick or a selection
  produced a new controller each pass — the panel jumped to the top
  and old controllers leaked. Fixed: the controller is a state field
  (`_notesCtrl`), disposed with the screen.
- **Navigation rewrote a global setting on every back/forward step** —
  `_applyLocation` restored the compare-module list from the position
  snapshot by assigning `Settings.interleavedModules` directly: a
  userdata write per navigation, no notify, and a pane state (ADR 0019)
  leaking into persistent settings. Fixed: the snapshot list goes to a
  screen override field (`_interleavedOverride`); settings change only
  on explicit user choice.
- **Latent: cached second-line widgets held disposed recognizers** —
  the old `_lineCache` entries kept `GestureRecognizer`s that the
  per-frame rotation had already disposed one frame after their build;
  taps on cached compare/interlinear lines could silently die. Fixed
  by ownership in `ChapterLineCache` (ADR 0030): recognizers belong to
  the cache entry, disposed post-frame on eviction/clear/dispose.
- **Search silently empty on packed `.sbz` modules (OQ 54)** — the
  embedded-FTS fast path, the glob `scan` and `search_notes_with_layer`
  reopened `module.path()` as SQLite; for a compressed module that is
  not a database, and the bridge guard turned the error into empty
  results. Unnoticed locally: the module scan skips an `.sbz` when a
  same-named `.sb` exists next to it. Fixed: `SearchIndex<'m>` borrows
  the live `module.conn()` (the `search_strong` pattern); regression
  tests pack a fixture into a real SBZ1 container and assert results
  (`4cc7860`).
- **Navigation killed read-aloud** — `_applyLocation` began with
  `_stopTts()`: a chapter swipe or a verse tap stopped playback
  outright, and opening Search/History silenced it too. Fixed: screen
  locations no longer touch the queue; a verse location restarts the
  new chapter's queue at the target verse once it loads
  (`_ttsResumeChapter`, `TtsService.start(…, from:)`); manual controls
  cancel a stale resume (`d7eed0f`).
- **Hardcoded compare default** — the second compare translation fell
  back to literals `'engwebp'`/`'russyn'`. Now the user's explicit
  choice is kept separately and the dynamic default is the first
  installed module different from the main one; the literal remains
  only as the last resort when a single module is installed
  (`d7eed0f`).
- **Prototype placeholder in the reader** — a missing chapter showed
  «Эта глава не выгружена в прототип». Now loading shows a spinner and
  an absent book/chapter shows a proper message with a hint
  (`22acce2`).
- **Silent error swallowing** — settings load/save, font loading and
  module fallbacks discarded errors. Added `ErrorLog` (200-record ring
  buffer) and a «Диагностика» section in Settings: count, record list,
  copy to clipboard, clear (`bafcff1`).
- **Mini-player and slider rebuilds** — the player position followed
  the hidden control bar only on the next verse tick (bar visibility is
  now a listened notifier), and the player slider triggered a
  full-screen `setState` per pixel (own notifier now) (`d7eed0f`).

## 2026-10-16

- **Flutter tests raced on a shared `userdata.db`** — `flutter test`
  runs test files in parallel isolates, but `_userdataPath()` handed
  every isolate the same `%TEMP%/studybible-test/userdata.db`: `hist*`
  rows and settings left by previous runs and concurrent files broke
  history dedup (`touchSearch` saw 2 entries instead of 1, `touchDict`
  3 instead of 2) and `Settings.load` defaults. Fixed: every isolate
  now gets its own fresh `createTempSync('studybible-test-')`
  directory, cached per isolate.
- **Voice-settings roundtrip test waited for a row in the legacy
  `mark` table** — settings moved to `meta` via
  `settings_save`/`settings_load` long ago, while the test polled
  `entriesList('mark')` where a `settings` row never appears. Fixed:
  poll `bridgeSettingsLoad()` for the `com.test.tts` marker in the
  JSON.
- **Stale expectations after semantic changes** — `TextSpanDoc.strong`
  returns the full multi-Strong list (`"H1 H2"`) while the test
  expected the first one; the verse letter segment (`ESG 1:1a`) is
  preserved since `VerseKey.segment` while the test expected it to be
  dropped. Tests updated to the documented semantics.
- **`vrs_parser.dart` dropped the verse segment — diverged from the
  core golden** — after `VerseKey.segment` landed in core and
  `vrs_golden.json` was regenerated with segments (`ESG 1:1a`,
  `ESG 10:3a..i`), the Dart port still discarded the letter, polluting
  `to_org`/`from_org` with self-mappings (golden tests `eng` and `rso`
  failed). Fixed: ported `segment` (0 = whole verse, 1..26 = a..z),
  segment-aware table keys, segment propagation across ranges, and in
  `convert` — whole-verse lookup with the segment re-applied to
  segment-less results.
- **`assets/modules/*.sbz` duplicated ~11 MB in the web bundle** —
  Flutter copied the native-seeding `.sbz` into
  `build/web/assets/assets/modules/` while the web bridge actually
  fetches modules from `web/modules/`; the assets copy was dead weight
  in every deploy. Fixed: `scripts/build-web.ps1` runs
  `flutter build web` and strips the duplicated directory.

## 2026-10-14

- **Reader mutated shared highlight/TTS cursors on `_ReadingScreenState`
  during build (Group 2)** — `_hlRaw`, `_ttsInVerse`, `_ttsWordCtx`,
  `_ttsRaw`, `_ttsLead` and `_ttsLeadDone` lived as mutable fields on
  the screen state, `_spansOf` lost the active verse across poetry block
  boundaries when a verse spanned multiple blocks without a repeated
  verse marker, and `_verseSpans` defaulted `hlWord` to `false` (muting
  per-word TTS highlight in verse-per-line mode). Fixed: moved the
  counters into a local `_SpanRenderCursor` passed through block/verse
  rendering and enabled `hlWord` for main-text lines.
- **Selection toolbar "Copy" copied raw spacing glyphs without a verse
  reference (Group 3)** — the stock copy action in `SelectionArea`
  copied em-spaces (`\u2003`), note dots (`\u00B7`) and inline verse
  numbers without book/chapter/verse or translation title. Fixed: the
  copy button in `_selectionMenu` strips service glyphs and formats a
  clean citation `«Text…» (Gen 1:1–3, Translation)`.
- **Group 1 bridge and `userdata.db` bottlenecks** — (1) opening a
  chapter or toggling a bookmark/highlight fetched all user records
  across all 66 books via four full-table `entriesList` calls; (2)
  every `userdata.db` bridge call opened a new SQLite connection and
  re-ran schema checks; (3) settings, reading position and navigation
  history shared `Kind::Mark` with user bookmarks; (4) `search_notes`
  ignored the external `openbible-xrefs` layer and returned verse `0`
  for heading notes; (5) native `module_doc`/`chapter_doc` serialized
  Rust structs to JSON strings only to `jsonDecode` them in Dart.
  Fixed: added `entries_for_chapter` (`entries_chapter`), cached
  `UserData` connections in `USERDATA`, moved settings/position to
  `meta` and history to `Kind::History` (`hist`) with automatic
  migration, extended `search_notes` to scan the active xref layer and
  return verse `1` for heading notes, and added typed FRB loaders
  `module_doc_typed` / `chapter_doc_typed`.
- **Mojibake in `kFullNameMod` (`lib/data.dart`)** — the 66 full Russian
  book titles for the `modern` name layout were double-encoded
  (UTF-8 bytes read as CP866 and saved back as UTF-8), showing garbled
  box-drawing characters on the Bible grid when both `bookFullNames`
  and `bookNames == 'modern'` were enabled. Restored to clean UTF-8.
- **`entry_add` re-unpacked `.sbz` on every chapter navigation and note/
  highlight save** — `api::userdata::resolve_module` called `open_any`
  instead of the shared `MODULES` cache (`open_cached`) and had no
  fast-path skip for service pseudo-modules (`""`, `"*"`, `"settings"`)
  or `hist*` history marks, so every `history.touch` unpacked the
  entire `.sbz` into memory just to read `meta`. Fixed: service/history
  records skip module resolution; real modules reuse `open_cached`.
- **`Settings.load` / `Settings._save` fetched the entire `mark` table
  and could race** — `bridgeEntriesList('mark')` was called without
  `module: 'settings'`, pulling all bookmarks and reading history into
  Dart on every setting change, and concurrent `_save()` calls could
  insert duplicate settings rows. Fixed: pass `module: 'settings'` and
  serialize `_save()` calls.
- **Desktop footnotes toolbar button only opened the side pane** —
  `_openNotes()` set `_notesOpen = true` on wide screens instead of
  toggling it. Fixed: `_notesOpen = !_notesOpen`.
- **Web cold start pulled ~28 MB — every bundled font** — the engine's
  glyph-fallback probe downloaded each of the 22 families declared in
  the manifest plus canvaskit/skwasm from the gstatic CDN. Measured
  with a headless-Edge CDP run (serve_web.py + script outside the
  repo): 28.5 → 12.8 MB after fixes. Fix: PaperMono/RobotoSerif/
  CharisSIL cut from the bundle (enum values kept as tombstones —
  the setting stores an index), the optional reading fonts (PTSerif,
  Lora, Alegreya, SourceSerif4) removed from the font manifest and
  loaded lazily via `FontLoader` (`ensureReadingFontLoaded`,
  `kLazyReadingFontAssets`), web built with
  `--no-web-resources-cdn` so skwasm is served locally.
- **The `assets/modules/` copy of `.sbz` in the web bundle** — the
  pubspec `assets:` entry duplicates `modules/` (~11 MB of extra
  deploy weight; not fetched at startup). Kept — native seeding needs
  it; noted so the web deploy can prune it.

## 2026-10-12

- **`Module::open_bytes`: buffer smaller than the data being copied for
  modules > 2 GiB** — the size was truncated to `i32::MAX` for
  `sqlite3_malloc` while `len` bytes were copied (out-of-bounds write).
  Now a size above the `i32`/limit is rejected with `BadFormat`; empty
  input gives a clear error instead of "out of memory".
- **`.sbz` without an unpack limit** — a "compression bomb" could exhaust
  memory. `sbz::unpack` is limited by `MAX_UNPACKED` = 1 GiB
  (`SbzError::TooLarge`).
- **Broken span slices and out-of-range numbers were read silently** —
  `start`/`len` outside the verse text produced empty text,
  `i64 as u16` truncated values. Now the slice is validated
  (`BadFormat`), numbers are read as `u16`/`u32` with a check.
- **Dictionary prefix: `%` and `_` acted as a LIKE pattern** — escaped.
- **Missing `book_headers` table** — the error named an SQL query; the
  table was added to the required list.

## 2026-10-06

- **Verse action menu at the bottom of the screen** — tapping a verse
  opened a panel at the bottom, far from the tap point; reading and
  paging was inconvenient. Replaced with a popup menu at the tap point
  (`_lastTapPos`, showMenu). `0704fcc`
- **The "°"/footnote-letter markers were nearly untappable on a phone** —
  the glyph was ~11 sp without a hit area. Added invisible ~28×28 dp
  padding (WidgetSpan + GestureDetector), glyph at 13 sp. `225343e`
- **Settings on desktop: black background, no "back", ESC dead** — the
  screen returned a bare ListView without a Scaffold. Wrapped in
  Scaffold + AppBar, ESC/back close the route. `f3ee75b`
- **Settings: controls overflowed the edge on narrow screens** — the
  language/font/layout segments overflowed a Row. The control became
  shrinkable with horizontal scroll, "narrow" threshold 480 dp.
  `82ecb75`
- **"Book · Chapter N" heading disappeared after a swipe** — it was drawn
  only on the temporary peek page. Now it stands at the start of every
  chapter in all layouts. `31f8bb0`
- **Top bar on mobile: the title was squeezed to "Genesi…"** — the search
  pill pushed it out. Search moved to a button in the bottom bar; the
  field floats above the panel. `b7e84f4`
- **planTodayIndex accepted broken dates** — `DateTime.tryParse`
  normalizes overflow ('2026-13-45' → January 2027). Strict `yyyy-mm-dd`
  check + roundtrip. `943c6d8`
- **Free notes did not survive a restart** — stored in memory only.
  Persisted as kind='note' records (userdata.db / localStorage).
  `08b486a`
- **Web: rough scrolling** — CanvasKit raster. Switched to
  `--wasm`/skwasm + COOP/COEP (multithreaded raster), JS fallback for old
  browsers, gzip in serve_web.py. `c470a49`, `ec122fe`
- **Quick navigation: long book list** — replaced by a colored grid
  (OT/NT/other), chapter cells compressed ~2×. `60a8bd1`, `3fb9c7e`,
  `f9b5bf4`
- **Search: redundant translation selection and book search in the Bible
  grid** — removed; search runs in the translation it was opened from.
  `65ad210`, `727f30a`

## Earlier (from ROADMAP)

- Note dialog crash on Android (`_dependents.isEmpty`) — own
  ScrollController and unfocus before closing.
- Web: sqlite3.wasm init race (`no such vfs`) — await init before the
  first read.
- Module map key race on catalog overflow.
