# Stage 2 (.NET NativeAOT, data layer) — owner handoff

> **Date:** 2026-12-20
> **Status:** Stage 2 complete and merged into `dev` (d932af6); nothing pushed.
> **Scope:** the whole data/store layer per `DOTNET-STAGE2-PLAN-2026-12-19.md` §"Stage 2 —
> Data layer to production breadth". No app UI: Stage 3 (reader MVP) starts from here.
> **Deviation log:** `DOTNET-STAGE2-DEVIATIONS-2026-12-20.md`.

## 1. What shipped (milestones)

- **Stage 2 step 1 (before M1)** — Android `.sbz` crypto path and production `.sbcache`:
  managed SHA-256 (NDK libssl rejected), bounded cache with LRU 400 MiB eviction, real
  `.sbz` modules opened on PKJ110 through the production cache path. Branch
  `mito/stage2-sbz-cache`, merge `9db0b8a`.
- **M1 — module store read surface**: defensive SQLite (`query_only`, `trusted_schema=0`),
  token/alignment/xref pack decoding, pack-vs-row fallback, `ModuleException(BadFormat)`
  taxonomy for corrupt blobs. Merge `a830a6a`.
- **M2 — layers, indexes, xrefs**: `StrongLayerReader` (`*-strongs`), `OriginalIndexReader`
  (`orig_idx` postings, `ParseWid`, occurrences), `XrefReader` (structural + consensus
  targets, eng→verse merge). Merge `19a7818`.
- **M3/M4 — `userdata.db` v4**: read/write notes, bookmarks, highlights, tags, history;
  schema migrations 1→4 with canon backfill; tombstones, merge, backup/transfer zip+JSON,
  relink; proof against a real Flutter `userdata.db` copy. Merge `c705893`.
- **M5 — search boundary, ONNX accentuation, ICU**: `ISearchEngine` narrow Core port with
  a Data adapter (ADR 0046), `OnnxAccentor` behind `IAccentor`, `SearchNormalizationRuntime`
  fail-fast gate. Merge `d932af6`.
- **M6 — oracle contracts breadth**: 16 oracle-contract tests (`StrictOpenTests`,
  `SearchContractTests`, `OracleModules`). Merge `a0117ee`.
- **M7 — linux-x64 integrated verification**: baseline, publish hygiene, host proof over
  real modules, chapter bytes vs Rust oracle, layers/xref/search smoke. No code change.
  Journal: `DOTNET-STAGE2-M7-VERIFICATION-2026-12-20.md`.
- **M8 — PKJ110 device validation and budgets**: deploy, byte-identical device-vs-oracle
  comparison, four budgets measured, thermal-controlled reruns, scan root cause. Journal:
  `DOTNET-STAGE2-M8-DEVICE-VALIDATION-2026-12-20.md`.
- **M9 — final documentation**: this handoff, the Stage 2 deviation log, the M7/M8 journals
  copied into `docs/plans/`, `docs/ROADMAP.md` updated locally (ROADMAP stays local-only).
- **M10 — managed BLAKE3**: pure managed `Blake3Hasher` (hash/keyed/derive_key, streaming,
  XOF), all 26 official vector cases, benchmark vs `Sha256Managed`. Merge `0156d7d`.
- **M11 — SBZ2 container and repack**: dual-read SBZ1/SBZ2, BLAKE3-verified unpack, repack
  tool + headless `repack` command (ADR 0048). Merge `0156d7d`.

## 2. Branches and merge commits (all in `dev` at `d932af6`)

| branch | milestone | merge commit |
|---|---|---|
| `mito/stage2-sbz-cache` | Stage 2 step 1 | `9db0b8a` |
| `mito/stage2-managed-blake3` | M10 / M11 | `0156d7d` |
| `mito/stage2-layers-index-xref` | M2 | `19a7818` |
| `mito/stage2-userdata` | M3 / M4 | `c705893` |
| `mito/oracle-contracts-breadth` | M6 | `a0117ee` |
| `mito/stage2-module-store` | M1 | `a830a6a` |
| `mito/stage2-search-onnx-icu` | M5 | `d932af6` |

## 3. Evidence

Counters on `dev` at `d932af6` (2026-12-20):

- `dotnet test dotnet/StudyBible.slnx -c Release` — **190 passed, 0 failed, 0 skipped**.
- `dotnet build` — **0 warnings, 0 errors**.
- `dotnet publish` (linux-x64 and linux-bionic-arm64, `PublishAot`) — **0 IL2xxx/IL3xxx
  warnings**.
- linux-x64 integrated verification — **6/6 PASS** (M7 journal: baseline 178/178,
  publish hygiene, host proof, oracle compare, layers/xref/search smoke 16/16, no defects).
- PKJ110 final device run — **9/9 byte-identical** to the host oracle; **4/4 budgets PASS**
  (search under the owner-approved scan deviation); cold start 88 ms; peak memory 28.1 MB.

Journals (now versioned in `docs/plans/`):

- `DOTNET-STAGE2-M7-VERIFICATION-2026-12-20.md` — linux-x64 verification and publish hygiene.
- `DOTNET-STAGE2-M8-DEVICE-VALIDATION-2026-12-20.md` — PKJ110 validation, budgets, thermal
  control, scan root cause, final run.
- Milestone documents: `DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md`,
  `DOTNET-STAGE2-MODULE-STORE-2026-12-20.md`, `DOTNET-STAGE2-LAYERS-INDEX-XREF-2026-12-20.md`,
  `DOTNET-STAGE2-USERDATA-2026-12-20.md`, `DOTNET-STAGE2-SEARCH-ONNX-ICU-2026-12-20.md`,
  `DOTNET-STAGE2-MANAGED-BLAKE3-2026-12-20.md`.
- ADRs: `docs/adr/0046-dotnet-search-engine-port.md`,
  `docs/adr/0047-managed-blake3-dotnet.md`, `docs/adr/0048-sbz2-container-and-repack.md`.

Oracle and device artifacts (untracked, `.empryo/tmp/`):

- `.empryo/tmp/stage2-device/` — M7 logs and chapter dumps (`m7-baseline-test.log`,
  `publish-linux-x64.log`, `host-proof.log`, `oracle-compare.log`,
  `{oracle,dotnet}-*.txt`, `layer-smoke.log`), plus the transferred M7/M8 journals and the
  scan deviation brief.
- `.empryo/tmp/stage2-device/m8/` — bionic publishes and logs, `host-oracle/`,
  `device-out/`, `final-out/`, `bench*.txt`, `chapterbench-results.txt`,
  `thermal-results.txt`, `oracle-compare.json`, harness sources.
- `.empryo/tmp/m1-oracle/` — M1 pack golden generator and real-module dumps.
- `.empryo/tmp/m5-oracle/russyn-fts.sb`, `.empryo/tmp/m5-logs/` — M5 FTS oracle module,
  native/JIT `ftsverify` logs, ONNX NativeAOT log, publish logs.
- `.empryo/tmp/rust-oracle/`, `.empryo/tmp/userdata-work/` — userdata Rust oracle project
  and its export of the real Flutter copy.
- `.empryo/tmp/blake3bench/bench-evidence.log`, `.empryo/tmp/repacksmoke/smoke-evidence.log`
  — M10/M11 evidence.

## 4. Deviations

All Stage 2 deviations (owner-approved scan-search deviation, the `int_en` NFC
quantification, `limit <= 0`, astral lowercasing, `ParseVocab` first-wins, varint
narrowing, and the other milestone-level decisions) are consolidated in
`DOTNET-STAGE2-DEVIATIONS-2026-12-20.md`. Stage 1 entries closed by Stage 2: items 4 and 11
(step 1), 5 (ADR 0046), 7 (ONNX adapter, device proof pending), 12 (search normalization).

## 5. Remaining risks

1. **userdata Rust-oracle fixture is untracked.** The test
   `UserDataFlutterOracleTests.Flutter_copy_export_matches_rust_oracle_row_for_row` copies the
   local Flutter `userdata.db` (`%STUDYBIBLE_FLUTTER_USERDATA%` or
   `/home/ged300/StudyBible-data/userdata.db`) and compares it against a Rust oracle export
   living at `.empryo/tmp/userdata-work/rust-export.zip` (or `%STUDYBIBLE_RUST_ORACLE_ZIP%`).
   Without the db the test no-ops (passes); with the db present but the oracle zip missing —
   a fresh clone on a machine that has `StudyBible-data` — the test **fails**. Step to fix
   the clone: copy the production db with its `-wal`/`-shm` companions into
   `.empryo/tmp/userdata-work/rust-run.db`, then either copy `rust-export.zip` from the
   reference checkout or regenerate it with the Rust oracle project described in
   `DOTNET-STAGE2-USERDATA-2026-12-20.md` (lines 124-127): `cargo run` in
   `.empryo/tmp/rust-oracle` with args `<copy.db> <rust-export.zip>`. Alternatively point
   `STUDYBIBLE_RUST_ORACLE_ZIP` at a preserved export.
2. **ONNX inference is not proven on Android.** Neural accentuation runs in real NativeAOT
   binaries on linux-x64 (`word1=сотвори́л`, `word2=не́бо`); the bionic publish packages the
   Android `libonnxruntime.so` from the AAR and its NEEDED list is bionic-clean, but no
   neural inference was executed on PKJ110.
3. **`libonnxruntime.so` is ~35 MB** (34,824,680 bytes linux-x64; 36,307,784 bytes
   android-arm64) and is part of the Data dependency surface — every publish including Data
   carries it. Feature-level packaging (e.g. a small-no-TTS variant) is a later decision;
   do not weaken the `IAccentor` boundary to get there.
4. **Non-blocking M1 test gaps**: no test covers a varint above 64 bits, a pool over
   1,000,000 strings, NFC normalization of pool strings, or the full `span_pack` error
   taxonomy. The decoders implement those guards; the tests do not exhaust them.
5. **Scan search without embedded FTS is 183.7–210 ms** on PKJ110 (budget 200 ms) —
   `engwebp`/`eng-kjv2006` have no embedded `fts` table and the scan path does not stop
   early on rare or absent words. Owner-approved deviation (2026-12-20); the speed work is
   future work outside Stage 2 and must not be solved by shipping FTS inside modules.
6. **Known small inconsistencies left in dev** (see the deviation log §C): `XrefReader`
   keeps a temporary duplicate xref decoder next to `PackReader.DecodeXrefs`;
   `ModuleCache.CachedPath` still hashes cache names with SHA-256 (one-line BLAKE3 switch
   deferred); `ReadTokens`/`ReadAlignment` sit on concrete `ModuleReader`, not
   `IModuleReader`; varint narrowing matches the Rust oracle and must be changed in both
   implementations together if ever.

## 6. Not in Stage 2 (carried to Stage 3+)

- **Stage 3 — reader MVP**: the AwAUI app UI (Home, Books/Chapters, ReadingScreen with a
  virtualized chapter, reading/study modes, themes/fonts, swipe, selection, footnotes and
  parallels, module import, minimal Settings) — there are still no application screens,
  only headless renders.
- **Stage 4 — study/search/notes/TTS parity** with Flutter v1.1.2: two synchronized panes,
  `ReaderWorkspace`, full search UI (omnibox, scopes, thematic search), Strong's dictionary
  UI and all occurrences, notes/highlights/bookmarks/history UI, reading plans, TTS with
  `MediaSession`, dictionary accents.
- **Stage 5 — stabilization and release**: a11y pass, memory/battery stress, iOS on a real
  device, Windows/Linux/Android/iOS signing, the .NET F-Droid recipe and verification.
- **Stage 6 — Web parity** (`AwAUI.Browser`, SQLite-in-WASM, zstd, flat rows), F1/F2 UI.
- **Separate/deferred**: scan-search optimization, ONNX device proof and packaging weight,
  BLAKE3 cache-key switch and SIMD, `INTERLINEAR`/UI polish, semantic/topical search pilot
  as governed by OQ 59/61, the HarmonyOS NEXT target candidate (AwAUI upstream only, not a
  supported platform, nothing built or run).
- **Carried from Stage 1**: AwAUI 0.2.27+ restorable package re-evaluation, corrupt
  PTSerif font assets in the Flutter app, culture-aware collation beyond the search
  contract.
