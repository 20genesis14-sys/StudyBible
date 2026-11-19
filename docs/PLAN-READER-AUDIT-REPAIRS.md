# Reader audit repairs

> **Current status (2026-11-19, appended).** Layout-reference preservation
> landed in `3e4d428`; the commentary-selection defect was fixed in `6e42699`.
> 243/243 below is historical; ADR 0042 reduced coverage, so removed
> gesture/layout scenarios need manual checks. Web is paused (ADR 0038). The
> cache build was installed on the phone on 2026-11-19; a complete R1–R7
> device retest is recorded separately when done.
>
> **Device pass 2026-11-19** (compact phone, same APK): PASS R1, R3, R4
> following, R6, R7 (compact); R2 not tested; R5 not applicable. **New
> defects:** (1) switching text layout Paragraphs <-> Book feed loses the
> reading position (3Цар 3:9 -> 1:1, back from 1:35 -> 1:1); (2) in Book feed
> pane 0's selector label stays stale ("3Цар 3" while showing chapter 1)
> until a later update. Not fixed yet.

Owner approved implementation on 2026-11-10. Decision: ADR 0037.
This extends the existing pane implementation, not the reader architecture.

## Evidence and scope

Seven unique confirmed defects from the current release web build and the
owner's Android 17 phone. Installed Android APK: 1.1.1/code 705, SHA-256
`7c584ada1bfef06bc68e55f5bffb97603da2e37a611069ed1bca941bc7fab4c2`.
That older official APK does not contain the latest continuous-scroll fix.
Local evidence is retained under `tmp/ui-audit-20261110` and
`tmp/android-audit-20261110`; it is not release acceptance for another binary.

| ID | Defect | Evidence |
| --- | --- | --- |
| R1 | Saved right-pane focus hides an incoming reference; compact switching then overwrites it from the old passage | Web and Android: John 3:16 opens beside/behind Genesis 1 |
| R2 | Async load reapplies the initial verse over a newer destination | Current web: John 3:16 -> Genesis 1:30 lands near 16; not reproduced in the older APK |
| R3 | Explicit verse seeking clips the number/opening words above the pane | Android: John 3:16 and Genesis 1:30; reverse scroll reveals the beginning |
| R4 | Linked Book feed scroll leaves the peer stationary | Current web, actual wheel input |
| R5 | Wide inactive panes lack translation identity | Current web |
| R6 | Compact selectors truncate before book/chapter | Android with existing large study text and long module names |
| R7 | Split layout and inner list reserve top clearance twice | Wide/narrow web |

## Accepted repair contract

- Route arguments already define pane 0's incoming position. That pane is the
  initial active/reference pane. Restore presentation and link state, then
  align linked peers from the incoming position; preserve unlinked positions.
  Old saved focus must not override a new incoming link.
- An initial verse seeds one current destination, not every module load.
  Async completion may resume only a still-current destination. Preserve lazy
  load retry, request generations, disposal guards and manual-scroll takeover.
- Seek and continuous-follow geometry use the pane's visible coordinates.
  Explicit navigation reveals the exact marker and opening line. Estimates
  only help build a lazy target. Chapter and book seek share this geometry.
- Book-feed anchors include chapter and verse; mapping and hidden-pane restore
  use that actual location, not the chapter originally entered. Reuse existing
  anchor state, keep lazy rendering and bounded mapping work.
- Outer split layout owns its chrome clearance. Inner content adds only
  intentional spacing. Single-pane and inline comparison retain safe insets.
- Each wide pane identifies translation and passage. Compact selectors show
  separate translation/passage lines, using short localized book names and
  wrapping rather than hiding book/chapter at increased text scaling.
- No whole-book percentage synchronization, debounce/hold workaround, new text
  engine, dependency upgrade, data migration, or change to note/TTS ownership.

## Ordered work and checks

1. Record this contract before code. Add failing regressions for incoming
   links with saved active pane 1, repeated verse requests and async completion.
   Fix navigation ownership and current-target lifetime.
2. Fix viewport-relative seek and duplicate clearance. Check the exact marker
   within actual pane bounds in study/reading, single/split/compact, large
   text, first/last verses, and book-feed layouts.
3. Extend existing anchors/following to Book feed, including cross-chapter
   scroll, lazy loading, compact projection, shifted Psalms and detach/rejoin.
4. Complete wide/compact headers; check long names, narrow widths, split
   ratios, increased text scale, visible passage and full accessible labels.
5. Run the full Flutter suite, analyzer, format and agent rules. Recheck held
   drag, fling, leadership reversal, close/unlink and conversion regressions.
   Use official Cargo for all Flutter/release builds. Build Windows, web and
   arm64 Android; run the APK API checker.
6. Repeat rendered failures on the new web build. Phone updating requires
   separate explicit permission; retain the old-APK control. Native continuous
   motion remains a separate device acceptance gate until actually exercised.

Commit verified stages separately, by directory; do not push. Preserve the
owner's uncommitted OQ64 and unrelated work. Report the existing Rust fmt
blocker separately; scoped Flutter success is not full CI success.

## Status

- Documentation/contract: recorded (`986c781`).
- Implemented: navigation intent and current seek target (`6c0c8ee`);
  viewport geometry, single-owner clearance and chapter-qualified Book feed
  anchors (`5132206`); wide/compact pane labels (`799794f`); keeping the
  reference verse when a layout change reflows text, and ending seeks that a
  chapter edge clamps (follow-up commit).
- Regressions added for R1-R7 plus layout reflow; each new case was observed
  failing before its fix. Full Flutter suite 243/243, analyzer only the five
  pre-existing `bench_test.dart` infos, agent rules OK. Full `ci.ps1` was not
  run; the known Rust fmt blocker remains separate.
- Official-Cargo release builds passed: Windows, web and arm64 APK (Rust bridge
  API 21 <= minSdk 26). APK SHA-256
  `cc24dc148ccd4fd2b4a352ef01e74640fdcbee190a8a7423a5e711b56e6cc71a`, kept at
  `C:\StudyBible-tools\reader-repairs-20261110\reader-repairs.apk`.
- Rendered web retest in an isolated browser: John 3:16 -> Genesis 1:30 now
  shows verse 30; wide and 390 px panes show translation and passage without
  the duplicate gap; opening Comparison keeps the reading line and aligns KJV.
- Not yet verified on Android: the owner's phone still has the old APK.
- Observed, not fixed: in the test data the Comparison preset may choose a
  commentary module as the second "translation" (existing plan item: filter
  unsuitable module kinds).
- Remaining mapped 1:N range UI, module-load retry UI, divider accessibility
  and broader performance/upgrade acceptance remain separate work.
