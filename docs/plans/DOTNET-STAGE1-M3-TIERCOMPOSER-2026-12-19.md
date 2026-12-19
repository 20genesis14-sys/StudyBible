# Stage 1 — M3: TierComposer port + AwAUI shaper adapter (2026-12-19)

Lane: worktree mito-net-core-962ee36489, branch mito/net-core. Continuation of
DOTNET-STAGE1-M1-M2-CORE-PORT-2026-12-19.md. Owner-facing report; no external publishing.

## What landed

- **ITextShaper in StudyBible.Core** — the shaping boundary of shape.rs as an interface
  (the shaper itself is NOT ported; it lives in AwAUI.Text). Contract: all glyph values in
  font units (upem), y-axis UP (harfrust convention), so harfrust golden fixtures compare
  directly. Font ids are owned by the adapter.
- **TierComposer in StudyBible.App.Interlinear** — port of model.rs + layout.rs:
  - UsfmParser: the \zaln USFM parser (nested \zaln-s merge into the outermost anchor unit,
    lone punctuation glues to the previous translation token, orphan-original clusters).
    Pure function string -> UsfmBook, zero IO.
  - TierComposer.LayoutChapter / HitTest: two-tier layout (translation flow + interlinear
    under anchor words), whole-word line breaking, verse-number boxes with stack_id = uint.MaxValue,
    deterministic in (book, config) behind ITextShaper. readonly record struct WordBox/LayoutConfig.
- **AwAuiTextShaper in StudyBible.UI.AwAUI** — thin adapter over AwAUI 0.2.26 (NuGet,
  net11.0 assets confirmed). NFC-normalizes input with AwAUI's own
  UnicodeNormalization.ComposeNfc (pure C#, InvariantGlobalization-safe — NOT string.Normalize),
  shapes at size = upem (font units, integer-exact), flips y advances/offsets to the harfrust
  y-up contract, caches by (fontId, text) like the Rust Shaper.
- Architecture boundaries hold: Core/App/Data never reference AwAUI.* — the NetArchTest
  architecture laws from M1 all pass with the adapter in the solution.

## Contract gate — all three fixtures at 100%

| fixture | result | digits |
|---|---|---|
| gen-1-1.txt (Hebrew, niqqud+te'amim) | PASS 100% | 7/7 words, 62/62 glyphs exact (gid, xa, ya, xo, yo) |
| jhn-1-1.txt (polytonic Greek) | PASS 100% | 17/17 words, 51/51 glyphs exact |
| ruth-ch1-layout.txt (chapter geometry + word selection) | PASS 100% | **877/877 lines exact** — every line identical in text AND geometry (x, y, width to 2 decimals); word selection matches 877/877 (line count identical, zero word substitutions, zero geometry drift) |

Determinism oracle from the crate also ported: two layout runs produce byte-identical
snapshots. hit_test/stack_id pairing test ported 1:1 (verse numbers never hit-test,
paired tiers share stack_id, slop semantics). Shaper cache oracle: hits>=7, misses=10
on the John fixture (same as shape.rs).

### Root cause of the one hard failure (fixed, not worked around)

First run: 873/877 exact, one stack pair drifted by 5.2 px ("куда"/"אֶל־אֲשֶׁר" cluster).
Isolated probe against the real harfrust (cargo example in the crate): the tier composer
joins surplus original words with U+2009 THIN SPACE, which is absent from the Noto Serif
Hebrew cmap. harfbuzz synthesizes the advance of a missing space separator from Unicode
em ratios — U+2009 = upem/5 = 200 font units — while AwAUI substitutes a wider fallback
(630). Fix in the adapter, not the test: for space separators U+2000–U+200A missing from
the font cmap the adapter overrides the advance with the harfbuzz em-ratio rule
(AwAuiTextShaper.cs). After the fix: 877/877 exact. U+2009 appears ONLY as the cluster
separator (count in 08-RUT.usfm = 0), U+2060 in the fixtures is covered by the gen/jhn
gate and needs no correction.

## M1/M2 review findings — fixed in this lane

1. **Frag.Normalized astral collision** (Frag.cs): astral letters compared by high
   surrogate only — two different astral letters sharing a high surrogate compared equal.
   Fixed: normalized chars are Unicode scalar values (int) mirroring Rust char iteration.
   Regression test: U+10400 vs U+10428 (same high surrogate D801) must not match — added,
   green.
2. **U+0130 lowercase** (Normalize.cs): probed — .NET invariant casing leaves 'İ'
   unchanged while Rust char::to_lowercase expands to i + U+0307 (the only unconditional
   multi-char lowercase mapping in Unicode). Fixed with the explicit expansion, mirroring
   Rust including the unfiltered combining dot in output. Oracles did not cover this edge.
3. Cyrillic ParseError messages (Reference.cs) — cosmetic, intentionally left as-is.
   Recorded here per owner instruction.

## Deviations from the arch doc / Rust original (this milestone)

1. **Cache stats dropped from ChapterLayout**: the Rust struct carries cache_hits/misses
   serde diagnostics; the port keeps cache counters on the adapter (CacheHits/CacheMisses
   properties) since ITextShaper is the boundary. No production logic depends on them.
2. **Cluster glyph count differs between harfrust and AwAUI for Hebrew clusters** (combining
   mark attachment) — irrelevant to the contract: gen/jhn gates compare glyph-by-glyph and
   pass 100%, the ruth gate compares layout geometry only.
3. The U+2007/U+2008 em-ratio fallbacks are best-effort (unused in the pipeline — only
   U+2009 actually occurs, as the cluster separator introduced by the layout algorithm itself).
4. Smoke host now embeds the Hebrew font and shapes one word inside the NativeAOT binary,
   extending the publish proof over the AwAUI adapter path.

## Evidence

- dotnet test: 46/46 green (39 M1/M2 + 7 M3) in ~0.4 s.
- dotnet publish -c Release -r linux-x64 of StudyBible.Smoke: see lane report tail
  (zero IL warnings, binary runs, shape advance printed from inside the native binary).
- Wall clock M3 (port + adapter + gates + review fixes): started ~08:45 MSK, green ~09:15 MSK.
