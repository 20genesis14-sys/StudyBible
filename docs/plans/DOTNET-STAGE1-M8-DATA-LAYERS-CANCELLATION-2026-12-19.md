# Stage 1, milestone M8 — data layers, ChapterDataPipeline, stale-request cancellation

> **Date:** 2026-12-19
> **Status:** complete; all checks green.
> **Branch:** mito/net-core (worktree), no push/merge.

## Scope

Two real data layers over real modules from assets, ContributionRegistry +
ChapterDataPipeline in StudyBible.App (arch doc §5.3), a per-chapter needsData batch,
asynchronous loading with CancellationToken and proven cancellation of stale requests
under fast navigation.

## Layer selection (module content inspection)

Unpacked copies were inspected (in .empryo/tmp; production files not modified):

| module | kind | features | x-rows in spans | verdict |
|---|---|---|---|---|
| xrefs-consensus.sbz | layer | xrefs | **28,144** (block=0, keys book_id/chapter/verse) | chosen for layer.xrefs |
| xrefs-consensus-plus.sbz | layer | xrefs | 885 | supplement, not needed for M8 |
| eng-kjv2006.sbz | bible | — | 0 (but 6,959 f) | chosen for layer.compare (31 verses of GEN 1) |

xrefs-consensus additionally carries xrefs_meta (28,144 structural JSON targets with
relation types and votes) and xrefs_pack — for M8 the textual xref row of spans is used
(what Rust Module::xrefs reads); structural targets are the next UI step.

Layers: **layer.xrefs** (xrefs-consensus.sbz, shared xref-set per ADR 0023) and
**layer.compare** (eng-kjv2006.sbz, parallel text).

## Architecture (StudyBible.App, pure C#, 0 references to AwAUI)

- **Contributions.cs** — port of the semantics of lib/workspace/contributions.dart:
  ContributionKind, Contribution(Id, Kind, Requires, Order); the registry throws on
  duplicate id (ids are eternal, the SMAPI rule), ordering by (order, then id).
  The difference from the Flutter original is deliberate: there the registry is used in a single place
  and does NOT drive the layer pipeline (criticism in §2 of the arch doc); here the pipeline
  is genuinely built on it from Day 1, as §5.3 prescribes. No mirroring.
- **ChapterDataPipeline.cs** — IChapterLayer (typeId + declarative needsData),
  XrefsLayer ("xrefs"), CompareLayer ("compare-verses"), IChapterDataSource
  (one read per need = one query unit), ChapterData (payload by layer +
  QueryCount), the pipeline itself: 1) resolve active layers, unknown typeIds
  **soft-skipped** without exceptions; 2) collect the needsData of all layers into one batch
  (distinct need keys); 3) execution: exactly one read per need per chapter,
  ct checked between reads; 4) distribution of results to layers.
- **ChapterNavigationLoader** — navigation driver: every navigation cancels
  the previous CancellationTokenSource; a stale batch either dies mid-batch
  (Cancelled counter) or finishes late and its results are discarded
  without being written into state (Discarded counter). The Started/Completed/
  Cancelled/Discarded counters are public — the fact of cancellation is provable, not only the final state.
  Stale batch continuations execute in parallel on pool threads,
  so all counters are mutated through Interlocked.Increment and read through
  Volatile.Read — plain int++ lost increments (lost update, signature
  cancelled=1 instead of 2); found by the M8 review and fixed.
- **ModuleLayerDataSource** — binding to real modules: "xrefs" →
  ModuleReader.ReadXrefs (port of Rust Module::xrefs: spans kind='x', verse NOT NULL,
  ORDER BY block,seq — added in Data), "compare-verses" → ReadRawVerseTexts.
  SQLite reads are synchronous and fast (~ms) — executed on the thread pool,
  cancellation is cooperative between reads. perNeedDelay is only for the demo rig.

## Numbers

**Batch.** GEN 1 (31 verses): queries per chapter — **2** (xrefs + compare-verses),
i.e. one per layer regardless of verse count; a naive per-verse approach would
take 2×31=62 queries (31× saving). reads=2 confirmed by the counter in the source.
Content: 25 xref rows of GEN 1 (the first — 30 references: Heb 11:3; Acts 14:15; …),
31 verses of parallel text.

**Latency** (native binary, the whole layers command including unpacking and opening
both modules): **~10 ms** per run (0.01 s, 3 runs) — the batch itself is sub-millisecond.

**Cancellation** — native binary, real modules, layernav demo (perNeedDelay=40 ms —
the rig stretches the batch so fast navigation observably kills it; in production
there is no delay):

    layernav: started=3 completed=1 cancelled=2 discarded=0 final=GEN 3 reads=2

Reading: three navigations 1→2→3 in a row; one completed — chapter 3; both stale ones
cancelled; reads=2 — the stale batches were killed BEFORE the first SQL read
(they died inside the ct-aware wait), i.e. no stale request reached
the database. rc=0 only when final=GEN 3 and completed=1.

**Cancellation-test stability** (after the counter-race fix): the test itself run
in isolation 20 times in a row — **20/20 green**; full dotnet test — **3 consecutive
runs of 63/63, 0 failed**. Before the fix the reviewer reproduced 4 failures out of 12 with
the cancelled=1 signature — a lost increment (lost update).

## Tests (xunit, ChapterPipelineTests.cs — 4 new, 63/63 green total)

1. **Registry_rejects_duplicate_ids_and_orders_by_order_then_id** — eternal ids,
   deterministic ordering.
2. **Batch_loads_two_layers_with_one_query_per_need_and_soft_skips_unknown_typeids** —
   QueryCount=2, "layer.knowledge" is not registered and softly skipped.
3. **Fast_navigation_cancels_stale_batch_mid_read_and_commits_only_the_last_chapter** —
   the key cancellation test: slow source (60 ms per need, ct-aware), navigation 1→2→3,
   chapter 1 guaranteed INSIDE its first read at cancellation time. Proves the fact,
   not only the final state: InterruptedMidRead contains GEN 1 (the read interrupted by a thrown
   OperationCanceledException mid-delay), started=3/completed=1,
   cancelled+discarded≥2.
4. **ReadXrefs_reads_shared_xref_set_rows_in_block_seq_order** — synthetic
   module: block/seq ordering, NULL-verse and non-x rows filtered out, row order
   not sorted by verse (1,1,3 as in the stream).

## Build checks

- dotnet test: **63/63 green**, 0 failed, 0 skipped.
- dotnet publish src/StudyBible.Smoke -c Release -r linux-x64: success,
  IL2xxx/IL3xxx = **0**, warnings grep = 0. Binary 12,429,208 bytes.
- The layers/layernav demonstrations above are from the native binary, not dotnet run.

## Reproduction commands

    dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64
    bin=dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke
    $bin layers apps/studybible-flutter/assets/modules/xrefs-consensus.sbz \
                 apps/studybible-flutter/assets/modules/eng-kjv2006.sbz GEN 1
    $bin layernav <same modules> GEN 40   # 40 = per-need demo delay, ms

## Zone boundaries

Touched only: dotnet/src/StudyBible.App/{Contributions.cs, ChapterDataPipeline.cs,
ModuleLayerDataSource.cs}, dotnet/src/StudyBible.Data/ModuleReader.cs (+ReadXrefs),
dotnet/src/StudyBible.Smoke/Program.cs (+layers/layernav), dotnet/tests/…/
ChapterPipelineTests.cs, this document. Headless, UI.AwAUI, slnx, Core — untouched.
No NuGet packages added. Production modules not modified.

## Actual time

About 20 minutes (≈09:55–10:18 MSK).
