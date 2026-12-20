# Stage 2 (.NET NativeAOT) — consolidated deviation log

> **Date:** 2026-12-20
> **Status:** closed log for Stage 2 (data layer); collected from the Stage 2 milestone
> documents and the verification journals in `docs/plans/`.
> **Scope:** every deviation of the Stage 2 implementation from the Rust/Dart originals
> and from `DOTNET-STAGE2-PLAN-2026-12-19.md`, with where it is recorded and whether it
> is open or closed. Stage 1 deviations are in `DOTNET-STAGE1-DEVIATIONS-2026-12-20.md`.

## Format

Each entry: **what** — **why** — **where recorded** — **status**.

## A. Owner-approved deviation

1. **Scan-search speed without an embedded FTS index on PKJ110** — full-text scan search
   over modules without an embedded `fts` table takes 208–210 ms under thermal control
   (budget 200 ms, overshoot 4–5%) on rare or absent words; the final device run after
   25 s idle measured 183.7 ms (cold 205.3). The scan path is ported 1:1 from the Rust
   oracle (`crates/studybible-store/src/search.rs`; `FtsSearch.cs:75-101`), so this is an
   inherited deviation, not a migration regression. Modules with embedded FTS (int_en)
   stay at 4.6–53.8 ms. Owner decision (2026-12-20): do not fix in Stage 2; embedding FTS
   into modules is never the answer — an index can only be built in the background in the
   app, and the index-free scan speed must become high on its own (future work outside
   Stage 2). The empty branch `mito/stage2-scan-optimization` was never touched; no product
   code changed. Recorded: `DOTNET-STAGE2-M8-DEVICE-VALIDATION-2026-12-20.md` §7.2/§7.3/§8;
   full original brief (Russian, verbatim):

   > Полнотекстовый scan-поиск по модулям без встроенного FTS-индекса на PKJ110 занимает
   > 208–210 ms (бюджет 200 ms, промах 4–5%) на редких/отсутствующих словах —
   > унаследованная девиация: scan-путь 1:1 из Rust oracle, не регрессия миграции.
   > Решение владельца (2026-12-20): не чинить в Этапе 2; встроенный FTS в модули никогда
   > не является решением — индекс может строиться только в фоне в приложении; скорость
   > scan без индекса должна быть высокой сама по себе (будущая работа вне Этапа 2).

   Status: **approved deviation**; the optimization itself stays **open** for Stage 3+.

## B. Deliberate .NET semantics differing from the Rust/Dart originals

2. **NFC normalization at the Data boundary, quantified on `int_en`** — `int_en.sb` stores
   U+0387 GREEK ANO TELEIA in token surfaces; Rust reads them raw, the .NET Data boundary
   normalizes the decoded string to NFC (U+00B7 MIDDLE DOT). 372 of 36,618 Matthew lines
   differ: 371 lines differ by exactly U+0387 → U+00B7, one line by U+1FE3 → U+03B0
   (`πραΰς` → `πραΰς`). After NFC-normalizing the Rust oracle output the streams are
   byte-identical. Standing Stage 1 decision (Stage 1 log item 3), quantified on real data
   in Stage 2. Recorded: `DOTNET-STAGE2-MODULE-STORE-2026-12-20.md` (deviations §1);
   `DOTNET-STAGE2-M7-VERIFICATION-2026-12-20.md` §4; artifacts
   `.empryo/tmp/stage2-device/{oracle,dotnet}-int_en-MAT.txt`. Status: **closed**
   (permanent, per Stage 1 item 3).

3. **`limit <= 0` in search returns an empty result** — `FtsSearch.Search` and
   `FtsSearch.ScanOracle` return no hits for a non-positive limit (`FtsSearch.cs:25`,
   `FtsSearch.cs:56`); the Rust scan would have returned one hit. Deliberate .NET
   semantics — a request for zero results asks for zero results. Recorded: M6
   oracle-contract lane (absent-vs-corrupt and search contracts, commit ff6d1d1);
   `FtsSearch.cs:25-28, 56-59`. Status: **closed**.

4. **Astral letters are not lowercased in `Normalize.ForSearch`** — the loop iterates
   UTF-16 `char` units (`Normalize.cs:84`) and calls `ToLowerInvariant()` per unit;
   surrogate pairs pass through unchanged. No module text in the current corpus uses
   astral-script letters. Recorded: `dotnet/src/StudyBible.Core/Normalize.cs`; M1/M2
   Core review note. Status: **closed for current modules** (revisit when a module in an
   astral script is added).

5. **`ParseVocab` is first-wins on duplicate tokens** — `OnnxAccentor.ParseVocab`
   (`OnnxAccentor.cs:59-71`) keeps the first occurrence of a token, while the Rust loader
   keeps the last. `vocab.txt` contains no duplicates, so both agree on real assets.
   Recorded: `DOTNET-STAGE2-SEARCH-ONNX-ICU-2026-12-20.md` §2; `OnnxAccentor.cs:66-69`.
   Status: **closed** (agreement pinned by the deterministic ONNX tests).

6. **Varint narrowing in the pack decoders** — numeric fields are cast down after a
   64-bit LEB128 read (`(ushort)r.Varint()`, `(uint)r.Varint()`, `(byte)r.Varint()`:
   `PackReader.cs:169-183, 207-212, 231-233, 251-254, 261-263`; `XrefReader.cs:262-264,
   271-274`; `OriginalIndexReader.cs:106`), which mirrors the Rust oracle's `as u16` /
   `as u32` truncation 1:1 rather than rejecting out-of-range values. This only affects
   malformed modules (a well-formed encoder never emits an out-of-range value), and the
   malformed-input tests pin the shared outcome. If it is ever changed, it must be changed
   in both implementations so the oracle stays valid. Recorded: `PackReader.cs:89` (the
   over-64-bit guard only), M1 lane review notes. Status: **open** (owner decision
   deferred, no action in Stage 2).

## C. Other Stage 2 decisions recorded in the milestone documents

- **Managed SHA-256 for cache keys** (`Sha256Managed.cs`, `.sbcache` key derivation) —
  closes Stage 1 item 11; NDK libssl rejected. `DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md` §2.
  Status: **closed**.
- **`ISearchEngine` is a narrow Core port with a Data adapter** (`ISearchEngine.cs`,
  `FtsSearchEngine.cs`, ADR 0046) — closes Stage 1 item 5; the scan oracle stays outside
  the port as `FtsSearch.ScanOracle`. Status: **closed** (ADR 0046).
- **ONNX accentuation adapter behind `IAccentor`** (`OnnxAccentor.cs`, ADR 0046 lane) —
  closes the implementation part of Stage 1 item 7; Linux NativeAOT inference proven,
  Android device inference not executed. Status: **partially closed** (device proof open).
- **ICU normalization required, linguistic collation not required**
  (`SearchNormalizationRuntime.cs`) — closes Stage 1 item 12 for the search contract;
  fail-fast when invariant globalization disables normalization. A future culture-aware
  UI sorting feature needs its own boundary. Recorded:
  `DOTNET-STAGE2-SEARCH-ONNX-ICU-2026-12-20.md` §3. Status: **closed for search**;
  culture-aware collation **open** for UI work.
- **Managed BLAKE3 + SBZ2 container and repack** (ADR 0047, ADR 0048) — hash decision
  final; `ModuleCache.CachedPath` still derives cache names with SHA-256 (the one-line
  switch is deferred, cache names are regenerable); the SBZ2 keyed-MAC flag is rejected in
  this build (key distribution out of scope); the repack tool is disk-two-pass by design.
  Recorded: `DOTNET-STAGE2-MANAGED-BLAKE3-2026-12-20.md`. Status: **closed** with the
  listed deferred items **open**.
- **`XrefReader.DecodeXrefs` remains a temporary duplicate** of `PackReader.DecodeXrefs`
  (`XrefReader.cs:242`, marked `TEMPORARY INTEGRATION DUPLICATE` in the M2 document) even
  after the merge; both decoders are present in `dev`. Recorded:
  `DOTNET-STAGE2-LAYERS-INDEX-XREF-2026-12-20.md` (deviations); `XrefReader.cs:237-291`,
  `PackReader.cs:240-281`. Status: **open** (dedup is a small follow-up).
- **userdata narrow interfaces** — `relink` resolves modules through `IRelinkModule` instead
  of `studybible_store::Module`; JSON is hand-written (`Utf8JsonWriter`/`JsonDocument`,
  AOT-safe); markdown export is export-only and compile-verified. Recorded:
  `DOTNET-STAGE2-USERDATA-2026-12-20.md` (deviations §1-§4). Status: **closed**.

## Open items carried to Stage 3+

- Scan-search speed without embedded FTS (item 1, owner-approved deferral).
- ONNX neural inference executed on an Android device (adapter and bionic `libonnxruntime.so`
  packaged; Linux NativeAOT inference proven).
- ONNX Runtime packaging weight (~34.8 MB linux-x64 / ~36.3 MB android-arm64) — feature-level
  packaging later.
- `Normalize.ForSearch` astral-script lowercasing (item 4) and the varint narrowing decision
  (item 6, must change in both implementations together).
- Cache-key hash switch `.sbcache` SHA-256 → BLAKE3; `XrefReader` decoder duplicate; SBZ2
  keyed-MAC key distribution; BLAKE3 SIMD.
- Non-blocking M1 test gaps (varint > 64 bit, pool > 1M strings, NFC pool, span_pack
  taxonomy) and `ReadTokens`/`ReadAlignment` living on the concrete `ModuleReader`, not
  `IModuleReader`.
- Carried from Stage 1 and still outside Stage 2: AwAUI 0.2.27+ restorable package
  (Stage 1 item 8), corrupt PTSerif faces in the Flutter app (item 9), culture-aware
  collation beyond the search contract (item 12).
