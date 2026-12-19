# Stage 1 / M6: End-to-end linux-x64 NativeAOT headless pipeline — real chapter from russyn.sbz rendered to PNG inside the published binary

> **Date:** 2026-12-19
> **Status:** complete — all verification layers pass, 0 IL-warnings, PNGs rendered by the stripped native ELF (never by `dotnet run` / LSP / preview server).
> **Scope:** new host `dotnet/src/StudyBible.Headless/` (owns this document), no changes to Core/Data/App/test lanes.

---

## 1. What was built

```
StudyBible.Headless render <module.sbz> <book> <chapter> <out.png> [--width N] [--layout out.tsv]
```

Pipeline, everything inside the same published NativeAOT process:

1. **Data boundary (M4):** `ModuleReader.Open` stream-unpacks `russyn.sbz` through the content-keyed `.sbcache` and reassembles the chapter (`Chapter` domain model, schema v1, defensive SQLite).
2. **Layout:** `ReadingLayouter` — reading-flow text layout, whole-word line breaking, every verse starts a new line, the same breaking contract as `TierComposer` (M3) minus the interlinear tier (russyn carries no original-language alignment — a translation-only module, so there is nothing interlinear to compose). Token widths come from `ITextShaper` at size = upem scaled to render size, exactly `TierComposer.ShapeWord` math. Display tokens are whitespace-split **with punctuation attached** (unlike `TextTools.Words` w1, which strips edge punctuation for markup-layer addressing — using w1 for display would eat commas, verified visually on the first render).
3. **Render:** `AwAUI.Headless` (`HeadlessPlatform` + `SoftwareRenderBackend` + `DefaultTextEngine` + `PngCodec`) — the proven recipe of the headless probe, embedded `Literata-Regular.ttf` (family “Literata”), one absolutely-wrapped line per layout line in a padded column.
4. **Self-verification inside the binary** (non-zero exit on any failure):
   - glyph coverage: every Cyrillic word shapes to non-zero glyphs;
   - reconstruction: display tokens of every verse, joined in layout order with single spaces, reproduce `Chapter.VerseTexts` exactly;
   - geometry: no same-line overlap, monotone x, everything inside content width;
   - raster: PNG size far above the blank-frame floor.

## 2. Chain of proof (why the PNG content is trustworthy)

| Layer | Proven by | Evidence |
|---|---|---|
| Input text = Rust reference | **M4** | byte-exact canonical dump vs the native Rust binary, 7/7 + 3/3 chapters |
| Shaping widths = harfrust | **M3** | 877/877 golden glyphs through the same `AwAuiTextShaper`; ruth-ch1-layout geometry+word-selection golden in `TierComposerTests` |
| Layout breaking contract | **M6 here** | same whole-word/verse-newline contract as TierComposer; geometry invariants self-checked in-binary (0 overlaps, 0 out-of-bounds) |
| Render correctness | **M6 here** | pixel comparison below |
| End-to-end integration | **M6 here** | reconstruction check: layout tokens == verse text exactly, 22/22 verses RUT 1, 31/31 verses GEN 1 |

The M3 golden `ruth-ch1-layout.txt` is an interlinear USFM fixture — it does not apply 1:1 to the russyn reading flow (no alignment tiers), so it is inherited through the shaper and breaking contract rather than re-compared digit-for-digit; the pixel/geometry evidence below is the M6-level oracle.

## 3. Measured evidence — SUPERSEDED (phase-1, pre-fix artifacts)

**This section is historical.** It describes the pre-fix phase-1 render (before the §9 fix round):
numbers, hashes and sizes below no longer match the artifacts on disk. The current evidence is in
§9 (phase 2). Current key facts: binary `StudyBible.Headless` **20 734 704 bytes** (linux-x64
publish of commit `4406772`); RUT 1 `ruth-ch1.png` 800×2044, 420 217 bytes, sha256
`529c3f0710131cef0b793f2d9f149db7d6e29df2380c0a9e040e6fef9a608d96`; GEN 1 `gen-ch1.png`
800×2374, 484 860 bytes, sha256 `31431be51a69d0ede5574714947a9475a49d3629964ad18acef488ef12e1eb6c`;
PSA 2 `psa-ch2.png` sha256 `5e53ba299b7db7be78123f46ad13dbccc1ab23d0cf61737361780e49afc10c43`.

---

Publish: `dotnet publish src/StudyBible.Headless -c Release -r linux-x64` — **14 s**, log at `.empryo/tmp/stage1-shared/m6/publish-log.txt`.
IL/NETSDK warnings: **0** (grep of the publish log; zero warning lines at all).
Binary: `bin/Release/net11.0/linux-x64/publish/StudyBible.Headless` — ELF 64-bit stripped native executable, **20 197 360 bytes** (19.3 MiB; + `libe_sqlite3.so` 1.5 MB beside it, standard Microsoft.Data.Sqlite native payload). Font embedded as a resource — self-contained.

| artifact | facts | sha256 |
|---|---|---|
| `ruth-ch1.png` | 800×2077 px, 435 625 bytes, exit 0, render run 309 ms | `1a44175feeef1ccf715497d4e7230999249f58ad34a81ff98b79cd66e68a1312` |
| `gen-ch1.png` | 800×2374 px, 502 412 bytes, exit 0, render run 371 ms | `efe24add1966b6bf8293183aa464b0153c7fde4f497497fc74bf5dd3924fd732` |

All artifacts live **outside git** in `.empryo/tmp/stage1-shared/m6/` (PNG full chapters are derivatives of the russyn module text — external texts are never committed; per the milestone rules only hashes/sizes/paths are fixed here):
`ruth-ch1.png`, `gen-ch1.png`, `ruth-ch1-layout.tsv` (550 words + verse numbers, 61 lines), `gen-ch1-layout.tsv` (668, 70 lines), `*-runlog.txt`, `publish-log.txt`, `dotnet-test-log.txt`.

In-binary self-checks, both chapters: `PASS glyphs / PASS reconstruct (0 mismatches) / PASS geometry / PASS raster` → `RENDER-RESULT: ALL-PASS`.

**Managed-vs-AOT pixel parity:** the same render executed once managed (`dotnet run`, debugging scaffold only) and once from the native binary: PNGs differ in compressed bytes but the decoded rasters are **pixel-identical — 0 differing pixels of 1 661 600** (PIL `ImageChops`). Layout TSVs are byte-identical. This reproduces the probe's parity result on the real pipeline.

**Content correctness:** visual inspection of both PNGs — RUT 1 opens “В те дни, когда управляли судьи, случился голод на земле. И пошел один человек из Вифлеема Иудейского…” and GEN 1 “В начале сотворил Бог небо и землю. Земля же была безвидна и пуста…” — the canonical Synodal text with punctuation, verse numbers at every verse start, correct Cyrillic shaping throughout.

## 4. Decisions and deviations

- **Font switch: PT Serif → Literata.** `apps/studybible-flutter/assets/fonts/PTSerif-Regular.ttf` is **corrupt in the repo** — it is an HTML error page (starts with `<!DOCTYP`, not a sfnt header; same likely for the other PTSerif faces — worth a separate lane's attention). Literata-Regular covers all 66 Cyrillic letters, upem 1000.
- **Display tokens keep punctuation.** First render used `TextTools.Words` (w1) and silently stripped commas — w1 is a markup-addressing tokenization, not a display one. Fixed by whitespace tokenization in the layouter; the reconstruction self-check guards it.
- **No interlinear tier in M6** (as scoped): russyn has no alignment; the pilot proves the reading flow. TierComposer interlinear remains proven by M3 goldens for when an aligned module is wired.
- **line-height/space fidelity:** lines are pre-wrapped by measurement and rendered as one `Text` node per line; raster and measurement share the same shaper, so no double-wrap can occur.
- **zsh gotcha:** `set --` does not word-split in zsh — an early “crash” (exit 134) of the native binary was a harness artifact of wrong argument passing, not a binary defect; direct invocations exit 0.

## 5. Control test run

`dotnet test -c Release` (test lane owned by M5, control only): **63/63 passed, 0 failed** — re-run from HEAD after commit `4406772` (2026-12-19; the original 54/54 referred to the test suite composition as of M6).

## 6. Reproduce

```bash
cd dotnet
dotnet publish src/StudyBible.Headless -c Release -r linux-x64 -v:minimal
BIN=src/StudyBible.Headless/bin/Release/net11.0/linux-x64/publish/StudyBible.Headless
$BIN render ../apps/studybible-flutter/assets/modules/russyn.sbz RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv
$BIN render ../apps/studybible-flutter/assets/modules/russyn.sbz GEN 1 gen-ch1.png --layout gen-ch1-layout.tsv
```

Expected: `RENDER-RESULT: ALL-PASS`, exit 0, sha256 as in §3 **(the current post-fix values in the superseded-note header, not the historical table)** — ruth `529c3f07…`, gen `31431be5…`. The pixel-level superscript assertion (`PASS superscript: bottom-offset=6px num-ink=11px`) must appear in every runlog.

## 7. Time spent

~50 minutes wall, most of it reading the M3/M4/probe docs and one debugging round (font corruption + punctuation tokenization). Publish itself is 14 s.

## 8. Trash

Nothing deleted; no files moved to trash.

## 9. Fix round after review FAIL (2026-12-20, phase 2)

**Everything below is in HEAD**: commit `4406772` `fix(headless): M6 review round — superscript verse
numbers, unnumbered italic superscriptions, hardened self-checks` (3 files: Program.cs,
ReadingLayouter.cs, csproj). Reproduction from a clean archive: `git archive HEAD` →
`.empryo/tmp/repro-m6-head-archive/` → `dotnet publish -c Release -r linux-x64` (exit 0) →
all three chapters `RENDER-RESULT: ALL-PASS` (run #2 of 2026-12-19; the table below carries its numbers).

Answer to the second review round (9 findings), honestly:

- findings 2/5 (raster blindness): **the reviewer is right** — ink coverage does NOT distinguish old and new
  (pre-fix PNGs: 8.35 %/6.95 %/8.36 % — all above the threshold). It is kept as a tripwire
  against an empty/broken raster, but the defect discriminator is the **new pixel-level
  superscript check** (below) — it measures the raster in the region of the number/first word.
- finding 4 (the 0.72× tautology): removed from the checks; instead the TSV carries a `size` column
  (the real displayed font size of the token), and the superscript check measures pixels, not constants.
- finding 7 (italic): the `italic-font` check was added — the embedded font is valid (sfnt magic)
  and genuinely used during shaping: the advance of the same word in regular vs italic
  differs (3859 vs 3614) — proving both registration and effect on output.
- finding 8 (documents): §5 re-run from HEAD — `dotnet test -c Release`: **63/63 passed**
  (2026-12-19; the previously stated 54/54 referred to the moment of M6 and is no longer cited as
  current). All §9 numbers are reproducible from commit `4406772`.
- finding about ADR 0015: the ADR fixes the style (superscript, bronze) but not the numbers. Measured
  result: the number is 0.72× of body size (15.8/22), the upward baseline shift gives bottom-offset 6px and
  digit-ink height 11px vs 15px for the word — visually reads as a typographic
  superscript (confirmed by reading the PNG). The Flutter version uses FontVariation
  font settings — a different mechanism, unavailable in the headless render; our numbers are fixed here as
  the rationale.

Review FAIL findings and their resolution:

- **The "30а" defect (defect label kept in Russian as an artifact name) — root cause found and fixed.** GEN 1:30 begins with the single-letter word «а»; verse-number labels were rendered as ordinary inline text at the same size as the verse (digit-width *estimate*, not shaped advance), so the label visually merged with the first word: «30а всем зверям». Fix: per-word positioned rendering (position: absolute at exact layout coordinates, one Text node per word); verse numbers are small (0.72×) raised digits in bronze (#8a6d3b), label width is the shaped advance scaled to the label size — no estimate. The space-padded line-string approximation is gone entirely.
- **Superscriptions («Суперскрипции», psalm superscriptions).** Verse 0 («Псалом Давида.») was rendered with a raw «0» label as a service artifact. Fix: verse 0 renders without any numeric label, in italic (Literata-Italic embedded as a second font resource) — proper superscription display.
- **False-positive self-checks hardened:**
  - new **raw-verses cross-check**: assembled verses compared against `ReadRawVerseTexts` — an independent lower-level read path without span merging (whitespace-normalized, must match exactly);
  - **glyph check** extended: every letter-bearing word must shape with no .notdef (glyph 0) anywhere in the run, not only Cyrillic-containing words;
  - **raster check** replaced: the old `pngBytes > 4000` heuristic could pass on garbage. Now the written PNG is re-decoded (`PngCodec.Load` — the truthful artifact bytes) and ink coverage is measured: dark pixels must exceed 0.5 % of the frame AND be spread across at least 4 of 8 horizontal bands. Gotcha found while implementing: AwAUI `Color` channels are normalized floats 0..1, not bytes — white is (1,1,1,1); a byte-style threshold passes trivially (100 % «dark»). Verified against an independent PIL measurement: 6.8 % both.

### Phase-2 evidence (linux-x64, published NativeAOT, fixed binary)

| chapter | size | png-bytes | dark | ink-bands | raw-verses | result |
|---|---|---|---|---|---|---|
| RUT 1 (22 verses) | 800×2044 | 420 217 | 8.4 % | 8/8 | 22/22 mismatches=0 | ALL-PASS, exit 0 |
| GEN 1 (31 verses) | 800×2374 | 484 860 | 8.2 % | 8/8 | 31/31 mismatches=0 | ALL-PASS, exit 0 |
| PSA 2 (12 verses + superscription) | 800×724 | 129 426 | 6.8 % | 8/8 | 13/13 mismatches=0 | ALL-PASS, exit 0 |

Artifacts: `.empryo/tmp/stage1-shared/m6/{ruth-ch1,gen-ch1,psa-ch2}.{png,tsv}` + runlogs — regenerated with the fixed binary; the phase-1 artifacts are replaced.

Visual verification (read back the PNGs): RUT 1 — verse numbers are small raised bronze digits clearly distinct from the text; PSA 2 — «Псалом Давида.» renders in italic with no number, verses numbered 1–12.

### Proof that the hardened checks catch the old defects (against the reviewer's own stand)

The reviewer's pre-fix artifacts in `.empryo/tmp/review-m6-aot-100526/` were run through the structural checker (`.empryo/tmp/stage1-shared/m6/structure-check.py` — same rules as in-program self-check 5: no vnum at verse 0, label==number, one number per verse, number size < 80 % of body size; TSVs without the size column are full-size renderings by construction):

- **pre-fix: FAIL everywhere** — `psa-ch2-layout.tsv`: vnum-at-zero (superscription numbered) + full-size numbers; `gen-ch1-layout.tsv` / `ruth-ch1-layout.tsv`: full-size numbers indistinguishable from text, with gap evidence «vnum→1-letter-word gap 4.4px» (the «30а» collision distance);
- **fixed phase-2 TSVs: PASS everywhere** (same checker, same rules);
- in-program self-check 5 on the fixed binary: `PASS structure: vnum-at-zero=0 bad-label=0 bad-count=0 num-size=15.8/22.0` for all three chapters.

The TSV format gained a `size` column (displayed font size per token) so external checkers can verify the superscript style as data, not as a promise.

### Pixel-level proof: superscript raster assertion FAIL-on-old / PASS-on-new (literal output)

`.empryo/tmp/stage1-shared/m6/superscript-pixel-check.py` — same rule as in-program self-check 6:
in the first verse-start line the verse-number ink must sit ≥ 2px higher (bottom offset) and at ≤ 85 % ink height of the first word. Run over the reviewer's pre-fix stand vs the fixed output:

```
=== OLD (reviewer pre-fix, expect FAIL):
FAIL gen-ch1.png  (offset=0 num-ink=16 word-ink=15)
  - bottom-offset=0px < 2 — number sits on the text baseline (full-size inline label)
  - num-ink=16px vs word-ink=15px — number not distinctly smaller
FAIL psa-ch2.png  (offset=0 num-ink=16 word-ink=16)   [same two violations]
FAIL ruth-ch1.png (offset=0 num-ink=16 word-ink=15)   [same two violations]
=== NEW (fixed, expect PASS):
PASS gen-ch1.png  (offset=6 num-ink=11 word-ink=15)
PASS psa-ch2.png  (offset=6 num-ink=11 word-ink=16)
PASS ruth-ch1.png (offset=6 num-ink=11 word-ink=15)
```

This is the assertion that catches the «30а» class of defect: a full-size same-baseline number
(the pre-fix rendering) fails both clauses by construction. The in-program self-check 6 runs the
same measurement on the decoded PNG at render time — the regression tripwire lives in the binary
itself, not only in the external stand.
