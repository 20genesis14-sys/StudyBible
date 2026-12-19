# Stage 1, milestone M5 — FTS5 over a prepared test index (.NET 11 + NativeAOT)

> **Date:** 2026-12-19
> **Status:** complete; all checks green.
> **Branch:** mito/net-core (worktree), no push/merge.

## Scope

Reading the embedded FTS5 index of a module (docs/spec/05-module-format-v1.md §fts,
crate port of crates/studybible-store/src/search.rs) in C#: MATCH + snippet() through
Microsoft.Data.Sqlite under NativeAOT, a scan oracle for glob and cross-checking,
verified on a purpose-built russyn test module plus synthetic xunit modules.

## Brief trap and how it was sidestepped

The production russyn.sbz / eng-kjv2006.sbz do NOT contain an fts index (token_pack/align_pack
are empty). They were NOT modified. Verification runs against a copy
$EMPRYO_TMP/m5/russyn-fts.sb, built by the reproducible command:

    dotnet run --project dotnet/src/StudyBible.Smoke -- mkfts \
        apps/studybible-flutter/assets/modules/russyn.sbz <out>/russyn-fts.sb

mkfts (dotnet/src/StudyBible.Smoke/FtsIndexTool.cs) stream-unpacks the .sbz into
an .sb copy (Sbz.Unpack), then in the WRITABLE copy creates the virtual table
exactly per spec: fts(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm)
with tokenize='unicode61', fills it with Normalize.ForSearch(CollapseSpaces(text))
of every verse — thereby exercising the ported C-13 on the working pipeline — and
appends meta: features=fts, norm_version=2. The module binary itself lives outside
the repo; nothing is committed to git.

Build numbers: 31,249 verses indexed; size 8,069,120 → 19,202,048
bytes (unpacked .sb + index; the fts overhead of 11,132,928 bytes uncompressed — the .sbz
would compress it back; for production modules the index is built by the converter, not this tool).

## Decisions

1. **FTS5 is present in bundled e_sqlite3.** SQLitePCLRaw.lib.e_sqlite3 2.1.14 is built with
   ENABLE_FTS5: proven by a working CREATE VIRTUAL TABLE ... USING fts5 +
   unicode61 + snippet() in the native binary (all verification below comes from it). Nothing
   needed changing or purchasing; no new NuGet packages.
2. **Point implementation instead of architecture** (per the brief): StudyBible.Data/FtsSearch.cs —
   static FtsSearch.Search/ScanOracle + FtsHit; the ISearchEngine port in Core is
   deliberately not introduced (M5 scope; if needed — as a separate decision).
   Two narrow helpers were added to ModuleReader: CreateQuery (parameterized
   read-only query) and Utf8 (strict decoding of a blob column).
3. **Normalization version — as in Rust.** The embedded index is used only when
   meta.norm_version == "2" (SearchQuery.NormVersion); otherwise — a scan answer instead of
   a stale index (xunit test Stale_norm_version_ignores_embedded_index).
4. **Glob (*, ? inside a word) takes the scan path**; FTS5 cannot express it; mirrors Rust
   search.rs. Therefore the glob row in the verification compares scan with scan — it pins
   fallback correctness, not FTS.
5. **ё/е and unicode61.** unicode61 does NOT fold ё→е. Parity holds because both
   the indexed norm and the query pass through the same Normalize.ForSearch — and this
   is proven: the queries «всё» and «все» produce identical hit sets (2,413 verses each,
   including the single verse in the module containing «всё») on both paths.
6. **Comparison is by set** of book chapter:verse. Order differs by design
   (FTS — bm25 rank, scan — canonical); this is reflected in the methodology.

## Correctness: hit-set FTS vs scan oracle

Reproduction command (native binary):

    dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64
    dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke \
        ftsverify <out>/russyn-fts.sb

Result — 12/12 MATCH, counters identical for every query:

| query | fts | scan | verdict |
|---|---|---|---|
| бог | 1629 | 1629 | MATCH |
| свет | 106 | 106 | MATCH |
| свет* (prefix) | 289 | 289 | MATCH |
| "в начале сотворил бог" (phrase) | 1 | 1 | MATCH |
| бог небо (AND) | 9 | 9 | MATCH |
| земл* | 2582 | 2582 | MATCH |
| св*т (glob → scan fallback) | 183 | 183 | MATCH |
| его | 5647 | 5647 | MATCH |
| всё | 2413 | 2413 | MATCH |
| все | 2413 | 2413 | MATCH |
| мои мой | 55 | 55 | MATCH |
| аааааанет (absent from text) | 0 | 0 | MATCH |

OR/NOT operators are not applicable: the SearchQuery grammar (like Rust parse_query) is
implicit AND, phrase, prefix, glob; noted in the brief as "if applicable".
Hebrew/Greek is absent from russyn — Russian only.

Sample output (fts свет, limit 3):

    GEN 1:3 …да будет [свет]. и стал [свет].
    ISA 30:26 и [свет] луны будет, как [свет] солнца, а…
    GEN 1:4 и увидел бог [свет], что он хорош, и…

## Speed (native AOT binary, linux-x64)

Command: ftsbench <module> <query> <N>; the module is opened once, unpacking and
indexing are NOT included in the measurement. limit=20 hits. 50 runs; cold — the first query
in the process (FTS parse + page-cache warmup), median/min/max over the rest.
Output in the ru locale — decimal comma.

| query | cold, ms | median, ms | min–max, ms |
|---|---|---|---|
| бог | 1,680 | 1,299 | 1,141–1,487 |
| свет | 0,815 | 0,277 | 0,249–0,450 |
| свет* | 1,146 | 0,513 | 0,448–0,803 |
| "в начале сотворил бог" | 0,640 | 0,220 | 0,210–0,293 |

Sub-millisecond warm latency of single queries; the interactive budget
(16 ms frame) is covered with a margin of roughly 30–70×.

## Tests

xunit (dotnet/tests/StudyBible.Tests/FtsSearchTests.cs); the synthetic mini-module
is built by the test itself through SQLite, including CREATE VIRTUAL TABLE fts:
- Match_and_snippet_over_embedded_fts — hit + [ ] markers in the snippet;
- Yo_folds_to_e_in_index_and_query — pins the ё/е parity (comment: unicode61
  distinguishes them; consistency comes only from the two-sided for_search);
- Prefix_phrase_and_and_queries_match_scan_oracle — cross-check against the oracle;
- Glob_falls_back_to_scan_and_matches — fallback;
- Stale_norm_version_ignores_embedded_index — stale index is ignored.

Total: dotnet test — **59/59 green** (54 previous + 5 FTS), 0 failed, 0 skipped.

## Build checks

- dotnet publish src/StudyBible.Smoke -c Release -r linux-x64: success,
  IL2xxx/IL3xxx warnings = 0, warnings grep = 0.
- NativeAOT binary: 12,366,296 bytes.
- All verification and benchmarks above come from this native binary, not dotnet run.
- The publish overlapped in time with the M6 lane (flagged in the brief) — obj/bin
  are per-project, no conflicts arose.

## Incident

A half-finished FtsSearch.cs broke the shared build for a few minutes (CreateQuery/Utf8
were not yet in ModuleReader) and blocked the M6 lane's publish — fixed in the same
pass; M6 was notified via link, apologies conveyed. Lesson: land the helpers in
ModuleReader BEFORE the consumer file.

## Zone boundaries

Touched only: dotnet/src/StudyBible.Data/{FtsSearch.cs, ModuleReader.cs},
dotnet/src/StudyBible.Smoke/{Program.cs, FtsIndexTool.cs, FtsVerify.cs},
dotnet/tests/StudyBible.Tests/FtsSearchTests.cs, this document. slnx, UI.AwAUI,
Headless, Core — untouched. No NuGet packages added. Production modules not
modified (git status clean on assets/).

## Actual time

About 25 minutes (≈09:40–10:05 MSK), including the shared-build incident.
