# HISTORY.md — documentation inventory, archive map and passed stages

Written 2026-12-20 when documentation was consolidated: 209 files (~11 MB) under
`docs/` were reduced to 10 living documents. Everything else moved to an archive
**outside the repository**, nothing was deleted.

## Where the archive is

```
/home/ged300/StudyBible-archive/docs-2026-12-20/
  adr/          experiments/    migration/    perf/    plans/    spec/    strongs/    top/
```

Subfolders mirror the old `docs/` layout (same file names inside), so a path that
used to read `docs/<group>/<file>` now reads
`/home/ged300/StudyBible-archive/docs-2026-12-20/<group>/<file>`. In the core
documents such a source is written `архив: <group>/<file>`; old per-file ADR
links are replaced by [ADR.md](ADR.md#adr-00NN) anchors (the original texts are
in `adr/`).

## The living core (10 files in `docs/`)

| File | What it holds |
|---|---|
| [ROADMAP.md](ROADMAP.md) | live plan, work progress, the .NET stages 3–6 and Stage 2 debts (local only, not committed) |
| [DECISIONS.md](DECISIONS.md) | accepted decisions, the source of truth |
| [OPEN-QUESTIONS.md](OPEN-QUESTIONS.md) | open questions, their resolutions (OQ 1–81) |
| [SPEC.md](SPEC.md) | the specification: contents, section table, §05 module format v1 (Russian + English), §06 user data |
| [BUGS.md](BUGS.md) | log of fixed bugs and flaws |
| [MODULE-LICENSES.md](MODULE-LICENSES.md) | licences and bundling status of every module |
| [BUILD.md](BUILD.md) | environment and toolchains, Linux build recipe, branches and flags (merged BUILD-LINUX + ENVIRONMENT + BRANCHING) |
| [AGENT-HARNESS.md](AGENT-HARNESS.md) | agent-harness improvement loop and the eval suite |
| [ADR.md](ADR.md) | all 48 ADRs: number, date, title, 1–3 lines of essence, status |
| [HISTORY.md](HISTORY.md) | this file: inventory, archive map, passed stages |

## Inventory of `docs/` (209 files, decision per item)

### Top level — 20 `.md` files

| File | Decision |
|---|---|
| `AGENT-HARNESS.md`, `BUGS.md`, `DECISIONS.md`, `MODULE-LICENSES.md`, `OPEN-QUESTIONS.md`, `ROADMAP.md`, `SPEC.md` | kept in the core |
| `BUILD-LINUX.md`, `ENVIRONMENT.md`, `BRANCHING.md` | merged into `BUILD.md` as sections 2, 1, 3; sources into `top/` |
| `ADR.md`, `BUILD.md`, `HISTORY.md` | new files written 2026-12-20 |
| `POST-RELEASE-PLAN.md` | `top/` — post-release delivery proposal (ADR 0033), never implementation-authorized |
| `PLAN-COMPARISON-PANES.md` | `top/` — comparison-pane plan (ADR 0034), implemented and superseded by the terminal repo state |
| `PLAN-READER-AUDIT-REPAIRS.md` | `top/` — reader audit repair plan (ADR 0037) |
| `PLAN-NEXT-CYCLE.md` | `top/` — next-cycle execution playbook (ADR 0041) |
| `RESEARCH-UI-STACK-2026-12-14.md` | `top/` — UI-framework research that led to the .NET/AwAUI direction |
| `UI-AUDIT-2026-12-14.md`, `UI-BUGFIX-REPORT-2026-12-14.md` | `top/` — UI audit and its fix report |
| `HANDOFF-post-tags.md` | `top/` — handoff note of a finished task |
| `SEARCH-PILOT-QUERY-DRAFT.md` | `top/` — draft pilot query set (OQ 68) |
| `LOCAL-SCRATCH-INVENTORY.md` | `top/` — inventory of the then-untracked local scratch folders |

### Folders — 189 files

| Folder | Files | What it was | Decision |
|---|---|---|---|
| `adr/` | 48 | one file per ADR (0001–0048) | consolidated into `ADR.md`, originals to `adr/` |
| `experiments/` | 75 | 35 dated experiment reports with attached artifacts (TSV/JSON/PNG) | `experiments/` |
| `plans/` | 25 | .NET migration plans, milestone journals, Stage 1/2 reports and deviations, future-features inventory | `plans/` |
| `migration/` | 16 | flash audits for the .NET port: Rust inventory, AwAUI screens audit, test catalogue, structured JSON | `migration/` |
| `strongs/` | 16 | Strong's / alignment pipeline notes, gate B, harrier int8 artifacts | `strongs/` |
| `perf/` | 6 | frame-trace logs and the Linux performance report of 2026-10-08 | `perf/` |
| `spec/` | 3 | `05-module-format-v1.md`, `06-user-data.md`, `en/05-module-format-v1.md` | merged into `SPEC.md` §05/§06, originals to `spec/` |

## Where to look for what

| Topic | Archived location |
|---|---|
| .NET Stage 2 result, risks, Stage 3+ scope | `plans/DOTNET-STAGE2-HANDOFF-2026-12-20.md` |
| Stage 2 deviations (owner-approved scan-search, NFC quantification, …) | `plans/DOTNET-STAGE2-DEVIATIONS-2026-12-20.md` |
| Stage 2 plan and stage order/criteria | `plans/DOTNET-STAGE2-PLAN-2026-12-19.md` |
| Stage 2 milestone reports and device/verification journals | `plans/DOTNET-STAGE2-\*.md` |
| Stage 1 final report (EN/RU) and deviations | `plans/DOTNET-STAGE1-\*.md` |
| .NET migration assessment and Stage 1 proposal | `plans/DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md`, `plans/DOTNET-ARCHITECTURE-\*.md` |
| Future features inventory for the .NET era | `plans/FUTURE-FEATURES-DOTNET-ERA-2026-12-16.md` |
| Rust port inventory, AwAUI screen coverage, test catalogue | `migration/RUST-INVENTORY-2026-12-18.md`, `AWAUI-SCREENS-AUDIT-2026-12-18.md`, `TEST-CATALOG-2026-12-18.md` |
| AwAUI platform probes (AOT, wine, text gate, toolchain, codebase map) | `experiments/AWAUI-\*.md`, `experiments/golden-text-gate-2026-12-18/`, `experiments/wine-probe-2026-12-18/` |
| Runtime and platform probes (iOS NativeAOT, ARM32, F-Droid/.NET, HarmonyOS notes) | `experiments/IOS-NATIVEAOT-PROBE-2026-12-18.md`, `experiments/ARM32-RUNTIMES-2026-12-17.md`, `experiments/FDROID-DOTNET-\*.md`, `experiments/DOTNET-\*.md` |
| Text-layout and interlinear experiments | `experiments/TEXT-LAYOUT-\*.md`, `experiments/INTERLINEAR-STUDY-TEXT-2026-12-15.md`, `experiments/COSMIC-TEXT-WORLDWIDE-2026-12-16.md` |
| Thematic-search pilot report and screenshots | `experiments/topic-pilot-2026-12-11/` |
| Development Cargo fork experiment | `experiments/CARGO-FORK-APK-2026-11-10.md` |
| Strong's lexicon/alignment pipeline state | `strongs/PROGRESS.md`, `strongs/HANDOFF.md`, `strongs/GATE-B.md`, `strongs/ROUND2-\*.md` |
| Performance logs of the shipped app | `perf/interlinear/`, `perf/linux-2026-10-08/` |
| UI audit, UI bug-fix report, UI stack research | `top/UI-AUDIT-2026-12-14.md`, `top/UI-BUGFIX-REPORT-2026-12-14.md`, `top/RESEARCH-UI-STACK-2026-12-14.md` |
| Post-release and next-cycle proposals | `top/POST-RELEASE-PLAN.md`, `top/PLAN-NEXT-CYCLE.md`, `top/PLAN-COMPARISON-PANES.md`, `top/PLAN-READER-AUDIT-REPAIRS.md` |
| Original ADR texts | `adr/0001-…` … `adr/0048-…` |

## The stages that were passed

- **Этап 0 «Фундамент»** — repository, Cargo workspace (`studybible-core`, `studybible-convert`, `studybible-cli`), local CI, ADR/SPEC/DECISIONS/ROADMAP/OPEN-QUESTIONS files, data selection and fetch/check scripts, canon and versification fixtures, the first ADRs 0001–0011 fixing the architecture (Rust core with ports, untrusted SQLite modules with FTS in cache, coordinates, normalization, reading stream, local user data).
- **MVP (core + console)** — module format v1 and the converter, the console test bed, voicing of prepared text; the module format, coordinates and user-data rules were proven without a UI.
- **Пробный экран (pilot screen)** — the UI chosen by a pilot screen: Flutter with `flutter_rust_bridge`, the canon/chapter navigation grid, the "book and vermilion" visual language and the Workspace → Pane → Layer model (ADR 0012–0015), the first Flutter build on desktop and Android.
- **Alpha 1 — цель «чтение»** — a usable reader on desktop and Android: lazy chapter reading, book/chapter navigation, settings, fonts, themes, the first accessibility work, the release pipeline and APK signing.
- **Alpha 2 — цель «изучение»** — the study layers: Strong's numbers and dictionaries, interlinear, extended Strong's and tagging layers, Tree of Knowledge module, modules as layers (xrefs, notes), original-language index, the alignment quality pipeline (reseat, consensus arbitration, ADR 0027–0029), packed span storage and the reading search (ADR 0022, 0023).
- **Beta** — Android stabilization: background read-aloud with a foreground service, module import, MyBible/BibleQuote converters, full RU/EN localization, tags and bookmarks, comparison panes, TTS engine backends, extension-point registry (ADR 0017, 0019, 0020), semantic-vec and step-orig-idx modules (ADR 0032).
- **1.0 / 1.1.x (released line)** — the published Flutter app: reading and study modes, comparison panes, search with operators and "By books" results, interlinear on the colliding text stack, voice backends and packages, the chapter render cache, memory bounds on the phone, and the small critical test suite with the harness improvement loop (ADR 0030, 0031, 0039, 0042, 0043).
- **Post-release work (2026-11 … 2026-12-13)** — evidence-gated post-release queue (ADR 0033), comparison-pane completion (ADR 0034), web original-index occurrences (ADR 0035), Web moved to the backlog (ADR 0038), disk LRU mmap cache for `.sbz` (ADR 0039), folder-sync direction accepted (ADR 0040), next-cycle execution and topical-search pilot F1 (ADR 0041, 0044), UI audit and bug-fix passes of 2026-12-14..16, interlinear FFI/text experiments.
- **.NET 11 + NativeAOT + AwAUI migration — Stage 0 and direction (2026-12-17..18)** — migration assessment, variant E decision (.NET 11 + NativeAOT on all platforms including iOS), architecture proposal (four-assembly modular monolith), fan-out flash audits of the Rust and Dart code, AwAUI probes (AOT, wine, golden text gate, toolchain, codebase map), iOS NativeAOT probe.
- **Migration Stage 1 — pilot (2026-12-19, accepted ADR 0045)** — published NativeAOT apps on linux-x64 and android-arm64 render a chapter from a real `.sbz` to PNG (layout byte-identical, rasters pixel-identical), Core ported with green oracles, FTS5 on a prepared test index, two data layers with stale-request cancellation, 63/63 tests, 0 IL warnings; branch `mito/net-core` merged locally into `dev` (`c460dba`).
- **Migration Stage 2 — data layer (2026-12-20, done)** — step 1 (Android `.sbz` crypto, managed SHA-256, bounded `.sbcache` LRU 400 MiB) and M1–M11: module store pack decoding with defensive open, Strong's layers/original index/xref readers, `userdata.db` v4 with backup/transfer and Flutter-data migration, `ISearchEngine` port (ADR 0046) with ONNX accentuation and ICU gate, 16 oracle-contract tests, linux-x64 verification 6/6 PASS, PKJ110 9/9 byte-identical and 4/4 budgets PASS, managed BLAKE3 (ADR 0047) and SBZ2 container with repack tool (ADR 0048). Merged into `dev` at `d932af6`, nothing pushed. Next: Stage 3 reader MVP (ROADMAP).
- **Migration Stage 3 — M2 UI data layer (2026-12-20, branch `mito/ui-appservices`, merged into `dev` at `4123457`)** — typed reader settings over `UserData.Meta*` (`ui_settings` JSON, lenient parse, `moduleCacheMb` 100–2000), module catalog scan with `AppPaths`, `ChapterLayer` + `ModuleChapterDataSource` for the `chapter` need over `ModuleReader.ReadChapter`, and the `AppServices.Create` composition root; 48 new tests green, chapter load median 0.309 ms on `russyn.sb` GEN 1, full suite 230/231 (the one failure is the known env test `UserDataFlutterOracleTests`). Merged into `dev` at `4123457`, nothing pushed.
- **Migration Stage 3, milestone M1 — app host and reader shell (2026-12-20, in progress)** — new `StudyBible.AppHost` project: windowed AwAUI 0.2.26 host (linux-x64 desktop backend), config-mode `AwAUI.Router` shell with Home/Books/Chapters/Reading/Settings/Modules routes and reader parameters (`translation`, `book`, `chapter`), light/dark Fluent theme, ru/en interface strings and embedded Literata / Gentium Book Plus / Noto Serif Hebrew faces; screens are stubs. Build 0 warnings, 0 IL warnings on linux-x64 and android-arm64 (the latter needs the SDK bionic workaround, open question 87), published linux-x64 binary verified under Xvfb with synthetic clicks and screenshots, PKJ110 loads the bionic binary and stops at platform detection (no Android host yet).
- **Migration Stage 3, milestone M1b — Android host (2026-12-20, in progress)** — new `dotnet/src/StudyBible.AppHost.Android` (`net11.0-android`, NativeAOT, `dev.studybible.reader`, out of `StudyBible.slnx`) compiles the same shell sources and mounts them through `MainActivity : AwAUIAndroidActivity` with `GlesRenderer`, the embedded Literata/Gentium/Noto Serif Hebrew faces and one `SingleViewApplicationLifetime`; a host-owned stylesheet pads the shell by `env(safe-area-inset-*)`, and `STUDYBIBLE_DATA` points at the app's external files directory. 0 warnings, 0 IL warnings, 21.6 MB signed APK, cold start and touch navigation on PKJ110, PSS 117 MiB.
- **Migration Stage 3, milestone M3 — Home, Books and Chapters on real data (2026-12-20, branch `mito/home`)** — `StudyBible.AppHost` now references `StudyBible.UI.AwAUI` and builds one `AppServices` in the bootstrap (`ReaderSession`); Home shows the stored reading position (Continue card) and the installed translations (16 `bible` modules of 46, switchable and persisted), Books lists the books of the active translation in Old/New Testament `ItemsRepeater` grids (6/3 lanes) and Chapters the chapter grid (10/6 lanes, fixed 44 px) with counts from the module versification; opening a chapter writes module/book/chapter/verse to `ui_settings`, and the position survives a restart. The M1 `UpLocation` table got its header arrow; the bionic publish copies the Headless SQLite/ONNX native swaps. Two additive M2 changes (`CatalogModule.Kind` from meta `kind`, new `ReaderShell.cs`) and no edits to Core, Data, App or Headless. Build 0 warnings, 0 IL warnings on linux-x64 and linux-bionic-arm64 (six SDK-gap properties), `dotnet test` 265 passed + 1 known env failure (`UserDataFlutterOracle`), published linux-x64 binary walked and screenshotted under Xvfb (`.empryo/tmp/m3/`, including narrow 360×792 frames), Chapters → Reading stub 20.3 ms median over seven clicks, `Alt+Left` back pixel-identical. The four shell defects handed over from the M1b Android host are fixed here: a bottom navigation bar under 600 px, a full-height rail with the chips pinned to the bottom, exact active-item matching (no more `Books` lit on `/books/{book}`) and `env(safe-area-inset-*)` padding in the shell (the M1b Android style can be dropped), plus `Window.MinWidth` 320 for the phone-width check. Nothing pushed; open questions 92–94 record the AwAUI repeater chrome, `CatalogModule.Kind` and the missing Home plan/daily/history data.
- **Migration Stage 3, milestone M4 — Reading screen on AwAUI (2026-12-20, branch `mito/readingscreen`)** — `ReadingScreen` loads the chapter through `ReaderSession`/`ReaderShellState.NavigateToAsync` (the single `AppServices`, `layer.chapter` need, one `ChapterNavigationLoader` per data source) and paints a virtualized verse feed: an `ItemsRepeater` with `ItemHeight = null`, `EstimatedItemHeight` 140, `Overscan` 2 and a `ScrollController`, one row per verse from `Chapter.VerseTexts` (heading row, verse numbers left of the 19×fontScale text, 56 px header with `ScreenChrome.UpButton`, max-width 720, 48 px horizontal padding wide / 16 px narrow and a heading top of 20 px wide / 12 px narrow (verse rows keep 6 px vertical padding), `--sb-*` light/dark, ru/en). A horizontal pan on the panel (`PanGestureRecognizer` X, `MaxDistance` 26, `AxisLockRatio` 1.5 plus the raw vertical check in `ChapterSwipe.CanStart` for the `|dx| > 26 && |dx| > 1.5·|dy|` start zone; commit above 25% of the panel width or a > 400 px/s flick in the drag direction; CSS `translateX` with a 220 ms cubic-bezier(0.33,1,0.68,1) transition; navigation on `transitionend`; release/cancel under 1 px resets `ChapterSwipeSession` without arming a transition) switches to the neighbouring chapter of the book and snaps back at the book edges; vertical drags stay with the scroll. The position is persisted on chapter open, verse tap and scroll end (top visible verse); the Continue card keeps working. New `ChapterFeed.cs`/`ChapterSwipe.cs` in `StudyBible.UI.AwAUI`, additive `ReaderShellState` navigation/verse methods, a `PreloadChapter` call from the chapter grid and swipe, reading styles in `ShellStyles`, and 44 new `ReadingFeedTests`; nothing in Core, Data, App or Headless touched. Build 0 warnings, 0 IL warnings on both publishes, `dotnet test` 309 passed + 1 known env failure (`UserDataFlutterOracleTests` oracle zip), published linux-x64 binary verified under Xvfb (long Ps 118 feed, virtualization 20 realized rows at offset 2500, swipe 118↔119 proven by stored position, `Up`/`Alt+Left`, engbsb switch, dark, narrow 360×792; shots in `.empryo/tmp/m4/shots/`), **Chapters → Reading chapter open on Ps 118: 40 clicks over 4 fresh sessions, per-session medians 16.33 / 14.13 / 10.47 / 10.62 ms, overall median 12.61 ms, min 7.43, p95 24.42, 39/40 within 50 ms (one 211.09 ms outlier in a session with external loadavg 6.15)**; an earlier single-session batch before the preload/cache work gave median 27.72 ms, max 57.29. Open questions 95 (resume at stored verse inside a chapter) and 96 (font family has no settings field).
- **Migration Stage 3, milestone M5 — Study mode on the reading screen (2026-12-20, branch mito/study-mode)** — the reading screen now switches between Reading and Study (`ReaderSettings.ReaderMode` persisted through `ReaderSession.SetReaderMode`), Study adds the footnote markers of the chapter model (`StudyChapterNotes` over `Span.Note`), opens a verse panel on a tap (bottom sheet 62 % under 600 CSS px, right pane 50 % above it) with the Verse / Footnotes / Parallels / Commentary tabs over one batched pipeline pass of the `xrefs` and `compare-verses` layers (`StudyChapterDataSource`: `XrefReader.MergeLayerXrefs` consensus merge in the reading versification + `ModuleReader.ReadRawVerseTexts` of the picked translation), and on desktop selects verse text with the stock `TextSelection` plus its own 276×80 bubble (4 colours, Заметка, Копировать, Удалить; copy verified through the X clipboard). The pan↔selection conflict (OQ 89 / D-1) is closed by `SelectionPanGate`: a mouse or pen drag that starts on verse text selects and no longer swipes, while touch, Reading mode and everything outside the verse text keeps the M4 swipe — proven live under Xvfb (text drag left the position at GEN 2:1 and copied `ыло завершено создание неба, з`, a margin drag paged to GEN 3). 327 tests pass (1 known env failure, `UserDataFlutterOracle`), build 0/0, both publishes 0 IL; see [DECISIONS.md](DECISIONS.md) Stage 3 M5 and OQ 97–100.
