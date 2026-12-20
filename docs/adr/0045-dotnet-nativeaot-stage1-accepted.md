# ADR 0045: .NET 11 + NativeAOT + AwAUI migration — Stage 1 pilot accepted

Date: 2026-12-19. Status: accepted by owner.

## Context

The migration direction was fixed on 2026-12-18 (DECISIONS.md: variant E —
.NET 11 + NativeAOT on every platform including iOS, AwAUI for text and
UI; see `docs/plans/DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md`).

Stage 1 was a pilot, not a demo: prove the riskiest seam end to end — a
**published** NativeAOT binary (not `dotnet run`) opens a real `.sbz`
module and renders a chapter to PNG on linux-x64 and android-arm64, with
0 IL warnings, texts matching the Rust oracle, and a ported `Core`.

The pilot ran as a factory on branch `mito/net-core` (worktree) and
finished all 9 milestones (M1–M9) on 2026-12-19, in under 12 hours of
wall clock against a 1–1.5 week estimate. Evidence:
`docs/plans/DOTNET-STAGE1-FINAL-REPORT-2026-12-20.md` (Russian
translation: `…-2026-12-20.ru.md`), milestone documents M1–M8, deviation
log `docs/plans/DOTNET-STAGE1-DEVIATIONS-2026-12-20.md`.

The owner reviewed the rendered chapter screenshots and accepted the
result.

## Decision

- The migration to .NET 11 + NativeAOT + AwAUI continues on top of the
  Stage 1 pilot.
- Branch `mito/net-core` is merged into `dev` locally on 2026-12-19
  (merge commit `c460dba`, 31 pilot commits plus the Russian report
  translation). Nothing is pushed to GitHub yet — the owner's standing rule.
- The architecture of variant 1 stays: four-assembly modular monolith
  (`StudyBible.Core`, `StudyBible.Data`, `StudyBible.App`,
  `StudyBible.UI.AwAUI`) + thin platform hosts, `ContributionRegistry`
  and `ChapterDataPipeline`; the four principles (text quality, speed,
  customizability, replaceable UI) are unchanged; the `.sb`/`.sbz`
  module format, user data and fixtures are preserved.
- Flutter + Rust stay the shipped app and the Rust oracle until the
  corresponding stages replace them; no big-bang removal.
- Next: Stage 2 per `docs/plans/DOTNET-STAGE2-PLAN-2026-12-19.md`, with
  the Android `.sbz` crypto path as its first milestone.

## What the pilot proved (facts)

- Published NativeAOT (`StudyBible.Headless`, linux-x64 20,734,704 bytes,
  linux-bionic-arm64 20,407,016 bytes; 0 IL warnings both RIDs) renders
  RUT 1 / GEN 1 / PSA 2 from `russyn.sbz` to PNG with `RENDER-RESULT:
  ALL-PASS`; `ruth-ch1.png` is 420,217 bytes, sha256
  `529c3f0710131cef0b793f2d9f149db7d6e29df2380c0a9e040e6fef9a608d96`.
- Android run on the real PKJ110 device: three chapters ALL-PASS, layout
  TSVs byte-identical to linux-x64, rasters pixel-identical.
- `StudyBible.Core` ported with green oracles (39/39); TierComposer
  over `ITextShaper` + `AwAuiTextShaper`: goldens gen-1-1 62/62,
  jhn-1-1 51/51, ruth-ch1-layout 877/877 lines exact; full `dotnet test`
  63/63.
- FTS5 proven on a purpose-built test index (12/12 hit-set matches); the
  real `russyn.sbz` modules carry no FTS index — documented caveat, the
  check never uses production files.
- Two real data layers with stale-request cancellation: 2 queries per
  chapter instead of 31 (31×), cancellation counters reproducible.
- Render of a chapter end to end: 0.24 s wall, peak RSS ≈ 81 MiB.
- Every milestone passed independent review; M6 needed three review
  rounds (superscript rendering), M8 an `Interlocked` counter race fix.
- Honest gaps recorded: FTS numbers quoted from M5 (the test index copy
  no longer exists), cross-architecture evidence quoted from M7, Rust
  oracle hashes quoted from M4, iOS device run not covered.

## Consequences

- The feasibility gate (".NET + AwAUI can do it") is closed; the
  remaining risk is porting breadth, not whether the stack works.
- Nothing is production-ready yet: no app screens, no user data, no
  TTS, no converter, no iOS device run; open items are carried to Stage 2
  (`.sbcache` LRU, `ISearchEngine` port decision, ONNX accentuation
  adapter, AwAUI 0.2.27+ re-evaluation, corrupt PTSerif assets in the
  Flutter app, Android `.sbz` crypto, ICU culture/collation).
- Two stacks coexist during the migration; each parity step removes a
  Rust/Flutter surface only after its .NET replacement is proven.
- Documentation stays English (ADR 0033); the Russian translation of the
  final report lives beside the original.
- Through AwAUI's upstream HarmonyOS NEXT backend
  (`src/Mobile/AwAUI.HarmonyOS`, OHOS NDK via P/Invoke, no JNI), HarmonyOS
  becomes a possible additional target-candidate of the .NET era. Not a
  supported platform and a commitment to nothing: upstream code verified by
  reading the sources; nothing built or run for it (DECISIONS.md,
  2026-12-19).

## References

- `docs/plans/DOTNET-STAGE1-FINAL-REPORT-2026-12-20.md`, `…ru.md`
- `docs/plans/DOTNET-STAGE1-DEVIATIONS-2026-12-20.md`
- `docs/plans/DOTNET-STAGE2-PLAN-2026-12-19.md`
- `docs/plans/DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md` (worktree of branch `mito/c`, not yet in `dev`)
