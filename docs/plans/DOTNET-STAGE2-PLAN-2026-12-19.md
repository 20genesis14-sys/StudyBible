# Stage 2 and beyond — what follows the Stage 1 pilot

Date: 2026-12-19. Status: **proposal for owner prioritisation** (each stage
still gets owner approval before work starts).

Basis: `DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md` (variant B, stages 0–5
with effort estimates), `DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md`
(variant 1 — the 4-assembly modular monolith), the Stage 1 final report and
deviation log, `docs/migration/RUST-INVENTORY-2026-12-18.md`,
`AWAUI-SCREENS-AUDIT-2026-12-18.md`, `TEST-CATALOG-2026-12-18.md`.

## Where we are after Stage 1 (merged to dev, 2026-12-19)

Working and proven:

- the .NET 11 solution `dotnet/`: `PublishAot`, architecture tests,
  `StudyBible.Core`, `StudyBible.Data`, `StudyBible.App`,
  `StudyBible.UI.AwAUI` + thin hosts (`StudyBible.Headless`,
  `StudyBible.Smoke`), 63/63 tests, 0 IL warnings on publish;
- `Core` ported (books, versifications, references, normalize, chapter,
  spans/words, frag, dictionary accentor) with green oracles;
- `TierComposer` over `ITextShaper` + `AwAuiTextShaper` (NFC) with the
  Ruth/golden fixtures exact;
- `Data`: opening `.sbz` (`ZstdSharp.Port`, `PRAGMA mmap_size=0`), chapter
  + `span_pack` read, FTS5 query, xref/compare layers with batching and
  stale-request cancellation;
- published NativeAOT renders a real chapter to PNG on linux-x64 and on
  android-arm64 (PKJ110); layout and rasters match;
- Smoke CLI subcommands (render, layers, layernav, fts/mkfts/ftsverify/
  ftsbench) and the reproduction recipe in the final report §9.

Not yet (the honest gap):

- ~~Android `.sbz` **crypto path**~~ — closed 2026-12-20 (Stage 2 step 1, see
  the milestone note below);
- the rest of the data/store surface: `userdata.db` (notes, highlights,
  bookmarks, history), imports/conversion, `*-strongs` layers,
  original-language index, semantic search, disk `.sbcache` LRU eviction,
  `ISearchEngine` port decision, ONNX accentuation adapter, ICU
  culture/collation beyond invariant;
- the AwAUI **app UI**: there are no application screens yet — only
  headless chapter renders;
- TTS, reading plans, sync, converter CLI, web; iOS device validation;
  the .NET F-Droid recipe;
- возможный дополнительный таргет-кандидат, открытый AwAUI (2026-12-19):
  HarmonyOS NEXT — upstream-бэкенд `src/Mobile/AwAUI.HarmonyOS` (OHOS NDK,
  P/Invoke, без JNI). Кандидат, не поддерживаемая платформа; мы ничего не
  собирали и не запускали, в объём этапа не входит.

## Proposed stage order

### Stage 2 — Data layer to production breadth

The first milestone: **Android `.sbz` crypto path** — **done 2026-12-20**
(branch `mito/stage2-sbz-cache`): managed SHA-256 adopted (the NDK-libssl
alternative rejected, rationale in the step doc), bounded .sbcache with LRU
eviction ported, real `russyn.sbz`/`eng-kjv2006.sbz` opened on PKJ110
through the production cache path — render ALL-PASS, layout TSV byte-identical,
raster pixel-identical, warm-cache reuse confirmed. Evidence:
[DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md](DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md);
commits 381629f, e959032 (+ tests 1dfbe74, a1a17ab, 0cfa188; dotnet test 85/85).
Everything else needs real data everywhere, so this came before any screen work.

Scope:

1. Android `.sbz` crypto; prove opening production modules on PKJ110.
2. Finish the Data/Store port per `RUST-INVENTORY-2026-12-18.md`:
   defensive SQLite mode/`trusted_schema`, span/token/align packs,
   `*-strongs` layers, original index, xrefs (shared rows are done),
   `.sbcache` LRU eviction.
3. `userdata.db` v4 read/write plus backup/transfer; reading existing
   Flutter data (user-data migration).
4. Decide `ISearchEngine` port; ONNX accentuation adapter; ICU
   culture/collation beyond invariant.
5. Port the remaining critical contracts from `TEST-CATALOG-2026-12-18.md`
   as oracle tests.

Exit criteria (what "done" means):

- every bundled real module opens and reads on linux-x64 and on PKJ110;
  chapter texts byte-identical to the Rust oracle;
- layers, xrefs and search hits match the documented matrices (FTS check
  on the prepared test index, as in M5 — never on production files);
- `userdata` round trip test; full `dotnet test` green, 0 IL warnings on
  publish for both RIDs;
- measured budgets on device: chapter open ≤ 50 ms, search ≤ 200 ms,
  cold start ≤ 1 s, memory ≤ 150 MB with one translation open (the four
  principles).

### Stage 3 — Reader MVP (first usable version; Desktop + Android)

Scope, per `AWAUI-SCREENS-AUDIT-2026-12-18.md`: Home, Books/Chapters,
ReadingScreen (virtualized chapter — `ItemsRepeater`/`Virtualizer` for long
chapters), Reading/Study modes, themes/fonts, chapter swipe; tap/drag
selection; footnotes and parallels (`xrefs-consensus`); module import;
minimal Settings. Virtualized interlinear per verse from day one, if it is
in the first slice (the probe flagged > 50 ms on a long chapter without
virtualization).

Exit criteria: the .NET app itself opens, renders and navigates a real
chapter on Linux desktop and PKJ110 (screenshots as evidence); the speed
budgets above hold; this is the "first usable version for reading" gate.

### Stage 4 — Study, search, notes, TTS (parity with Flutter v1.1.2)

Per the old plan's stage 3: two synchronized panes (ADR 0034/0037),
`ReaderWorkspace` (250-position stack); Search (FTS5 operators, omnibox,
scopes, footnotes, thematic search); Strong's dictionary (EN/RU/LXX) and
all occurrences; notes/highlights/bookmarks/history (`frag`); reading plans
and map; system TTS + dictionary accents/yo dictionary + Android
`MediaSession`/foreground service and iOS `AVSpeechSynthesizer`; no
built-in converter (it stays a desktop tool).

Exit criteria: feature parity checklist against v1.1.2, oracle/golden
parity for each feature, device pass, no perf regressions.

### Stage 5 — Stabilization, iOS/Desktop releases, F-Droid

Full a11y pass (TalkBack, NVDA/UIA, VoiceOver, AT-SPI), memory/battery
stress, lifecycle; Windows/Linux/Android/iOS builds and signing (iOS on
the Devin macOS machine); **F-Droid reproducible build recipe and
verification** (including the "update the old package or new id" question
from the migration assessment); the .NET F-Droid research result is a
gate here.

Exit criteria: release artifacts with reproducible-build proof; iOS on a
real device; F-Droid accepted.

### Stage 6 — Web parity and late features (later order)

WebAssembly target (`AwAUI.Browser`), SQLite-in-WASM + zstd + cache,
flat rows; UI for F1 (explainable topical search) and F2 (knowledge
cards). Separate late step: neural accentuation model.

## On estimates

The migration assessment's calendar figures (13–19 working-weeks to the
first usable version, 23.5–35 to full v1.1.2 parity, 28.5–43 with web)
predate the factory-style multi-lane execution: Stage 1 took under 12 h
against a 1–1.5 week estimate (10–15× faster, see final report §4). Treat
the old numbers as rough scope indicators, not predictions; recalibrate
after Stage 2, when the store/UI breadth is measured.

## Decisions needed from the owner

1. Confirm the stage order and the Stage 2 starting milestone (Android
   `.sbz` crypto) — or reorder.
2. Whether Stage 2 includes `userdata.db` + Flutter-data migration right
   away or after the reader MVP.
3. Which UI slice is the first "usable version": reading only, or
   reading + search.
