# Stage 1 pilot (.NET NativeAOT) — consolidated deviation log

> **Date:** 2026-12-20
> **Status:** closed log for Stage 1; collected from the "deviations/findings" sections of
> DOTNET-STAGE1-M1-M2/M3/M4/M5/M6/M7/M8 milestone documents.
> **Scope:** every deviation of the implementation from
> DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md and from the Rust/Dart originals,
> with where it is recorded and whether it is open or closed.

## Format

Each entry: **what** — **why** — **where recorded** — **status**.

## A. Deviations from the architecture document

1. **Solution format `.slnx` instead of `.sln`** — the .NET 11 SDK emits the new XML solution
   format; same role, one file, no functional difference.
   Recorded: M1-M2 doc, deviations §1. Status: **closed** (permanent, harmless).

2. **mmap_size=0 instead of Rust's 8 MiB** — mandated by the architecture document itself
   (§5.1: Android lmkd accounts mapped pages in PSS; the pilot must not import that memory behavior).
   Recorded: M4 doc, deviations §1. Status: **closed** (architectural rule).

3. **NFC normalization at the Data boundary** — Rust does not NFC-normalize in Module::chapter;
   .NET applies NormalizationForm.FormC to the decoded string after exact UTF-8 byte slicing.
   Deliberate semantic deviation per arch doc §5.1 row "NFD-деградация в AwAUI.Text" (row name quoted
   verbatim from the Russian original — "NFD degradation in AwAUI.Text"); proven irrelevant
   for current modules (0 NFD strings of 38,716 in russyn; 6,959 row-span fields of eng-kjv2006 clean).
   Permanent CI pin: `ModuleReaderTests.Composes_nfd_text_only_after_utf8_byte_slicing`.
   Recorded: M4 doc, "NFC decision at the Data boundary". Status: **closed** (with permanent test).

4. **No sqlite3_deserialize memory-image path** — Microsoft.Data.Sqlite does not expose it; the
   content-keyed disk cache (.sbcache, SHA-256/128 key, atomic rename) is the permanent equivalent;
   the memory-image path itself remains deliberately absent. The cache side closed in Stage 2
   step 1: LRU eviction with a 400 MiB budget, mtime touch/keep-set, stale .tmp. cleanup,
   rebuild-once of invalid entries and corrupt-input handling are implemented in ModuleCache.
   Recorded: M4 doc, deviations §2/§7; closure in DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md.
   Status: **closed** (2026-12-20, commit 381629f).

5. **ISearchEngine port deliberately not introduced** — M5 implemented FTS as a point static
   `FtsSearch` per its brief, although the architecture gives search a narrow port; FTS execution
   stays in Data either way. Recorded: M5 doc, decisions §2. Status: **open** (port introduction
   is a separate future decision).

6. **ContributionRegistry drives the pipeline from Day 1** — the Flutter original uses the registry
   in a single place and does not drive the layer pipeline (criticized in §2 of the arch doc); the .NET
   pilot builds ChapterDataPipeline on it as §5.3 prescribes — a deliberate upgrade, not a mirror.
   Recorded: M8 doc, architecture section. Status: **closed** (implemented as designed).

7. **Neural accentuation not ported** — owner decision, unchanged from the proposal: DictAccentor
   covers the dictionary path; the letter-level fallback is a pass-through; IAccentor is the future
   ONNX adapter seat. Recorded: M1-M2 doc, deviations §2. Status: **open** (ONNX adapter is post-pilot).

8. **AwAUI 0.2.27 bump rejected** — the package is not restorable (nuget.org flat container ends at
   0.2.26; upstream publish workflow failed); the pilot stays on 0.2.26.
   Recorded: M4 doc, "AwAUI 0.2.27 evaluation". Status: **open** (re-evaluate when a restorable
   0.2.27+ appears on nuget.org).

## B. Platform defects found and their resolutions

9. **PTSerif-Regular.ttf corrupt in the repo** — the asset is an HTML error page (starts with
   `<!DOCTYP`), not a sfnt; the headless pipeline embeds **Literata-Regular** instead (full Cyrillic
   coverage, upem 1000); Literata-Italic added in the M6 fix round for superscriptions.
   Recorded: M6 doc §4. Status: **closed for the pilot**; the corrupt PTSerif faces in
   `apps/studybible-flutter/assets/fonts/` remain **open** — flagged for a separate lane.

10. **SQLitePCLRaw glibc fallback on linux-bionic** — SQLitePCLRaw.lib.e_sqlite3 has no
    `linux-bionic-*` asset; NuGet RID fallback silently picks the glibc `linux-arm64` build
    (NEEDED `libc.so.6`, absent on Android). Fix: pin 3.53.3 under the bionic RID + MSBuild target
    `SwapSqliteNativeForBionic` copying the correct `android-arm64` native library after publish.
    Recorded: M7 doc §1; lives in `StudyBible.Headless.csproj`. Status: **closed** (cmp-verified).

11. **OpenSSL/libssl absent on Android** — "Cannot get required symbol a2d_ASN1_OBJECT" on first
    crypto use; the only consumer is SHA256 in ModuleCache during .sbz unpacking. Pilot workaround:
    a pre-unpacked `.sb` is pushed to the device, so crypto is never initialized.
    Resolved in Stage 2 step 1: **managed SHA-256 adopted** (Sha256Managed, pure FIPS 180-4 in
    managed code), the OpenSSL dependency removed from the hash path entirely — the NDK-libssl
    alternative recorded as rejected. Real .sbz modules open on PKJ110 through the production
    cache path (2026-12-20 evidence). One adjacent defect found in the same device run —
    non-writable .sbcache crashing with an unhandled IOException — is tracked in the step doc §4b,
    not in this item. Recorded: M7 doc §2 and open questions; closure in
    DOTNET-STAGE2-STEP1-SBZ-CACHE-2026-12-19.md. Status: **closed** (2026-12-20, commit 381629f).

12. **ICU on bionic-arm64** — probed directly: `string.Normalize` actively transforms NFD input on
    device through the system ICU; no managed NFC crutch needed. Collation/culture remain invariant —
    sufficient for the pilot. Recorded: M7 doc §3. Status: **closed for the pilot**; culture/collation
    **open** for production.

13. **U+2009 THIN SPACE missing from the Hebrew font cmap** — harfbuzz synthesizes missing space-separator
    advances from Unicode em ratios (U+2009 = upem/5 = 200 units) while AwAUI substituted a wider fallback
    (630); root-caused with an isolated harfrust probe and fixed in the adapter (em-ratio override for
    U+2000–U+200A), not in the test. Recorded: M3 doc, "Root cause of the one hard failure".
    Status: **closed** (877/877 golden).

## C. Port-level decisions differing from the Rust/Dart originals

14. **Display tokens are whitespace-split with punctuation attached** — `TextTools.Words` (w1) strips
    edge punctuation because it is a markup-addressing tokenization; using it for display ate commas in
    the first render. Fixed in ReadingLayouter; guarded by the in-binary reconstruction self-check.
    Recorded: M6 doc §4. Status: **closed**.

15. **Superscript verse numbers as positioned small digits** — the Flutter version uses FontVariation
    font settings, a mechanism unavailable in the headless render; the pilot renders numbers at 0.72×
    (15.8/22) in bronze (#8a6d3b) with measured pixel-level proof (bottom-offset 6px, num-ink 11px vs
    word-ink 15px) and superscript assertions wired into the binary as regression tripwires.
    Recorded: M6 doc §9, ADR 0015 note. Status: **closed** (numbers documented as the rationale).

16. **SearchQuery lives in Core** although the Rust operator original sits in studybible-store —
    the parsing/glob/scan logic is pure domain logic with zero IO; FTS5 execution stays in Data.
    Recorded: M1-M2 doc, deviations §3. Status: **closed**.

17. **Frag ranges explicitly typed** (Utf16Range/Utf8Range + TextEncodingBridge) where Rust returned
    raw byte tuples. Recorded: M1-M2 doc, deviations §6. Status: **closed**.

18. **Test assembly is not AOT-clean by design** — xunit/NetArchTest use reflection; AOT enforcement
    applies to product assemblies and hosts only. Recorded: M1-M2 doc, deviations §7. Status: **closed**.

19. **Two reference parsers coexist** (strict ReferenceParse + lenient InlineRefs), mirroring the
    original split. Recorded: M1-M2 doc, deviations §4. Status: **closed**.

20. **PronounceDict.Merged takes TSV content, not a path** — Core does no IO. Recorded: M1-M2 doc,
    deviations §5. Status: **closed**.

21. **Cache stats moved from ChapterLayout to the adapter** — ITextShaper is the boundary; no
    production logic depends on them. Recorded: M3 doc, deviations §1. Status: **closed**.

22. **CanonicalDump is oracle infrastructure**, not a public format; meta keys ordered by unsigned
    UTF-8 bytes (SQLite BINARY collation), pinned on the divergent U+E000/U+10000 pair.
    Recorded: M4 doc, deviations §6. Status: **closed**.

23. **Brotli supported, xz reserved/unsupported** in the sbz reader — mirrors the Rust reader.
    Recorded: M4 doc, deviations §3. Status: **closed**.

## D. Cross-lane incidents and fixes (recorded for the factory log)

24. **M5 shared-build incident** — a half-finished FtsSearch.cs broke the shared build for a few
    minutes and blocked the M6 lane publish; fixed in the same pass. Lesson recorded: land helpers in
    ModuleReader before the consumer file. Recorded: M5 doc, "Incident". Status: **closed**.

25. **M8 cancellation counter race** — plain int++ lost increments under parallel continuations
    (signature cancelled=1 instead of 2; reviewer reproduced 4/12 failures). Fixed with
    Interlocked.Increment/Volatile.Read; proof: 20/20 isolated runs, 3×63/63 full-suite runs.
    Recorded: M8 doc + commit c5a34f4. Status: **closed**.

26. **zsh word-splitting harness artifact** — an early native-binary "crash" (exit 134) was wrong
    argument passing in the zsh harness, not a binary defect. Recorded: M6 doc §4. Status: **closed**.

## E. Factual corrections made during review rounds (not silent)

27. **M4 port provenance** — IModuleReader is a new narrow port introduced by M4, not a pre-existing
    skeleton file; git-truthed against parent commit 84877da and the Empryo checkpoint ref.
    Recorded: M4 doc + fix commit 6035994. Status: **closed**.

28. **M6 raster blindness finding accepted** — the reviewer's finding 2/5 was correct: ink coverage
    does not distinguish pre/post-fix renders (8.35 %/6.95 %/8.36 % all above threshold); the check was
    demoted to tripwire and the pixel-level superscript assertion became the discriminator.
    Recorded: M6 doc §9. Status: **closed**.

## Open items carried to Stage 2

- ISearchEngine port decision (item 5).
- ONNX neural accentuation adapter (item 7).
- AwAUI 0.2.27+ re-evaluation (item 8).
- Corrupt PTSerif font assets in the Flutter app (item 9).
- ICU culture/collation beyond invariant (item 12).
