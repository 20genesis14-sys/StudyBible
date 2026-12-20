# Stage 2 — userdata.db v4 port to .NET (M3/M4)

Date: 2026-12-20. Lane: `mito/stage2-userdata` (based on dev). Owner files:
`dotnet/src/StudyBible.Data/UserData.cs`, `dotnet/src/StudyBible.Data/UserDataTypes.cs`,
tests in `dotnet/tests/StudyBible.Tests/UserData*.cs`.

## Scope

Milestone cards M3/M4: read/write notes, bookmarks, highlights, tags, history;
schema migrations 1→4; tombstone/rev/device semantics; WAL/busy_timeout; canon
backfill through versification; backup/transfer zip+JSON export/import, merge and
relink; migration proof against a real Flutter userdata.db copy.

## Oracle sources

| Oracle | Use |
|---|---|
| `crates/studybible-store/src/userdata.rs` | schema, migrations, CRUD, merge, relink, export semantics — ported 1:1 |
| `crates/studybible-store/tests/it/userdata.rs` | round-trip test ported 1:1 |
| `crates/studybible-store/tests/it/userdata_extra.rs` | tombstone propagation, reopen |
| `crates/studybible-store/tests/it/userdata_relink.rs` | relink move/orphan/stamp |
| `crates/studybible-store/tests/it/userdata_upgrade_restore.rs` | schema fixtures 1–4, corrupt archives, safe-restore gate |
| `/home/ged300/StudyBible-data/userdata.db` | real Flutter production database (never opened in place — always copied first) |

## Schema and migration notes

- Schema version lives in `meta('schema')`; current = "4". Tables: `meta(key,value)`,
  `entries` (21 columns), index `entries_anchor(module, book, chapter, verse)`.
- v1→v3 adds `vrs`, `module_ver`, `canon_*`; v2→v3 adds `canon_*` only; both run
  canon backfill for **live** rows with a known `vrs` through `Versification.Builtin` +
  `CanonRange` (min/max of `ToOrg`). v3→v4 adds `frag`.
- Fresh databases are created directly at v4.
- Legacy service-record automigrations on every open (in this order):
  1. `kind='mark' AND text LIKE 'hist%'` → `kind='hist'`;
  2. newest live `module='settings' AND book='SET'` mark → `meta('settings')`, rows tombstoned;
  3. newest live `module='*' AND text='pos'` mark → `meta('last_position')`, rows tombstoned.
- Open: `PRAGMA busy_timeout=5000`, `PRAGMA journal_mode=WAL`; the whole migration runs
  in one transaction.
- Tombstones: `remove` sets `deleted/updated=now`, `rev+1`, `device`; rows stay in the
  database and ride in exports so archive merge lets a deletion beat an older live row.
- Merge: per id — absent → insert (added); incoming `updated` strictly newer → overwrite
  (updated); otherwise skipped. `rev`/`device` travel with the row.
- Ids: 13 lowercase hex digits of unix milliseconds + 5 hex digits of a process sequence,
  matching the Rust layout.
- JSON archive: zip with a single `userdata.json` entry, stored uncompressed.
  Document: `{"format":"studybible-userdata","version":"4","entries":[…]}`.
  Kind serializes serde-style (`highlight`, `hist`) — **not** the SQL form `hl`;
  import accepts both. Archives of versions 1–3 are accepted (new fields default).
- Safe restore: every entry is validated **before** the write transaction starts, so a
  malformed archive never partially applies (P2 acceptance gate from the Rust test suite).

## Review round 1 fixes (2026-12-20, blocking findings)

1. **Strict optional-field validation.** Pre-fix `OptInt`/`OptU16`/`OptString` treated a
   present-but-malformed optional field as absent: `"deleted":"tombstone"` imported as
   `deleted=0` and could resurrect a deleted record through newest-wins merge;
   `"canon_ch1":70000` silently became 0. The Rust oracle (serde) applies defaults only to
   ABSENT fields — verified at `crates/studybible-store/src/userdata.rs` import loop.
   Fixed: any present optional field with the wrong JSON type, a non-integral number or an
   out-of-range value throws `UserDataException(BadFormat)` before the write transaction.
   Regression: `UserDataStrictImportTests` — tombstone-resurrection, canon out-of-range,
   wrong-type, non-integral, malformed rev, plus absent-field and valid-archive controls.
2. **Strict UTF-8 archive decoding.** Pre-fix `StreamReader(Encoding.UTF8)` silently
   replaced invalid bytes with U+FFFD inside user notes; Rust `read_to_string` rejects the
   whole archive. Fixed: payload bytes decoded with `UTF8Encoding(false, true)` —
   `DecoderFallbackException` rejects the archive (`UserDataErrorKind.Io`, matching the
   Rust error channel) before any write. Regression: invalid byte 0xff inside a note text
   in a valid-CRC zip is rejected with the database unchanged.
3. **Scalar-accurate context stamping.** Relink stamping of context-less records now counts
   Unicode scalar values (`TakeScalars`, Rust `chars().take(40)`) instead of UTF-16 units;
   non-BMP verse openings no longer shorten the context or risk splitting a surrogate pair.
   Regression: 45 non-BMP letters → stamped context is exactly 40 runes / 80 UTF-16 units.

## Deviations from the Rust oracle

1. `relink` resolves modules through the narrow `IRelinkModule` interface
   (versification, module version, verse text) instead of `studybible_store::Module` —
   the module store belongs to another lane; the app layer will adapt `ModuleReader`.
   Relink logic itself (fresh/stamped/moved ±2 verses/orphaned/skipped, orphans list in
   `meta('orphans')`) is ported exactly.
2. Relink tests fake `IRelinkModule` with the same verse texts as the Rust USFM fixtures
   instead of building real .sb modules (module writer is another lane's scope).
3. JSON serialization is hand-written (`Utf8JsonWriter`/`JsonDocument`) — no reflection,
   NativeAOT/trimming safe (IL2026/IL3050 clean).
4. Markdown export ported as in Rust (export-only); not covered by Rust integration tests,
   smoke-covered by compilation only.

## Evidence

### Test runs

```
cd dotnet && dotnet test tests/StudyBible.Tests/StudyBible.Tests.csproj --filter "FullyQualifiedName~UserData" --nologo -v q
# Passed: 22, Failed: 0, Skipped: 0 (after review fixes)
cd dotnet && dotnet test tests/StudyBible.Tests/StudyBible.Tests.csproj --nologo -v q
# Passed: 107, Failed: 0, Skipped: 0 (after review fixes)
```

Coverage map: round-trip incl. tombstone export/import, newest-wins merge both directions
(`UserDataTests`); tombstone propagation across databases, reopen persistence
(`UserDataExtraTests`); schema 1/2/3/4 → 4 upgrades with independent fixtures, double
reopen, canon backfill only for live rows, corrupt/truncated/bad-JSON archives leaving
state untouched, invalid-entry rollback gate (`UserDataUpgradeRestoreTests`); relink move
to a nearby verse with rev bump, orphan on lost context with `meta('orphans')`, stamping
of context-less rows, skipped uninstalled modules (`UserDataRelinkTests`); real-copy
oracle (`UserDataFlutterOracleTests`).

### Build/publish warning scan

```
cd dotnet && dotnet build --nologo -v q            # 0 warnings
cd dotnet && dotnet publish src/StudyBible.Headless/StudyBible.Headless.csproj -c Release -r linux-x64 --nologo
# 0 warnings, 0 IL2026/IL3050/ILxxxx trim/AOT warnings; publish succeeded
```

### Real Flutter userdata.db oracle comparison

- Real copy **found**: `/home/ged300/StudyBible-data/userdata.db` (+ -wal/-shm),
  schema 4, 157 rows (note 8, hl 25, mark 32, hist 84, tag 8; 153 tombstones;
  modules `*`, `engwebp`, `lexicon`, `russyn`, `search`, `settings`).
- The original file was **never opened by any mutating code**: copied with companions into
  `.empryo/tmp/userdata-work/` — once as `rust-run.db` (Rust oracle input) and once as
  `dotnet-run.db` / fresh temp copies in the test itself.
- Rust oracle binary: `.empryo/tmp/rust-oracle` (cargo project against
  `crates/studybible-store`, built in 1 m 10 s). Run: schema 4 preserved, device id
  `001a10d5bd20500000` preserved, 157 entries exported to
  `.empryo/tmp/userdata-work/rust-export.zip`.
- `UserDataFlutterOracleTests.Flutter_copy_export_matches_rust_oracle_row_for_row`:
  copies the production db again, raw-counts rows before opening (157), opens with the C#
  `UserData`, exports, and compares **every entry × all 21 fields** against the Rust
  oracle export with `JsonElement.DeepEquals` — full equality, green. Row count in == out,
  nothing lost, nothing invented.

## Artifacts (all inside .empryo/tmp, never committed)

- `.empryo/tmp/rust-oracle/` — Rust oracle binary project
- `.empryo/tmp/userdata-work/rust-export.zip` — Rust oracle export of the real copy
- `.empryo/tmp/userdata-work/{rust,dotnet}-run.db*` — working copies of the production db

## Risks / notes

- The automigration of legacy service rows is a no-op on the current production copy
  (already applied by the Flutter/Rust app long ago); both implementations agree because
  the oracle comparison covers open()+export end to end.
- `EntriesForeign`/markdown export have no Rust integration test coverage; they are
  ported 1:1 but only compile-verified.
- Tests locate the Flutter fixture via `%STUDYBIBLE_FLUTTER_USERDATA%` or the default
  path and no-op without it (user data is never committed).
