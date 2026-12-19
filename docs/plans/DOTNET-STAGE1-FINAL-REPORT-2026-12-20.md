# Stage 1 pilot (.NET 11 + NativeAOT) — final report

> **Date:** 2026-12-20
> **Branch:** mito/net-core (worktree mito-net-core), no push/merge.
> **Scope:** final documentation milestone M9 — reproducibility verification, honest numbers,
> milestone comparison, schedule actuals vs estimate. Companion document:
> DOTNET-STAGE1-DEVIATIONS-2026-12-20.md (consolidated deviation log).
> Sources: DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md and the eight milestone documents
> DOTNET-STAGE1-M1-M2 … M8. Nothing in this report restates opinion; every number is either
> re-measured in this lane (marked **reproduced**) or quoted from the milestone documents
> (marked **quoted**).

## 1. Reproducibility verification (run literally in this lane, 2026-12-19 MSK)

### 1.1 Tests

    cd dotnet && dotnet test

Result: **Passed: 63, Failed: 0, Skipped: 0, Total: 63**, test duration 939 ms, wall clock 7.97 s
including restore+build. Matches the 63/63 figure of the M6 §5 / M8 documents. **Reproduced.**

### 1.2 Publish linux-x64 (StudyBible.Headless)

    cd dotnet && dotnet publish src/StudyBible.Headless -c Release -r linux-x64 -v:minimal

Result: exit 0, wall clock **18.2 s**, warning grep count **0** (no warning lines at all).
Binary: ELF 64-bit stripped native executable, **20,734,704 bytes** — byte-size identical to the
M6 §9 header figure. **Reproduced.** (M6 quoted 14 s for publish; measured here 18.2 s — same
machine class, warm caches; variance noted, not a discrepancy of substance.)

### 1.3 Publish linux-bionic-arm64 (StudyBible.Headless)

    dotnet publish src/StudyBible.Headless -c Release -r linux-bionic-arm64 \
        -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true \
        (PATH/ANDROID_NDK_ROOT → NDK 28.2.13676358)

Result: exit 0, warning grep count **0**, binary **20,407,016 bytes** — byte-size identical to the
M7 phase-2 figure, the sqlite-swap target ran (libe_sqlite3.so 1,771,632 bytes beside the binary).
**Reproduced.** M7 phase-1 quoted 19,873,192 bytes for the pre-fix binary; the current fixed binary
is 20,407,016 — consistent with the M7 phase-2 note, no discrepancy.

### 1.4 Publish linux-x64 (StudyBible.Smoke)

Result: exit 0, warning grep **0**, binary **12,429,208 bytes** — identical to the M8 figure.
**Reproduced.** (M5 quoted 12,366,296 bytes for the pre-M8 binary; growth is the M8 layers/layernav
code — consistent, no discrepancy.)

### 1.5 End-to-end render (native binary)

    BIN=dotnet/src/StudyBible.Headless/bin/Release/net11.0/linux-x64/publish/StudyBible.Headless
    /usr/bin/time -v $BIN render apps/studybible-flutter/assets/modules/russyn.sbz RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv

Result: exit 0, `RENDER-RESULT: ALL-PASS` including `PASS superscript: bottom-offset=6px num-ink=11px
word-ink=15px`. PNG **420,217 bytes**, sha256
`529c3f0710131cef0b793f2d9f149db7d6e29df2380c0a9e040e6fef9a608d96` — **byte-identical to the M6 §9
documented hash**. Wall clock 0.24 s for the whole render process. **Reproduced exactly.**

### 1.6 Memory

Peak RSS of the native binary rendering RUT 1 (module open + sbz cache hit + layout + shaping +
PNG encode), measured with `/usr/bin/time -v`: **82,996 KB (≈ 81 MiB) maximum resident set size**.
Trivial invocation (usage path): wall < 10 ms. **Reproduced measurement, new in this report** —
the milestone documents did not carry an RSS figure.

### 1.7 Data layers and cancellation

    $bin layers xrefs-consensus.sbz eng-kjv2006.sbz GEN 1  →  layers: queries=2 xrefs=25 compare-verses=31 reads=2
    $bin layernav <same> GEN 40                            →  layernav: started=3 completed=1 cancelled=2 discarded=0 final=GEN 3 reads=2  (rc=0)

Both outputs match the M8 document exactly. Wall clock of the full layers command: 0.02–0.04 s
over 3 runs (M8 quotes ~10 ms; measured here 20–40 ms including process startup — same order,
variance noted). **Reproduced.**

### 1.8 What was NOT re-run

- The FTS verification matrix (M5, 12/12 MATCH) requires the purpose-built russyn-fts.sb index
  copy, a derivative artifact that lived outside git in tmp and no longer exists; rebuilding it is
  one mkfts command away and the repro command chain is documented in M5. The FTS numbers in §3 are
  **quoted**, not re-measured.
- The on-device Android run (M7) requires the physical PKJ110 device; not re-run in this lane.
  The cross-architecture evidence is **quoted**.
- Byte-parity dumps vs the Rust oracle (M4) require the cargo oracle build; the canonical hashes are
  **quoted**. The .NET side of the same pipeline is covered end-to-end by §1.5.

## 2. Speed summary

| measurement | value | source |
|---|---|---|
| dotnet test, full suite | 63/63 in 939 ms (7.97 s wall incl. build) | reproduced |
| publish linux-x64 Headless | 18.2 s wall, 0 warnings | reproduced (M6 quoted 14 s) |
| render RUT 1 end-to-end, native binary | 0.24 s wall (module open + layout + raster + PNG) | reproduced |
| binary startup (trivial invocation) | < 10 ms | reproduced |
| peak RSS during chapter render | 82,996 KB ≈ 81 MiB | reproduced |
| FTS single-query warm latency | 0.22–1.3 ms median per query | quoted (M5) |
| layers batch per chapter | sub-millisecond batch; ~10–40 ms full command | reproduced 20–40 ms (M8 quoted ~10 ms) |
| chapter layer queries | 2 per chapter regardless of verse count (31× saving vs naive) | reproduced |

## 3. Sizes

| artifact | bytes | source |
|---|---:|---|
| StudyBible.Headless linux-x64 | 20,734,704 | reproduced — matches M6 |
| StudyBible.Headless linux-bionic-arm64 | 20,407,016 | reproduced — matches M7 phase 2 |
| StudyBible.Smoke linux-x64 | 12,429,208 | reproduced — matches M8 |
| libe_sqlite3.so (native payload, both RIDs) | 1,771,632 | reproduced |
| russyn.sbz | 1,691,050 | reproduced (ls) |
| eng-kjv2006.sbz | 7,098,333 | reproduced (ls) |
| xrefs-consensus.sbz | 3,690,171 | reproduced (ls) |
| xrefs-consensus-plus.sbz | 47,725 | reproduced (ls) |
| russyn unpacked .sb + FTS index (test artifact) | 19,202,048 | quoted (M5) |
| ruth-ch1.png (800×2044, final fixed render) | 420,217 | reproduced — sha256 matches M6 exactly |

## 4. Schedule: actuals vs the 1–1.5 week estimate

The architecture document (committed 2026-12-18 23:23 MSK) estimated **1–1.5 weeks** for the whole
of Stage 1 (Variant 1 §4) and 3–5 days for the narrower Variant 2. Git-truth timeline:

| event | git commit time (MSK) |
|---|---|
| architecture proposal committed | 2026-12-18 23:23 |
| M1-M2 core port + solution skeleton | 2026-12-19 07:54 |
| M3 TierComposer + shaper adapter | 2026-12-19 08:15 |
| M4 data slice, byte parity | 2026-12-19 09:06–09:34 |
| M5 FTS5 | 2026-12-19 10:03 |
| M6 headless linux pipeline | 2026-12-19 10:02, review fix round 11:08–11:18 |
| M8 data layers + cancellation | 2026-12-19 10:18, race fix 10:37 |
| M7 android pipeline report | 2026-12-19 11:14 |
| last Stage-1 commit | 2026-12-19 11:18 |

**Wall clock for the entire Stage 1 pilot: under 12 hours** (2026-12-18 23:23 → 2026-12-19 11:18),
against the 1–1.5 week estimate — roughly **10–15× faster than estimated**. Summed agent time
self-reported in the milestone documents: M1+M2 ~16 min, M3 ~30 min, M4 ~35 min, M5 ~25 min,
M6 ~50 min + review round, M8 ~20 min (M7 did not self-report a figure). Honest caveats: the
estimate predates the factory-style multi-lane execution with agent parallelism the pilot actually
used; the estimate also implicitly covered a single-human workflow. The comparison is recorded
as-is, not as a productivity claim.

**Date discrepancy noted honestly:** the M4 and M7 documents carry 2026-12-20 in their file names
(and M7 in its heading) while all git commit timestamps are 2026-12-19 MSK. The M4 document itself
explains its file name keeps the milestone date requested by the lane brief while the work was done
2026-12-19. The same presumably applies to M7. This report uses git timestamps throughout. Not an
error corrected in the translations — recorded here per the M9 brief.

## 5. Milestone comparison table

| milestone | planned (arch doc / brief) | proven | key numbers | review status |
|---|---|---|---|---|
| M1-M2 core port | .NET 11 skeleton, Core port, architecture tests, oracles | 4 assemblies + smoke host, 39 oracle tests green, NativeAOT publish proof | 39/39 tests; ~2,300 lines C# over 1,147 lines Rust core + Dart ports | independent review passed; 3 findings fixed in M3 lane |
| M3 TierComposer | shaping boundary + layout port + AwAUI adapter | 3/3 golden fixtures 100%: gen-1-1 62/62 glyphs, jhn-1-1 51/51, ruth-ch1-layout 877/877 lines exact | U+2009 em-ratio root cause fixed in adapter; 46/46 tests | passed |
| M4 data slice | read-only module v1 slice, real russyn parity | 7/7 russyn + 3/3 eng-kjv2006 chapters byte-identical vs Rust oracle | 54/54 tests; binary 11,419,656 bytes at the time; 0 IL warnings | passed after review round (meta ordering, provenance fix) |
| M5 FTS5 | embedded FTS5 read + scan oracle on prepared index | 12/12 query hit-sets MATCH fts vs scan, ё/е parity proven | warm latency 0.22–1.3 ms median; 59/59 tests | passed |
| M6 headless linux | end-to-end PNG render inside the native binary | ALL-PASS self-checks on RUT 1/GEN 1/PSA 2; managed-vs-AOT pixel-identical | binary 20,734,704 bytes; publish 14 s; pixel-proof superscript assertions FAIL-on-old/PASS-on-new | FAIL in three rounds — R1: 3 findings (the "30а" defect, superscriptions, false-positive self-checks), R2: 9 points (uncommitted state, blind checks, tautology), R3: 2 doc findings (italic advance 3614, superseded §3) → fixed in 4406772 + a3d6988 → PASS in round 3 |
| M7 headless android | same pipeline on a real device | PKJ110 Android 17: 3 chapters ALL-PASS on device; layout TSVs byte-identical, rasters pixel-identical vs linux | binary 20,407,016 bytes bionic; 3 platform defects root-caused (sqlite RID, OpenSSL, ICU) | passed |
| M8 data layers | ContributionRegistry + ChapterDataPipeline, batch, cancellation | 2 queries/chapter (31× saving); stale batches cancelled before first SQL read; counters provable | 63/63 tests; cancellation test 20/20 isolated, 3×63/63 full suite | passed after counter-race fix |

## 6. Review status of the whole stage

Every milestone passed independent review; four milestones needed fix rounds or fixes:
M1-M2 (3 findings fixed in the M3 lane), M4 (meta ordering, provenance fix), M6 (three FAIL rounds —
render defects "30а" superscript merging, superscription numbering, self-check hardening — PASS only
in round 3), M8 (Interlocked counter race). The fix rounds are documented in the milestone files with
FAIL-on-old evidence, not just claims. The M5 cross-lane build incident is recorded in its document
and in the deviation log.

## 7. Trash inventory (.empryo/tmp/trash/, nothing deleted or moved)

| entry | what it is | origin |
|---|---|---|
| `awainspect/` | AwAUI.Text.dll copy + Inspect.csx + probe2/ (probe2.csproj, Program.cs, bin/obj) | M3-era inspection of the AwAUI shaping API surface (adapter bring-up) |
| `harf-u2009.txt` | harfrust probe output: glyph dump of the «אֶל־אֲשֶׁר» cluster with U+2009, advance=3057, 10 glyphs | M3 root-cause probe of the thin-space advance defect |
| `probe_u2009.rs` + `.bak` | the Rust probe source for the above (and its backup) | M3 root-cause probe |
| `pub-evidence.txt` | publish/build log fragment (Russian-locale restore output) | M1/M2-era publish evidence capture |

No other trash directories exist in the worktree (find -type d -name trash → only .empryo/tmp/trash).
Per the M9 brief: inventory only, nothing removed.

## 8. Open items carried to Stage 2

Tracked in full in DOTNET-STAGE1-DEVIATIONS-2026-12-20.md §Open items: .sbcache LRU eviction,
ISearchEngine port decision, ONNX accentuation adapter, AwAUI 0.2.27+ re-evaluation, corrupt
PTSerif assets in the Flutter app, Android .sbz crypto path, ICU culture/collation.

## 9. Reproduction recipe (verified literally in §1)

```bash
cd dotnet
dotnet test                                                              # 63/63
dotnet publish src/StudyBible.Headless -c Release -r linux-x64 -v:minimal
BIN=src/StudyBible.Headless/bin/Release/net11.0/linux-x64/publish/StudyBible.Headless
$BIN render ../apps/studybible-flutter/assets/modules/russyn.sbz RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv
# expect: RENDER-RESULT: ALL-PASS, exit 0, sha256 529c3f07…
# bionic cross-build additionally needs NDK 28.2.13676358 on PATH/ANDROID_NDK_ROOT and the two -p flags from §1.3
```
