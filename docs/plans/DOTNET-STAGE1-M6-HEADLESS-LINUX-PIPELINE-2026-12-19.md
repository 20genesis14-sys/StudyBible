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

## 3. Measured evidence (all artifacts of the native ELF, not managed)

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

`dotnet test -c Release` (test lane owned by M5, control only): **54/54 passed, 0 failed** (`.empryo/tmp/stage1-shared/m6/dotnet-test-log.txt`).

## 6. Reproduce

```bash
cd dotnet
dotnet publish src/StudyBible.Headless -c Release -r linux-x64 -v:minimal
BIN=src/StudyBible.Headless/bin/Release/net11.0/linux-x64/publish/StudyBible.Headless
$BIN render ../apps/studybible-flutter/assets/modules/russyn.sbz RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv
$BIN render ../apps/studybible-flutter/assets/modules/russyn.sbz GEN 1 gen-ch1.png --layout gen-ch1-layout.tsv
```

Expected: `RENDER-RESULT: ALL-PASS`, exit 0, sha256 as in §3.

## 7. Time spent

~50 minutes wall, most of it reading the M3/M4/probe docs and one debugging round (font corruption + punctuation tokenization). Publish itself is 14 s.

## 8. Trash

Nothing deleted; no files moved to trash.
