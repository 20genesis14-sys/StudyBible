# Stage 1 — M4: Data slice, real russyn.sbz byte parity (2026-12-19)

Lane: worktree mito-net-core-962ee36489, branch mito/net-core. Continuation of
DOTNET-STAGE1-M1-M2-CORE-PORT-2026-12-19.md and DOTNET-STAGE1-M3-TIERCOMPOSER-2026-12-19.md.
Owner-facing report; no external publishing. The file name keeps the milestone date requested
by the lane brief; the work and measurements were made on 2026-12-19 MSK.

## What landed

- **ModuleReader in StudyBible.Data** — the read-only module v1 slice:
  - safe opening through Microsoft.Data.Sqlite.Core + SQLitePCLRaw e_sqlite3;
  - Mode=ReadOnly, PRAGMA query_only=ON, trusted_schema=OFF, mmap_size=0, cache_size=-2000;
  - SQLITE_DBCONFIG_DEFENSIVE=ON and DQS DML/DDL off through sqlite3_db_config on the
    Microsoft.Data.Sqlite Handle;
  - application_id, required tables, expected-column probes, format_version, non-empty id,
    unknown required capability refusal (only pack is supported, as in Rust);
  - meta (all keys retained in Raw), ordered books with titles, book headers;
  - chapter assembly: blocks by seq, row spans (f/x/v) merged with decoded span_pack t-spans
    by seq, verse-boundary synthesis from verse changes across the whole chapter, unknown span
    kinds ignored, absent book/chapter → null.
- **UTF-8 byte slicing before string decoding** — verses.text is read as a SQLite blob copy of
  its UTF-8 storage; (start,len) is applied to that byte array. An out-of-range slice, overflow,
  missing verse, or a slice cutting a UTF-8 scalar is ModuleException BadFormat. Only the selected
  byte slice is then decoded with throw-on-invalid UTF-8.
- **PackReader completed/corrected** — strict UTF-8 pool strings, overflow-safe bounds checks,
  the same varint/string-pool/entry semantics as crates/studybible-store/src/pack.rs.
- **Sbz streaming unpack** — ArrayPool chunks, zstd through ZstdSharp.Port, brotli through
  BrotliStream (matching the Rust reader), unknown codec refusal, 1 GiB expansion ceiling,
  empty-payload refusal.
- **Pilot disk cache** — .sbz payloads are stream-unpacked into .sbcache next to the source,
  keyed by the first 128 bits of the source SHA-256 and written through a unique temporary file
  plus atomic rename. This avoids holding the 7.7 MiB unpacked russyn image in managed memory and
  avoids dependence on sqlite3_deserialize, which Microsoft.Data.Sqlite does not expose.
- **CanonicalDump + Smoke dump mode** — dotnet/StudyBible.Smoke dump <module> <book> <chapter>
  emits sbm-chapter-dump-v1: module/meta/books/headers, raw verses.text rows, assembled blocks
  and spans with kind/style/attrs/verse/number/text, LF newlines and deterministic escaping.
- **Rust oracle** — crates/studybible-store/examples/dump_chapter.rs emits the same canonical
  format through the real Rust Module::chapter implementation.
- **IModuleReader in StudyBible.Core** — a new narrow port introduced by this milestone, not a
  pre-existing skeleton file. Git truth: parent commit 84877da has no
  dotnet/src/StudyBible.Core/IModuleReader.cs. `git log --all` additionally shows the Empryo
  checkpoint ref `refs/empryo/cp-tabmxtxa.c0b3875b-3-m4-data-m5-fts5`; it is not skeleton ancestry —
  its parent is the same 84877da and it captured the M4 draft surface. The placement follows the
  architecture document's modular-monolith rule that narrow replaceable ports live in Core while
  their v1 implementations live in Data (§2.1/§2.2). The port is limited to metadata, book ids,
  capabilities and chapter assembly; ModuleReader is the replaceable v1 implementation.
- **Tests** — synthetic SQLite modules built by the test itself: metadata/books/headers,
  packed/row span merge order with duplicate-seq stability, f/x caller+attrs+part, explicit v,
  verse zero/NULL, empty blocks, NFC after byte slicing, UTF-8-byte meta ordering, BadFormat on a
  slice cutting Cyrillic UTF-8, unknown required refusal, wrong application_id refusal,
  non-UTF-8 pack pool refusal.

## NFC decision at the Data boundary

Rust does **not** NFC-normalize in Module::chapter: rusqlite hands it the stored UTF-8 text and
spans remain byte-identical to the module. The divergence is deliberate architecture, not a local
improvisation: `DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md` §5.1, row
"NFD-деградация в AwAUI.Text", gives the hard rule (quoted verbatim from the Russian original): "NFC-нормализация входных текстовых прогонов
при загрузке/импорте; тест на NFD→NFC паритет в CI" — "NFC normalization of input text runs
at load/import time; an NFD→NFC parity test in CI". The implemented boundary is therefore:

1. slice exactly by stored UTF-8 bytes;
2. decode that slice strictly;
3. apply NormalizationForm.FormC to the decoded string.

Normalization can never invalidate offsets because it happens after slicing. It also applies to
direct span text, pack pool strings, markers, headers, book titles and meta values as they cross
into string. This is a deliberate semantic deviation from Rust for future NFD modules, documented
here rather than hidden. It does not affect the proof modules: a scan of russyn.sbz found
**0 NFD strings out of 38,716** inspected text/style/attrs/marker strings, and the 6,959 row-span
text/style/attrs/caller fields of eng-kjv2006 likewise contain no NFD. Consequently every
Rust/.NET byte comparison below is exact. The AwAUI shaping adapter still performs its own NFC
composition at the rendering boundary, as in M3. The required permanent CI proof is
`ModuleReaderTests.Composes_nfd_text_only_after_utf8_byte_slicing`: it stores raw NFD in SQLite,
verifies that the database row remains NFD, and requires NFC on every reader output surface.

## Deviations and scope decisions

1. **mmap_size=0 instead of Rust's 8 MiB** — mandatory from the architecture document: Android
   lmkd accounts mapped pages in PSS, and the pilot must not import that memory behavior.
2. **Disk cache without LRU eviction** — cache.rs eviction/touch budgeting is outside the pilot.
   The atomic content-keyed write and streaming behavior are present; cleanup policy is M5+ scope.
3. **Brotli is supported** because the Rust reader supports it; xz remains reserved/unsupported.
   The primary required codec is zstd through the managed ZstdSharp.Port.
4. **FTS is not implemented and is not part of the M4 reader port**. The initial M4 draft had a
   speculative SearchFts/FtsHit member, but embedded FTS is milestone M5 and the architecture
   gives search its own narrow ISearchEngine port; review correctly rejected that premature surface.
   It was removed. HasEmbeddedFts remains only as schema capability detection.
5. **Core was changed exactly at the IModuleReader port** described above. This is a documented
   architectural addition, not a hidden pre-existing skeleton edit; no existing Core domain model
   shape was changed. The pre-existing 46 Core/App/UI tests still pass unchanged.
6. **CanonicalDump is oracle infrastructure**, not a public app format. Its per-span verse field
   is the reading-flow context; rawverses lines independently preserve the stored verses.text rows.
   Meta keys are ordered by unsigned UTF-8 bytes, matching SQLite `ORDER BY key` with BINARY
   collation. `ModuleReaderTests.Canonical_dump_orders_meta_keys_by_utf8_bytes` pins the divergent
   U+E000/U+10000 pair: factually UTF-16 ordinal places U+10000 first because it starts with a
   surrogate, while UTF-8 byte order and SQLite place U+E000 first.
7. Microsoft.Data.Sqlite has no public sqlite3_deserialize API, so the memory-image path of Rust
   open_bytes was not mirrored. The disk-cache path is the correct pilot equivalent.

## Byte-parity proof against Rust

Commands:

- Rust: cargo build -p studybible-store --example dump_chapter, then
  target/debug/examples/dump_chapter apps/studybible-flutter/assets/modules/russyn.sbz BOOK CH
- .NET: dotnet run --project dotnet/src/StudyBible.Smoke --no-build -- dump
  apps/studybible-flutter/assets/modules/russyn.sbz BOOK CH
- comparison: cmp byte-for-byte; SHA-256 below is the hash of both identical outputs.

| chapter | result | SHA-256 | bytes | blocks/spans/rawverses |
|---|---|---|---:|---|
| RUT 1 | identical | 3203dcba1f4a62a0adb2b93010aad6b352ae0ad53bf5824bdb8f07955941b060 | 17,751 | 1 / 44 / 22 |
| GEN 1 | identical | 692380e063b35c0ba57fe5caf948e7ae1bcb8dd00da28682bc3853e215844758 | 20,032 | 1 / 62 / 31 |
| JHN 1 | identical | 32e2496a9e34e92f58d829f1b94021a5b1ee3c1f7547782e16305857736bb4ad | 24,953 | 1 / 102 / 51 |
| PSA 117 | identical | 072b081c2ad0a543c8f9543d1a929cdcb4c6a1eb42702b81b7778722854ba5a8 | 14,763 | 30 / 59 / 30 |
| PSA 118 | identical | 2881ef7da9e776091d4ef31145d093de2c966bee5243749f845af4c1e8cb8213 | 61,715 | 177 / 353 / 177 |
| EXO 20 | identical | 4e819a8bbabf01d5085cf4ec54d6cacb33628eedd6c96545577b73293e71efe4 | 16,489 | 1 / 52 / 26 |
| MAT 5 | identical | c3f68d4750ba1f05c4539142c82c7d655581e767e866a8834689ab790e50cef0 | 32,439 | 129 / 224 / 48 |

Both PSA 117 and PSA 118 exist in russyn.sbz; both were compared rather than guessing which
numbering the brief intended. Totals: **7/7 chapters byte-identical, 0 diffs**.

Coverage boundary: `SELECT kind,count(*) FROM spans GROUP BY kind` returns zero rows in russyn.sbz,
so the table above proves packed `t`-spans but not row-span merging. That gap is covered permanently
by `ModuleReaderTests.Merges_row_and_packed_spans_with_edge_verse_semantics` and by the eng-kjv2006
proof below.

After the meta ordering fix, RUT 1, PSA 118 and MAT 5 were regenerated against Rust: all three
remained byte-identical with exactly the hashes in the table. That is expected, not assumed: every
russyn meta key is ASCII, so UTF-8 byte order and UTF-16 ordinal coincide there.

## Row-span byte-parity proof: eng-kjv2006

The Rust oracle needed no kjv-specific extension: `dump_chapter.rs` already opens any `.sb`/`.sbz`
through the same format detection and cache path. Exact reproduction: first run
`cd dotnet && dotnet publish src/StudyBible.Smoke -c Release -r linux-x64`, return to the repository
root, then compare these two outputs with `cmp`:

- Rust: `target/debug/examples/dump_chapter apps/studybible-flutter/assets/modules/eng-kjv2006.sbz BOOK CH`
- NativeAOT: `dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke dump apps/studybible-flutter/assets/modules/eng-kjv2006.sbz BOOK CH`
- comparison: `cmp` byte-for-byte; SHA-256 below is the hash of both identical outputs.

eng-kjv2006 has **6,959** stored row spans, all kind `f`; there are no stored `x` rows in this module.
The `x` branch is covered by the synthetic edge test. All runs below used the native binary, not the
Debug managed assembly.

| chapter | result | SHA-256 | bytes | f/x spans | blocks/spans/rawverses |
|---|---|---|---:|---:|---|
| DAN 11 | identical | 07f520a15b30256a693e9e772cdfddbcd296fa0200f3c519d3a3d9fb9cea2740 | 77,683 | 35 / 0 | 4 / 1,108 / 45 |
| DAN 2 | identical | 1cc66983e7018bdb1f1832d185a5daa8330fad9232500991be6095403041d87d | 94,222 | 22 / 0 | 8 / 1,419 / 49 |
| PSA 119 | identical | 7593742ce82d619e64f244f42fd951b283a4c7d3a43d360318e55d6bab5cf159 | 140,868 | 30 / 0 | 236 / 2,138 / 176 |

Totals: **3/3 eng-kjv2006 chapters byte-identical, 0 diffs, 87 f-spans exercised**.

## Verification numbers

- Final dotnet test after review fixes: **54/54 green**, 0 failed, 0 skipped — the previous 46 tests
  plus 8 Data tests.
- Final dotnet publish src/StudyBible.Smoke -c Release -r linux-x64: success.
- IL2xxx/IL3xxx warnings: **0**; any-warning grep count: **0**.
- NativeAOT binary: **11,419,656 bytes**. Final native/Rust regeneration: russyn RUT 1, PSA 118
  and MAT 5 plus eng-kjv2006 DAN 11, DAN 2 and PSA 119 — **6/6 byte-identical**, hashes above.
- The ordinary Smoke mode still prints the existing Core/TierComposer/Accentor probe lines.
- Wall clock for M4 implementation, oracle, tests, publish proof and this report: about **35 minutes**
  (roughly 08:25–09:05 MSK). Rust oracle package build itself took 15.1 s after dependencies were warm.

## AwAUI 0.2.27 evaluation

The AwAUI update report `AWAUI-UPDATE-REPORT-2026-12-19.md` was read before the attempted bump: it found no breaking changes and no AwAUI.Text/Unicode/shaping movement since 16 December; upstream 0.2.27 adds #61 zero-reflection AOT bindings. The bump itself was nevertheless **rejected for now** because the package is not restorable:

- nuget.org flat-container metadata still ends at AwAUI **0.2.26**;
- the direct `awaui.0.2.27.nupkg` URL returns 404;
- upstream release workflow v0.2.27 failed: **Pack success, Pack iOS cancelled, Publish to nuget.org skipped**.

A local CI artifact was deliberately not used because repository builds must reproduce from restorable package sources. `StudyBible.UI.AwAUI.csproj` therefore remains on **0.2.26**. Re-evaluate when 0.2.27 or newer appears on nuget.org; no glyph/TierComposer regression test was meaningful before that because the requested package cannot restore.

## Open questions / next-lane items

- Decide the final cache directory policy for installed modules (next to source is the Rust pilot
  behavior, but mobile install directories may be read-only) and port eviction when capacity policy lands.
- FTS/token/alignment readers remain M5+, as requested.
