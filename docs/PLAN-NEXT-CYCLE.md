# Next-cycle execution plan (agent playbook)

> **Current status (2026-11-19, appended; text below is the dated plan).**
> M1 landed (`6e42699`: kind-based Comparison, legacy column removed,
> SB/SBZ fixtures). M2 landed (ADR 0039): cache at
> `<module dir>/.sbcache/<stem>-<key>.sb`, key = first 128 bits of whole-file
> SHA-256, default 400 MiB, native Settings 100–2000 MiB, pinned entries may
> overflow; session opens prefer the disk cache with memory fallback, scans
> stay in memory; v2/VFS decisions unchanged. M3: cache build installed on
> the phone; partial device evidence only (no same-device baseline, full
> matrix pending). P1: README refreshed, inventory local. P2: schema-3 and
> atomic record restore repaired (`98093be`); record ZIP excludes settings,
> last position and attachments; ADR 0040 sync is proposed only. P3: 40
> synthetic review queries + validator
> (`tools/strongs/semantic/validate_pilot_queries.py`); no approved freeze,
> held-out set, baseline or alias tuning; never alias clinical depression to
> sadness/grief. Tests: most cited cases were deleted (ADR 0042); reader
> scenarios live in `test/split_panes/` and `test/back_navigation/`, Rust
> integration tests in `<crate>/tests/it/` (ADR 0043), e.g.
> `cargo test -p studybible-store --test it userdata_upgrade_restore`.
> Benchmarks are manual, not automated tests.

> Test layout note (2026-11-19, ADR 0042/0043): `split_panes_test.dart` and
> `back_navigation_test.dart` are now one scenario per file under
> `test/split_panes/` and `test/back_navigation/`; many tests cited below were
> deleted. File/line references are historical evidence of that date.

Date: 2026-11-19. Status: execution authorized by owner; conditional acceptance
and external-action gates remain. Parent: [POST-RELEASE-PLAN.md](POST-RELEASE-PLAN.md)
(ADR 0033), [PLAN-COMPARISON-PANES.md](PLAN-COMPARISON-PANES.md) (ADR 0034),
[PLAN-READER-AUDIT-REPAIRS.md](PLAN-READER-AUDIT-REPAIRS.md) (ADR 0037),
[ADR 0038](adr/0038-web-backlog-delayed-parity.md).

This document is written so an automated coding agent can execute each task
deterministically with minimal guesswork.

## Execution clarification (ADR 0041, authoritative over estimates below)

- Owner authorized execution and useful parallel subagents. One coordinator
  owns shared docs/commits. Subagents do not stage, commit or edit shared docs.
  Cargo/Flutter builds and all resource measurements run serially.
- M1 uses actual module-kind metadata for unloaded as well as loaded modules;
  API/type/generated binding files may be changed if needed to expose it.
  Tests for Back already exist; extend and execute them.
- P2 fixtures must match actual versioned schemas, not the unverified claim
  that 1.1.2 uses schemas v1-v3. Verify attachment bytes and index separately
  from record/reference export. Document unsupported cases and fix verified
  in-scope backup defects before claiming success.
- P3 cannot fabricate real queries or judge its own held-out gold as independent.
  Require owner-approved queries/rubric/thresholds; synthetic preparations are
  not completed user evaluation.
- M2 must use strong identity, validate cache hits, stream bounded decompression,
  retain original source identity and handle concurrency/interrupted writes.
  A disk-budget contract must cover pinned entries and oversize modules before
  code. mmap and earlier size/speed figures are hypotheses, not guarantees.
  Keep the existing 150 MB one-translation gate; measure multi-module loads
  separately. Do not freeze/cancel v2 or VFS based on estimates.
- F1/F2 require documented rights for each shipped input/derived dataset.
  Fact-only display does not by itself remove dataset licensing. The estimates
  below (2-5 MiB, under 10 MiB) are provisional planning targets, not evidence.
- Do not publish, push or install an APK on the owner's phone without separate
  explicit permission. Web remains paused.

## 0. Mandatory rules for every executing agent

Read these rules before running any tool or edit.

1. **Approval gate**: Per `AGENTS.md`, write architectural changes to docs
   first, and do **not** start coding any new track without explicit owner
   approval for that track. Installing a new APK on the owner's phone also
   requires separate explicit permission.
2. **Forbidden repository**: **Never** read, write, list, or run commands in
   `C:\StudyBible-priv`.
3. **Preserve existing local work**:
   - **Never delete, move, rename, or clean** untracked scratch files in the
     root of `C:\StudyBible` (`analyze*.py`, `esv2016_*.sqlite`, `mr_*.json`,
     `ttesv.txt`, `StudyBible/`, `nul`, etc.). Task `P1` only inspects and
     documents them.
   - **Never revert or overwrite** existing uncommitted user edits (such as
     OQ 64 in `docs/OPEN-QUESTIONS.md`).
4. **Web is paused (ADR 0038)**: Do not port new features to
   `native_bridge_web.dart` and do not block native tasks on Web builds or
   browser tests. Keep `studybible-core` free of `std::fs` and
   `std::thread::sleep` so the `wasm32-unknown-unknown` check in
   `scripts/ci.ps1` stays green.
5. **Documentation language (ADR 0033)**: All new docs and ADRs are English
   only. `docs/ROADMAP.md` is local-only and must never be committed or pushed.
6. **Tooling & shell**:
   - Shell on Windows is PowerShell 5.1: chain commands with `;`, never `&&`
     or `||`. Check `$LASTEXITCODE` when needed.
   - Use official Cargo (`cargo`, never `cargo-dev`) for `scripts/ci.ps1`,
     Flutter hooks, and release APKs (ADR 0036).
   - Every `unsafe` block needs a `// SAFETY:` comment.
   - In `ReadingScreen`, route exits must use `_popRoute()`, `_stackBack()`,
     or `_hierarchyBack()` (`scripts/check-agent-rules.ps1`).
   - Run Flutter commands inside `C:\StudyBible\apps\studybible-flutter` with
     `$env:STUDYBIBLE_DATA = 'C:\StudyBible-data'`.
7. **Commits**: Commit only verified steps, grouped by directory (`docs/`,
   `crates/`, `apps/`, root). Never push unless the owner explicitly asks.
   Never claim PASS on skipped or blocked checks.

## 1. Stream layout and concurrency map

Run **at most one Main Stream task** plus **independent Parallel Stream
tasks** whose allowed files do not overlap.

```mermaid
flowchart LR
  M1[M1: CI + Reader tails] --> M2[M2: Disk LRU mmap cache]
  M2 --> M3[M3: Device pass + Release]
  P1[P1: Scratch inventory + README]
  P2[P2: Backup/Upgrade + Sync ADR]
  P3[P3: Frozen queries + term_alias]
  M3 --> F1[F1: Light topical search]
  P3 --> F1
  F1 --> F2[F2: Factual knowledge cards]
```

| Stream | Task ID | Can run in parallel with | File ownership (disjoint) |
|---|---|---|---|
| Main | `M1` | `P1`, `P2`, `P3` | `apps/studybible-flutter/rust/src/api/semantic.rs` (fmt only), `apps/studybible-flutter/lib/screens/reading_screen.dart`, `apps/studybible-flutter/lib/reader/*`, `apps/studybible-flutter/lib/data.dart`, `apps/studybible-flutter/test/*` |
| Main | `M2` | `P1`, `P3` | `docs/adr/0039-*.md`, `crates/studybible-store/src/*`, `apps/studybible-flutter/rust/src/api/module.rs` |
| Main | `M3` | `P1`, `P2`, `P3` | Build artifacts, device logs in `tmp/`, verification notes in `docs/` |
| Parallel | `P1` | `M1`, `M2`, `M3`, `P2`, `P3` | `docs/LOCAL-SCRATCH-INVENTORY.md`, `README.md` |
| Parallel | `P2` | `M1`, `M3`, `P1`, `P3` | `crates/studybible-store/tests/userdata*.rs`, `docs/adr/0040-*.md` (docs only for sync) |
| Parallel | `P3` | `M1`, `M2`, `M3`, `P1`, `P2` | `STUDYBIBLE_DATA/work/strongs/semantic/` eval/alias files, `tools/strongs/semantic/` data lists |
| Follow-on | `F1` | `P1`, `P2` | `tools/strongs/semantic/*`, `apps/studybible-flutter/rust/src/api/semantic.rs`, `apps/studybible-flutter/lib/screens/search_screen.dart`, FRB generated files |
| Follow-on | `F2` | `P1`, `P2` | `apps/studybible-flutter/rust/src/api/module.rs` (knowledge queries), `apps/studybible-flutter/lib/screens/*` (entity sheet/card) |

---

## 2. Main stream (execute sequentially: M1 -> M2 -> M3)

### Task M1: Restore green CI and close remaining reader tails

- **Goal**: Unblock full `scripts/ci.ps1`, fix commentary selection in the
  Comparison preset, remove dead legacy `_compare` code, and ensure the
  back-navigation widget regression actually executes instead of skipping.
- **Preconditions**: Owner approval for `M1` code edits.
- **Files allowed to touch**:
  - `apps/studybible-flutter/rust/src/api/semantic.rs` (formatting fix only)
  - `apps/studybible-flutter/lib/data.dart`
  - `apps/studybible-flutter/lib/screens/reading_screen.dart`
  - `apps/studybible-flutter/lib/reader/pane_controller.dart`
  - `apps/studybible-flutter/lib/reader/reader_pane.dart`
  - `apps/studybible-flutter/lib/reader/chapter_renderer.dart` (only if
    referencing removed `_compare` fields)
  - `apps/studybible-flutter/test/split_panes_test.dart`
  - `apps/studybible-flutter/test/back_navigation_test.dart`
  - `docs/PLAN-READER-AUDIT-REPAIRS.md`, `docs/ROADMAP.md`
- **Steps**:
  1. **Fix `rustfmt` blocker**: Run `cargo fmt --all` in `C:\StudyBible`
     (currently fails on line wrapping around
     `apps/studybible-flutter/rust/src/api/semantic.rs:547`). Inspect
     `git diff` to confirm formatting-only changes.
  2. **Run full CI baseline**:
     `powershell -NoProfile -ExecutionPolicy Bypass -File C:\StudyBible\scripts\ci.ps1`
     Confirm all 6 steps (`fmt`, `clippy`, `test`, `wasm32`, `deny`,
     `agent-rules`) pass.
  3. **Filter non-Bible modules in Comparison preset**:
     - Inspect `installedModules` in `apps/studybible-flutter/lib/data.dart`
       and `_applyPreset` in
       `apps/studybible-flutter/lib/screens/reading_screen.dart` (around
       lines 395-425).
     - Add a helper (e.g. `installedBibleModules` or `isBibleModule(id)`)
       that excludes `kind == 'commentary'`, `kind == 'dictionary'`,
       `kind == 'layer'`, and `kind == 'knowledge'` (allowing `bible`, empty
       legacy kind, and `interlinear` only if explicitly intended; default
       strictly `bible` / empty kind for auto-selection).
     - Use that helper when choosing `second` in `_applyPreset('comparing')`
       and any default comparison fallback so `comm-henry` is never picked
       automatically as a Bible translation.
     - Add a failing regression test in `test/split_panes_test.dart` with a
       commentary module installed alongside Bibles, confirm it fails before
       the fix, then confirm it passes after.
  4. **Remove dead legacy `_compare` renderer**:
     - Grep for `_compare`, `_cmpDoc`, `_mobilePane`, and any unused legacy
       side-column code in `lib/reader/pane_controller.dart`,
       `lib/reader/reader_pane.dart`, and `lib/screens/reading_screen.dart`.
     - Verify nothing in `lib/` sets `_compare = true` or calls the legacy
       column renderer (do **not** touch interleaved comparison `_interleaved`
       or two-pane split `panes`).
     - Delete the dead legacy `_compare` state and widget branches cleanly.
  5. **Verify back-navigation regression test executes (no silent skip)**:
     - Inspect `apps/studybible-flutter/test/back_navigation_test.dart`.
     - Currently `_hasSb()` checks only `russyn.sb`. Update it to accept
       either `russyn.sb` or `russyn.sbz` in `$STUDYBIBLE_DATA/modules`.
     - Run the test with `STUDYBIBLE_DATA=C:\StudyBible-data` and verify all
       cases execute (0 skipped) and pass.
- **Verification commands** (PowerShell 5.1):
  ```powershell
  cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  cd C:\StudyBible\apps\studybible-flutter; $env:STUDYBIBLE_DATA = 'C:\StudyBible-data'; C:\StudyBible-tools\flutter\bin\flutter analyze; C:\StudyBible-tools\flutter\bin\flutter test test\split_panes test\back_navigation
  cd C:\StudyBible\apps\studybible-flutter; $env:STUDYBIBLE_DATA = 'C:\StudyBible-data'; C:\StudyBible-tools\flutter\bin\flutter test
  ```
- **Done criteria**:
  - `scripts/ci.ps1` prints `CI OK`.
  - `flutter analyze` introduces 0 new warnings/errors.
  - `split_panes_test.dart` proves commentaries are excluded from Comparison
    auto-selection.
  - `back_navigation_test.dart` runs with 0 skips and passes.
  - Full Flutter test suite passes.

---

### Task M2: Disk LRU `.sb` + `PRAGMA mmap_size` cache (replace whole-`.sbz`-in-RAM)

- **Goal**: Keep `.sbz` as the compact storage/transport format on disk, but
  unpack opened `.sbz` modules into a bounded on-disk LRU cache
  (`cache/modules/<key>.sb`) opened read-only via SQLite `PRAGMA mmap_size`
  instead of `sqlite3_deserialize` into RAM, while validating containers
  explicitly on unpack.
- **Preconditions**: `M1` complete; owner approval for the new ADR and `M2`
  implementation.
- **Files allowed to touch**:
  - Docs first: new `docs/adr/0039-disk-lru-sb-mmap-cache.md`, updates to
    `docs/DECISIONS.md`, `docs/SPEC.md`, `docs/OPEN-QUESTIONS.md` (OQ 47),
    `docs/ROADMAP.md`
  - Code: `crates/studybible-store/src/module.rs`,
    `crates/studybible-store/src/sbz.rs`,
    new `crates/studybible-store/src/cache.rs` (or module inside `store`),
    `crates/studybible-store/tests/*`,
    `apps/studybible-flutter/rust/src/api/module.rs`
- **Steps**:
  1. **Record the decision first (docs before code)**:
     - Draft `docs/adr/0039-disk-lru-sb-mmap-cache.md` specifying:
       - `.sbz` stays the canonical installed/transport artifact.
       - Native opens unpack `.sbz` to `<data_dir>/cache/modules/<stem>-<sha256_12>.sb`
         using atomic write (`.tmp` -> rename), then open via `Module::open`
         with read-only flags + `PRAGMA mmap_size = 67108864` (64 MiB cap per
         connection, OS-managed page cache).
       - Bounded disk cache budget: default **256 MiB** (configurable),
         LRU-evicted by last-access timestamp (never evict a currently open
         module in `MODULES`).
       - Explicit container validation before unpack: verify `SBZ1` magic,
         unpack size guard (`MAX_UNPACKED`), and SQLite schema check; report
         invalid containers to `@layer_status` / diagnostics rather than
         silently shadowing a valid sibling (closing the 2026-10-19
         `BUGS.md` `harness-gap`).
       - Keep `Module::open_bytes` intact for tests and in-memory callers.
       - Freeze module format v2 (ADR 0018) and custom VFS (OQ 47 variant A)
         unless real measurements after `M2` still breach limits.
     - Update `docs/DECISIONS.md`, `docs/SPEC.md`, `docs/OPEN-QUESTIONS.md`,
       and `docs/ROADMAP.md`. Stop for owner approval if not already granted.
  2. **Implement disk LRU cache in `crates/studybible-store`**:
     - Add a self-contained `DiskCache` helper (e.g.
       `crates/studybible-store/src/cache.rs`):
       - Computes cache key from file size + mtime + first/last hash or
         header/file SHA-256 (fast deterministic key that invalidates when
         `.sbz` is replaced).
       - Validates `sbz::is_sbz` magic before unpacking; returns a clear
         typed error on foreign containers (zlib/gzip/corrupt).
       - Writes unpacked `.sb` to `<cache_dir>/<key>.tmp.<pid>`, fsyncs/closes,
         atomically renames to `<cache_dir>/<key>.sb`.
       - Touches mtime/access ledger on hit; when total bytes in `cache_dir`
         exceed `max_bytes` (256 MiB default), deletes oldest entries not in
         an active-paths set.
     - In `Module::open(path)` (`crates/studybible-store/src/module.rs`):
       - Apply defensive pragmas as today (`SQLITE_DBCONFIG_DEFENSIVE`,
         `trusted_schema=OFF`, `query_only=ON`).
       - Apply `PRAGMA mmap_size = 67108864;` (ignore error gracefully if a
         platform SQLite build disables mmap).
  3. **Wire `open_any` / `open_cached` in
     `apps/studybible-flutter/rust/src/api/module.rs`**:
     - Resolve `<cache_dir>` under the module directory's sibling `cache/modules`
       (or app cache dir passed at startup).
     - When `open_any` receives a `.sbz`, unpack via `DiskCache` and call
       `Module::open(&cached_sb_path)` instead of `Module::open_bytes`.
     - Ensure `SearchIndex` (which borrows `module.conn()`) and all layer
       paths (`xrefs`, `strongs`, `step-orig-idx`, `knowledge`, `semantic-vec`)
       work unchanged on cached `.sb` handles.
     - On Windows, verify LRU eviction handles locked/open `.sb` files cleanly
       (skip file if removal fails with sharing violation; never fail open).
  4. **Add unit and regression tests**:
     - Unpack valid `SBZ1` -> cache hit on second open -> `Module` reads
       verses, embedded FTS, glob scan, and `search_strong`.
     - Replacing `.sbz` with updated content invalidates the cache key.
     - Cache over budget evicts oldest closed entry while preserving open
       entries.
     - Corrupt or zlib-headed `.sbz` returns a clear error and leaves no
       orphaned `.tmp` file.
     - Memory benchmark test comparing RSS / process working set before vs
       after opening multiple heavy `.sbz` modules (`russyn`, `eng-kjv2006`,
       `xrefs-consensus`, `step-orig-idx`).
- **Verification commands**:
  ```powershell
  cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  cd C:\StudyBible\apps\studybible-flutter; $env:STUDYBIBLE_DATA = 'C:\StudyBible-data'; C:\StudyBible-tools\flutter\bin\flutter test
  ```
- **Done criteria**:
  - All Rust and Flutter tests pass; `scripts/ci.ps1` prints `CI OK`.
  - Opening `.sbz` modules no longer calls `sqlite3_deserialize` on the native
    production path.
  - Measured multi-module working-set RAM drops measurably below the 150 MB
    requirement, and disk cache stays bounded by the configured cap.

---

### Task M3: Single combined Android & Windows release verification pass

- **Goal**: Build official release binaries after `M1` + `M2`, run one
  unified real-device acceptance pass covering comparison panes (A9-A15),
  reader repairs (R1-R7), and `M2` memory/startup measurements, and prepare
  the release candidate.
- **Preconditions**: `M1` and `M2` verified; **separate explicit owner
  permission** before installing the new APK on the owner's Android phone.
- **Files allowed to touch**:
  - Verification logs in `tmp/release-verify-<date>/` (gitignored)
  - Status updates in `docs/PLAN-COMPARISON-PANES.md`,
    `docs/PLAN-READER-AUDIT-REPAIRS.md`, `docs/ROADMAP.md`, `CHANGELOG.md`
- **Steps**:
  1. Build release artifacts using **official Cargo** (never `cargo-dev`):
     ```powershell
     cd C:\StudyBible\apps\studybible-flutter; C:\StudyBible-tools\flutter\bin\flutter build apk --release --target-platform android-arm64
     cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-apk-api.ps1
     cd C:\StudyBible\apps\studybible-flutter; C:\StudyBible-tools\flutter\bin\flutter build windows --release
     ```
  2. Record SHA-256 of the built arm64 APK and verify bridge API <= 21
     (minSdk 26).
  3. Ask owner permission before installing on phone. Once installed, run and
     record actual observed results (PASS / FAIL / SKIP, no assumptions) for:
     - **Panes (A9-A15)**: continuous linked drag & fling (no trailing jump),
       shifted Psalms (`russyn` vs `eng-kjv2006`), detach/rejoin, compact
       narrow selector, orientation change, restart restoration, Comparison
       preset excluding commentaries.
     - **Reader repairs (R1-R7)**: incoming link beats saved right-pane focus,
       repeated verse jump stability, top marker visibility (no clipping),
       Book feed linked scrolling, wide & compact headers at large text scale,
       no duplicate top clearance.
     - **Resource measurements (fresh process, cold and warm)**:
       - Cold start time to interactive chapter.
       - Peak & steady RSS with 1 translation, then 2 translations +
         `xrefs-consensus` + `strongs-step-ru` + `step-orig-idx` open.
       - Disk usage of `cache/modules/` after opening modules.
  4. Record exact measurements, device model/OS, APK SHA-256, and any open
     defects in the docs. Do not claim release readiness if any required gate
     fails.
- **Done criteria**:
  - `check-apk-api.ps1` passes.
  - All checks above have explicit recorded evidence (build hash, raw numbers,
    pass/fail per item).

---

## 3. Parallel stream (independent; zero file overlap with Main stream)

### Task P1: Inventory root scratch files (read-only) and refresh `README.md`

- **Goal**: Document what every untracked scratch file/folder in the root of
  `C:\StudyBible` is and where it came from **without moving, editing, or
  deleting any of them**, and bring `README.md` up to date with the published
  product.
- **Preconditions**: None (can run immediately in parallel with `M1`/`M2`).
- **Files allowed to touch**:
  - New: `docs/LOCAL-SCRATCH-INVENTORY.md` (documenting untracked root items;
    ask owner whether to keep gitignored/local or track in git)
  - Edit: `README.md`
  - **STRICTLY READ-ONLY**: all untracked files in `C:\StudyBible` root.
- **Steps**:
  1. Run `git -c safe.directory=C:/StudyBible -C C:\StudyBible status --short`
     to list every untracked root entry (`?? ...`).
  2. For each untracked root file or folder (`analyze.py`..`analyze5.py`,
     `a1.txt`, `br*.json`, `build_esv2016_strongs.py`, `check2016.py`,
     `check_num.py`, `converter.py`, `esv2016_*.sqlite`,
     `HANDOFF-post-tags.md`, `inspect_json.py`, `JW-Library-fork.md`,
     `make_variants.py`, `mr_*.json`, `np*.json`, `nul`,
     `strongs_coverage_2016.json`, `ttesv.txt`, `StudyBible/`, `.dsh-ops/`,
     `.wrangler/`, etc.):
     - Inspect safely (for text/scripts: read first ~30 lines; for `.sqlite`:
       size + table list read-only; for folders: top-level listing; for `nul`:
       note 0-byte Windows device artifact).
     - Record in `docs/LOCAL-SCRATCH-INVENTORY.md` a Markdown table with
       columns: `Path`, `Type / Size`, `What it is`, `Origin / Session context`,
       `Safe status (Untouched)`.
     - **Do not delete, move, rename, or modify any of these files.**
  3. Update `README.md` per `docs/POST-RELEASE-PLAN.md` section 8:
     - Put user-facing information first: F-Droid install link
       (`https://f-droid.org/packages/dev.studybible/`), current published
       status (`1.1.2` on F-Droid as of 2026-10-29; do not claim unreleased
       `dev` changes are published), 4-5 concise user scenarios (reading,
       two-pane/inline comparison, search operators, Strong's & xrefs, offline
       notes), and how users obtain/import `.sbz` modules.
     - Keep developer build instructions, repo structure, and license below.
     - Ensure English-only prose (ADR 0033) and verify every relative link in
       `README.md` exists on disk.
- **Verification commands**:
  ```powershell
  git -c safe.directory=C:/StudyBible -C C:\StudyBible status --short
  ```
- **Done criteria**:
  - Every untracked root item has an accurate, verified row in
    `docs/LOCAL-SCRATCH-INVENTORY.md`, and `git status` confirms none of
    them were deleted or moved.
  - `README.md` no longer says `Status: 1.0.1`, links cleanly to F-Droid and
    existing docs, and matches current project reality.

---

### Task P2: Userdata backup/restore/1.1.2 upgrade check + sync ADR draft (OQ 69)

- **Goal**: Prove existing backup, restore, and upgrade paths do not lose user
  notes, highlights, settings, or audio attachments, and design the serverless
  folder-sync protocol in an ADR before any sync code is written.
- **Preconditions**: None for tests and ADR draft; **do not implement sync
  code** in this task.
- **Files allowed to touch**:
  - `crates/studybible-store/tests/userdata_upgrade_restore.rs` (new test file)
  - New: `docs/adr/0040-folder-sync-event-log.md` (proposed ADR, status:
    proposed)
  - `docs/OPEN-QUESTIONS.md` (update OQ 69 status note; preserve OQ 64)
  - `docs/ROADMAP.md`
- **Steps**:
  1. Inspect `crates/studybible-store/src/userdata.rs` and existing tests
     `crates/studybible-store/tests/userdata*.rs` to confirm current schema
     version, export/import ZIP behavior, and attachment path handling.
  2. Add `crates/studybible-store/tests/userdata_upgrade_restore.rs` covering:
     - Schema v1/v2/v3 (1.1.2 baseline) database opened by current `UserData`:
       notes, highlights with `frag` selectors, bookmarks, tags, settings,
       history, and attachment references survive intact.
     - Export to ZIP -> restore into a fresh empty directory -> verify exact
       parity of every record and attachment reference.
     - Repeated import of the same ZIP produces zero duplicate entries.
     - Corrupt or truncated ZIP fails with a clear error and leaves existing
       `userdata.db` untouched.
     - Conflicting edit vs tombstone deletion follows documented merge rules
       without silent data loss.
  3. Draft `docs/adr/0040-folder-sync-event-log.md` (status: **proposed**,
     awaiting owner approval under OQ 69):
     - Protocol: per-device append-only operation log files
       (`sync/<device_id>/<batch>.jsonl`) plus content-addressed immutable
       attachments (`attachments/<sha256>.<ext>`).
     - No two devices ever write the same file (eliminates Syncthing /
       OneDrive / Google Drive / Nextcloud SQLite corruption).
     - Ordering & conflict rules: Hybrid Logical Clock (HLC) against clock
       skew, explicit deletion tombstones, conflict preservation (keep both
       note versions on concurrent text edits rather than silent overwrite),
       idempotent replay, and recovery from interrupted/partial batches.
- **Verification commands**:
  ```powershell
  cd C:\StudyBible; cargo test -p studybible-store --test userdata_upgrade_restore
  cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  ```
- **Done criteria**:
  - All upgrade/backup/restore tests pass.
  - Proposed ADR 0040 explicitly addresses every sub-requirement of OQ 69
    (concurrent edits, deletions, clock skew, out-of-order replay,
    attachments, recovery).

---

### Task P3: Freeze real RU/EN evaluation queries (OQ 68) and expand `term_alias`

- **Goal**: Build an honest, frozen evaluation benchmark of real user search
  questions and expand the clean manual RU/EN synonym thesaurus so Task `F1`
  is measured against real user value instead of Nave/Torrey alone.
- **Preconditions**: Owner supplies or approves the anonymized query list
  (keep private user messages out of git per `POST-RELEASE-PLAN.md` §4).
- **Files allowed to touch**:
  - External data workspace: `C:\StudyBible-data\work\strongs\semantic\`
    (`eval_user_queries_v1.json`, expanded alias source TSV/JSON)
  - Repo: `tools/strongs/semantic/term_alias_ru_en.tsv` (or existing alias
    source in `tools/strongs/semantic/step03d_alias.py`)
  - `docs/OPEN-QUESTIONS.md` (record frozen query set version/hash under
    OQ 68; preserve OQ 64)
- **Steps**:
  1. Create a frozen set of **30-50 queries** (split ~60% Russian / ~40%
     English, covering 4 buckets: everyday life topics, remembered-passage
     paraphrases, biblical/theological terms, and named entities/events):
     - Mark ~20% as a strict **held-out** subset (never inspected during
       tuning).
     - For each query, attach 3-8 independently verified expected passages
       (OSIS coordinates in `eng` versification) and a 0/1/2 relevance rubric
       plus "misleading hit" examples.
     - Record SHA-256 of the frozen file in OQ 68.
  2. Run the current literal FTS search (`studybible-cli` or test harness) on
     the frozen queries to capture the **literal baseline** (top-5 hit rate,
     top-10 usefulness, zero-result count).
  3. Expand `term_alias` with **150-300 clean manual RU and EN concept
     aliases** (e.g. Russian everyday -> biblical vocabulary:
     `уныние/депрессия -> скорбь, печаль, отчаяние`, `деньги -> богатство,
     сребролюбие, маммона`, `семья -> брак, муж, жена, дети`, etc.).
     - Zero copyrighted dictionary prose; review against doctrinal-neutrality
       rules (`DECISIONS.md` 2026-10-15).
- **Verification commands**:
  - Run a schema/format validator script on `eval_user_queries_v1.json`
    (valid OSIS coordinates, no empty expected lists, disjoint train/held-out
    splits) and verify `term_alias` has no duplicate keys or empty targets.
- **Done criteria**:
  - Frozen query file exists with recorded SHA-256 and literal-search baseline
    numbers.
  - Expanded `term_alias` list is clean, deduplicated, and ready for `F1`.

---

## 4. Follow-on feature stream (start after M3 and P3)

### Task F1: Lightweight explainable topical/conceptual search (no dense vectors)

- **Goal**: Ship a fast, small (~2-5 MiB `.sbz`), legally clean, explainable
  "By topic" search mode reusing existing `semantic.rs` machinery without
  dense vectors (`vec_*`) and without non-permissive DBT/Tyndale channels
  (OQ 61).
- **Preconditions**: `M3` released or accepted; `P3` frozen queries and
  `term_alias` ready; owner approval for `F1` scope (OQ 68).
- **Files allowed to touch**:
  - Docs first: ADR / amendment to ADR 0032, `docs/DECISIONS.md`,
    `docs/OPEN-QUESTIONS.md` (OQ 59, 61, 68), `docs/ROADMAP.md`
  - Builder: new `tools/strongs/semantic/build_topic_idx.py` (clean wrapper
    reusing `step03b_cardcat.py` / `step03d_alias.py` logic)
  - Rust bridge: `apps/studybible-flutter/rust/src/api/semantic.rs` (plus
    FRB regeneration)
  - Flutter UI: `apps/studybible-flutter/lib/screens/search_screen.dart`,
    `apps/studybible-flutter/lib/native_bridge*.dart`,
    `apps/studybible-flutter/test/*`
- **Steps**:
  1. **Build clean lightweight index (`topic-idx.sbz`)**:
     - Include **only** permissive/project-owned channels:
       - `knowledge.sb` entity names/aliases -> `verse_mentions` (facts);
       - `dStrong` lemmas/glosses -> `step-orig-idx` postings;
       - UBS/Louw-Nida semantic domain labels (CC BY-SA attributed if
         included, or strictly gated on owner choice);
       - Public-domain Nave's + Torrey's topic postings (no DBT, no Tyndale
         OBD -> cleanly sidesteps OQ 61);
       - Manual `term_alias` from `P3`;
       - `post_xref` from `xrefs-consensus` (score >= 4).
     - Exclude `vec_verse`, `vec_term`, `vec_tmpl`, and unreviewed LLM tags.
     - Store a compact source-kind code (`entity`, `dstrong`, `ubs`, `topic`,
       `xref`, `fts`) and display label per matched term so every hit is
       explainable.
     - Verify `stem_parity` (`rust-stemmers` == builder stems, 0 misses) and
       `module check` on the built `.sbz`.
  2. **Adapt Rust runtime (`apps/studybible-flutter/rust/src/api/semantic.rs`)**:
     - Support vector-free modules cleanly (detect missing `vec_*` tables and
       skip dense rerank `D`/`A` without error).
     - Return 1-2 concrete explanation chips per hit (e.g.
       `reasons: Vec<TopicReason>` carrying kind + label + optional target id
       such as `dStrong` or `eid`).
     - Regenerate FRB bindings (`flutter_rust_bridge_codegen`).
  3. **Add UI mode in `search_screen.dart`**:
     - Keep existing literal search untouched as the default.
     - Add an explicit separate toggle/mode ("By topic" / «По теме») when
       `topic-idx` (or compatible module) is installed; show a clear hint when
       absent.
     - Render 1-2 explanation chips under each hit (tapping a `dStrong` chip
       opens the Strong's card; tapping an `entity` chip prepares the hook
       for `F2`).
     - Reserve a filter-chip bar slot so future Bible-wide xref/topic browse
       filters (OQ 64) fit without redesigning the screen.
  4. **Evaluate honestly against `P3` frozen queries**:
     - Run the exact same `P3` queries (train and held-out separately) against
       literal baseline vs `topic-idx`.
     - Record top-5 usefulness, misleading hits, cold/warm latency, and RAM
       on device.
     - **Decision gate**: Only consider an optional ONNX query-encoder
       package later if this report shows clear unsolved failure cases on
       natural-language paraphrases.
- **Verification commands**:
  ```powershell
  cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  cd C:\StudyBible\apps\studybible-flutter; $env:STUDYBIBLE_DATA = 'C:\StudyBible-data'; C:\StudyBible-tools\flutter\bin\flutter analyze; C:\StudyBible-tools\flutter\bin\flutter test
  ```
- **Done criteria**:
  - `topic-idx.sbz` builds cleanly without DBT/Tyndale, passes `module check`
    and `stem_parity`, and fits well under 10 MiB `.sbz`.
  - Literal search behavior is unchanged.
  - "By topic" returns hits with real provenance chips (never invented from
    rank score alone) and has recorded comparative metrics against literal
    search on `P3`'s frozen queries.

---

### Task F2: Minimal factual Tree of Knowledge entity passport cards (OQ 67)

- **Goal**: Expose existing `knowledge.sb` + `step-orig-idx` data to users as
  clean, BY-SA-free factual entity cards (name, aliases, type, biblical
  relations, dStrong codes, and verse mentions), sharing the entity lookup
  path used by `F1`.
- **Preconditions**: `F1` (or at minimum shared entity bridge API) complete;
  owner approval of card scope (OQ 67).
- **Files allowed to touch**:
  - Docs first: update OQ 67 / `docs/DECISIONS.md` confirming factual-only
    minimum (no ACAI BY-SA `short_description` displayed)
  - Rust bridge: `apps/studybible-flutter/rust/src/api/module.rs` (or new
    `apps/studybible-flutter/rust/src/api/knowledge.rs`) + FRB regen
  - Flutter UI: new `apps/studybible-flutter/lib/screens/entity_sheet.dart`
    (or widget in `lib/widgets/`), entry points from Strong's card / word
    lookup and `F1` entity chips, `apps/studybible-flutter/test/*`
- **Steps**:
  1. **Enforce legal boundary (OQ 60)**:
     - The Rust API for the card must return **only factual fields**:
       localized name (RU/EN with explicit fallback), aliases, entity type
       (person/place/group/concept), disambiguation hint (e.g. first verse
       or role tag derived from biblical coordinates), biblical relations
       (parent/child/location/co-occurrence), linked `dStrong` keys, and
       paginated verse mentions resolved through `step-orig-idx` and converted
       to the active translation's versification.
     - **Do not** return or render ACAI `short_description` or other CC BY-SA
       article prose in the built-in card. Keep an optional extension point so
       user-imported encyclopedic dictionary modules can supply prose later
       without coupling their license to the app.
  2. **Implement entity card sheet in Flutter**:
     - Disambiguate homonyms explicitly (e.g., multiple Johns / Alexanders
       shown with verse anchor / family link).
     - Tapping a verse mention navigates via `workspace.go` and preserves the
       return position in the position stack (ADR 0019).
     - Handle missing `knowledge.sb` or missing `step-orig-idx` gracefully
       (hide entry or show clear state; never crash or show blank card).
  3. **Validate on a documented representative sample** (per
     `POST-RELEASE-PLAN.md` §3):
     - Same-name people/places, sparse entities, RU/EN names, alternate
       spellings, shifted versification jump & Back return.
- **Verification commands**:
  ```powershell
  cd C:\StudyBible; powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  cd C:\StudyBible\apps\studybible-flutter; $env:STUDYBIBLE_DATA = 'C:\StudyBible-data'; C:\StudyBible-tools\flutter\bin\flutter analyze; C:\StudyBible-tools\flutter\bin\flutter test
  ```
- **Done criteria**:
  - Entity passport opens from word/Strong's lookup and `F1` entity chips,
    disambiguates homonyms, navigates to verses with working Back return,
    contains zero CC BY-SA prose, and passes all Rust/Flutter tests.

---

## 5. Explicit non-goals (do NOT start in this cycle)

Do not begin work on any of the following until the owner issues a separate
command and its gate is satisfied:

- **ONNX query encoder (`tract-onnx` + ~4 MB verse vectors)**: wait until
  `F1` is evaluated on `P3`'s frozen real-user queries.
- **Custom text engine `studybible-text` (ADR 0021)** and **module format v2
  (ADR 0018)**: remain deferred behind measured post-`M2` limits.
- **Live multi-device sync code**: only `P2` (backup/restore verification and
  proposed ADR 0040) runs in this cycle.
- **Plugin API v1 (ADR 0020)** and **Web parity / browser gates (ADR 0038)**.
- **Bulk Russian Strong's translation of all 22,743 keys (OQ 57)** and
  **moving/deleting root scratch files**.
