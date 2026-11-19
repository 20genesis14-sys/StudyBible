# Comparison and reader panes: first complete delivery

> **Current status (2026-11-19, appended).** Implementation landed; the
> unreachable legacy column was removed in `6e42699`; commentaries are
> excluded from Comparison by module kind. Web/browser acceptance is deferred
> (ADR 0038) and does not gate native delivery. Reader fixtures accept
> `russyn.sb` or `.sbz`. ADR 0042 deleted most cited tests (held-drag, fling,
> close-peer and others no longer run); seven retained scenarios live in
> `test/split_panes/`. Final-artifact device acceptance is tracked
> separately; widget evidence below is historical.
>
> **Device pass 2026-11-19** (OPPO PKJ110, API 37, APK `CB572EA0…6E175E73`,
> evidence `tmp/device-pass/`, local): PASS A1 (Comparison picks a Bible;
> no commentary installed, exclusion itself not exercised), A2, A3 (Пс 22 ->
> Ps 23), A4 (result only), A5, A7, A8, A11 focus (closing the owner pane not
> tested); A6, A9, A10, A12, A13, A15 not tested; no crashes, Diagnostics
> empty. Open: Reading preset kept pane 0's translation when KJV was active —
> confirm intended behaviour.

> Test layout note (2026-11-19, ADR 0042/0043): `split_panes_test.dart` and
> `back_navigation_test.dart` are now one scenario per file under
> `test/split_panes/` and `test/back_navigation/`; many tests cited below were
> deleted. File/line references are historical evidence of that date.

Date: 2026-11-10. Investigated checkout: `13c84d2` plus the owner's
pre-existing OQ 64 working-tree addition. Status: owner approved implementation
2026-11-10; release acceptance remains pending. Parent: [POST-RELEASE-PLAN.md](POST-RELEASE-PLAN.md)
section 2; rationale: [ADR 0034](adr/0034-comparison-pane-completion.md).

Follow-up approved 2026-11-10: [reader audit repairs](PLAN-READER-AUDIT-REPAIRS.md)
(ADR 0037). These fix seven rendered defects without closing remaining release
acceptance items or replacing this contract.

## 1. Finding and evidence limits

The next task is **complete the existing two-pane reader**, not simply expose
the old comparison switch. The checkout already has public wide-screen entries,
two full reader controllers, link buttons, presets, a draggable divider and
workspace persistence. Historical "hidden comparison" notes refer to a separate
legacy renderer. This inspection does not establish what is in a published APK.

Evidence below is from code/test inspection, not a successful interactive run.
An existing targeted Flutter test run was attempted with `--no-pub`. First it
stopped on SDK Git ownership; process-local `safe.directory` exceptions got
past that without changing global configuration. The next attempt stopped
before any tests executed: `.dart_tool/package_config.json` refers to unavailable
`D:/StudyBible-tools/pub-cache/.../flutter_rust_bridge_hooks-2.13.0`, although
this session's SDK/cache are on C:. No dependencies, generated package config,
hooks or source were repaired. Test status is **blocked**, not PASS or skip.
No device session, release build, performance measurements or upgrade test ran.

### Three mechanisms that must not be confused

| Mechanism | Present implementation | First-delivery treatment |
|---|---|---|
| Two reader panes | `screens/reading_screen.dart:274-547,838-1077`; `reader_chrome.dart:100-118,818-867` exposes Two panes and Layout -> Comparison/Places | Use as the sole interactive side-by-side comparison path |
| Interleaved comparison | `reader_chrome.dart:85-98,635-662`; `chapter_renderer.dart:2399+` renders several translations under each verse | Keep existing behavior; regression-check, do not redesign |
| Legacy `_compare` | `pane_controller.dart:111-151`; `reader_pane.dart:183-244,508-660`; old secondary column is 460 logical pixels wide and mostly plain text | Do not re-enable its hidden entry or build new features on it; no bulk deletion in this delivery |

No `_compare = true` assignment was found in the inspected `lib/` tree.
Reachable two-pane comparison is not evidence that the legacy column is ready.

## 2. What already exists

All statuses in this table mean **implemented in source, not runtime-verified**.

| Capability | Evidence | Limits of existing tests |
|---|---|---|
| Open/close a second full reader; active-pane border and pointer focus | `reading_screen.dart:305-358,942-1018` | `split_panes_test.dart:105-183`: pane count, same-module chapter following, detach, pointer focus |
| Reading/Comparison/Places presets; second-translation availability guard | `reading_screen.dart:369-445`; `workspace/workspace_presets.dart` | `split_panes_test.dart:185-203` checks linked panes and chapter headings, not shifted passage equivalence |
| Link control per pane | `reading_screen.dart:512-519,1025-1046` | Existing detach test does not check immediate rejoin or both-off then rejoin |
| Ratio 0.25-0.75 and divider | `reading_screen.dart:931-935,1052-1075` | No divider-drag/large-text boundary assertion in the inspected split suite |
| Save modules, positions, groups, ratio, active index and preset | `reading_screen.dart:452-502`; `state.dart` workspace setting | `settings_workspace_test.dart` verifies blob persistence, not complete reader state |
| Restore second pane on a wide screen; explicit incoming position wins for pane 0 | `reading_screen.dart:558-590,663-685` | `split_panes_test.dart:252-315` seeds a snapshot and checks GEN 1/2; not a process restart or scroll round trip |
| Cross-versification navigation attempt | `reading_screen.dart:844-880`; `reader_controller.dart:834-850` | Existing same-module chapter tests do not verify 1:N, chapter boundaries or unavailable mapping |
| Shared history/TTS and pane-local caches/notes | `pane_controller.dart`; `reading_screen.dart:233-270,337-342,598-619` | Must add ownership tests, not assume singleton services imply correct targeting |
| Narrow-screen single-pane behavior | `_applyPreset` rejects comparison below 700; restore also skips split below 700 | Narrow test checks menu visibility, not usable comparison or rotation |

## 3. Concrete gaps and reproduction obligations

These are source-observed gaps or risks. Reproduce through the existing entry
points before fixing; do not report them as device-confirmed bugs yet.

| ID | Source observation | Scenario to reproduce / required outcome |
|---|---|---|
| G1 | `_togglePaneLink` only flips a flag. Headers can say linked even when the other group is empty. | Move detached right pane elsewhere, rejoin it, and also start with both detached. One action must establish an effective pair and align the joining pane without moving the reference pane. |
| G2 | `_crossScrollSync` maps scroll percentages, not verse coordinates. | Scroll translations with different paragraph lengths/versifications. Same scroll fraction must not be advertised as the same passage. |
| G3 | `_onPaneNavigated` ignores new requests while `_syncing`; stale guard checks only source book/chapter. `_convFromPane` takes only the first point. Chapter swipes carry verse 0. | Rapid A -> B -> C navigation, same-chapter verse jumps, module changes and missing/lazy modules must end at C. Preserve 1:N evidence and define a real chapter-entry anchor instead of treating verse 0 as verse 1. |
| G4 | Comparison preset seeds the right pane with the same book/chapter, verse 0, without initial conversion. Translation picker mutates module/loads directly rather than using the mapped navigation path. | Open comparison at a shifted Psalm, then switch either translation. Initially and after switch show corresponding passages, not merely equal numbers. |
| G5 | Stack snapshot omits link groups and the passive pane's comparison state; `_restoreSplit` ignores `other.v` on creation and returns early if split already exists. | Back/Forward after detach, ratio changes, closing/reopening or links must restore the documented snapshot without state from a later visit leaking in. |
| G6 | Workspace serializer stores `_selectedVerse ?? 0`, omits per-pane interleaved state; selection is cleared during synced navigation. `_setActivePane` does not itself schedule save. | Scroll without tapping, change focus only, exit/restart. Restore visible verse and focus, not only last selected verse or chapter heading. |
| G7 | Narrow mode rejects comparison. `_wsRestored` is one-shot; live split rendering remains a Row with no narrow adaptation. | Resize/rotate wide -> narrow -> wide, and cold-start narrow with saved split. No squeezed columns, lost passive position or workspace overwritten by compact projection. |
| G8 | Missing right module discards saved workspace; module load failure logs an error but can leave reading in a spinner-like state. Explicit comparison module may be stale. | Remove/rename a module, use one installed Bible, unavailable chapter/book, corrupt snapshot. Recover visibly with replace/retry/close controls; retain valid state. |
| G9 | Every `_go` writes shared history even when detached, unlike ADR 0019's original detached-pane rule. TTS comments in older ADRs disagree with active-pane/queue-owner implementation. | Settle history/TTS contract before implementation. Verify pane-owned links, overlays and closures, no duplicate history from followers and no audio retarget on focus alone. |
| G10 | Width uses whole-window >=700 even for nested pane content; link header height 34 and divider width 8 need touch/a11y review. | Test actual available width with notes/search open, extreme ratio, OS text scaling, keyboard and screen reader. No clipped control or inaccessible focus. |

## 4. Proposed first-delivery contract

The owner approved this contract and implementation under OQ 66 on 2026-11-10,
together with a separate web occurrences fix (ADR 0035). Local pinned-cache
metadata repair is included to unblock verification; no dependency upgrades.

- Exactly two logical reader panes, using existing controllers and models.
  Retain same-translation independent passages. No arbitrary pane editor,
  vertical split, third pane, plugins, new text engine or format migration.
- One discoverable Compare entry opens the existing comparison workspace and
  chooses an installed Bible for pane 2. Show module + passage per pane.
  Reuse existing pickers but filter unsuitable module kinds/capabilities.
  If no second Bible exists, explain import/selection rather than load a
  hard-coded missing module. Existing inline comparison stays available.
- Wide: two interactive panes with divider; use 700 as an initial compatibility
  breakpoint, but compute usable content width and constrain ratios to readable
  pane widths under actual font/OS scaling. Validate before freezing the
  breakpoint; do not claim a new minimum pane width without measurements.
- Narrow: one visible pane with a two-pane selector, backed by the **same**
  logical pair. Selecting a pane changes focus, not history. Hide divider;
  preserve both positions/link state/ratio across rotation. Do not enable the
  legacy `_mobilePane` renderer as a second comparison architecture. This
  extends ADR 0014's one-visible-pane phone rule, not two cramped phone columns.
- Reference for opening Comparison is the currently active pane. Preserve its
  place, populate the other pane via conversion. For rejoin, the joining pane
  follows the other pane's current visible verse; the other pane never jumps.
  Joining establishes both members' common group if necessary. Detach keeps
  both current positions. Pair status reflects effective linkage, not only one
  member's nonempty string. Closing comparison keeps the active pane's passage.
- Navigation and scroll sync use a stable visible-verse anchor and conversion,
  not pixel percentage. Same versification can use identity; unknown mapping
  is explicitly unknown, not proven equivalence. For 1:N, navigate to the
  first mapped target while exposing the target range; N:1 must not loop.
  Mappings spanning chapters need range indication, not a falsely equal number.
  No target: keep the peer position, label no correspondence and allow retry
  or detach. Genuine verse-0 superscriptions retain their distinct meaning.
- Latest user intent wins: identify requests by pane/module/coordinate and a
  generation; coalesce/replay pending latest sync instead of dropping it.
  After await validate live pane identity, target module, group and generation.
  Once modules/mappings are ready, resync if needed; disposal cannot receive
  stale results. Keep navigation synchronization separate from scroll feedback.
- Snapshot captures both panes' own visible coordinates, sources, supported
  layer/comparison settings, groups, active identity and ratio. Settings and
  history restore must agree. Reuse compatible JSON fields; extend additively,
  tolerate old snapshots, sanitize invalid values, preserve valid pane state.
  Flush on supported lifecycle boundaries as well as normal route disposal.
  Explicit incoming bookmarks/search links override the target pane's saved
  position; passive restoration must not override that intent.
- Recommended history rule: one workspace stack for deliberate navigation in
  either active pane, including detached panes, with both-pane snapshots.
  Followers, scroll and layout/focus changes create no extra jumps. This needs
  explicit approval because it amends the older detached-pane rule. System and
  Alt/mouse Back traverse that stack; AppBar arrow remains hierarchy-only.
  Keep intentional route exits through `_popRoute()`.
- One TTS queue, bound to the pane where playback starts; focus alone does not
  transfer it. Closing its owner stops playback. Check navigation/resume and
  Back semantics against existing accepted rules; do not introduce a second
  service or change single-pane playback behavior silently.
- Windows and Android are first device acceptance targets. Shared Flutter code
  must not regress web; validate browser comparison with available modules and
  Dart conversion parity. No full web/native data parity project, iOS release,
  interlinear redesign or OQ 36 resolution is included.

## 5. Ordered implementation steps (only after approval)

Each step gets a focused commit and evidence; do not start with a bulk rewrite.

1. **Reproducible baseline and regression cases.** Repair local dependency
   metadata in a separately agreed environment step without changing locked
   versions. Run existing tests below, prove failure scenarios G1-G10, and add
   focused cases using a small licensed two-versification fixture. Isolate test
   settings/history and control delayed conversion to make races deterministic.
   Exit: actual pass/fail/skip baseline and frozen expected coordinates.
2. **Navigation/link correctness (G1-G4).** Route preset/picker/link navigation
   through existing pane-aware transition ownership; implement anchor/range/
   no-match state and latest-request handling. Extend helpers within existing
   boundaries, no new backend. Exit: both-direction mapping and race tests pass.
3. **Restoration/history ownership (G5-G6/G9).** Persist visible anchors, focus,
   both-pane settings/groups/ratio, then consistent Back/Forward and startup.
   Exit: old snapshots, explicit incoming links, clean restart and safe close
   cases pass; one history entry per deliberate jump and one TTS owner.
4. **Responsive controls/recovery (G7-G8/G10).** Compare entry, module/passage
   headers, effective link state, close/replace/retry, compact pane selector and
   width/scale adaptation. Exit: rotation/resize retains state; failure cases
   are recoverable without restarting or destroying valid workspace data.
5. **Release acceptance.** Execute the matrix below on the final artifact,
   measure resource gates, verify upgrade and ask existing users to complete
   the task without coaching. Update readiness records and release notes only
   with evidence. No release number/date is assigned by this plan.

## 6. Acceptance matrix

All rows are **pending**; existing tests are starting points, not evidence that
the expanded scenarios pass. Use both directions and each pane as leader.

| ID | Setup / action | Required observation |
|---|---|---|
| A1 | Normal reader -> Compare -> choose second Bible -> change translation -> close | Discoverable, both headers correct, active place retained, unsuitable/missing modules not silently selected |
| A2 | GEN 1, two equal-versification Bibles; switch focus, chapter swipe, direct verse jump, keyboard | Peer follows exact intended coordinates; same-translation Places remains independent when detached |
| A3 | Freeze expected values from `data/tests/versification.tsv`, `.vrs` and source passages, not new sync code | PSA 22:1 rsc -> PSA 23:1 eng; ROM 14:24 rsc -> ROM 16:25 eng; NUM 26:1 multi-target and Psalm superscriptions. Include reverse, 1:N/N:1 and an explicit no-target fixture |
| A4 | Short/long paragraphs, long chapter PSA 119, unequal text lengths; scroll both leaders | Peer tracks mapped visible verse, no percentage drift, feedback loop or fabricated equivalence while mapping loads |
| A5 | Detach, move right elsewhere, rejoin; then both-off and join one; rapid toggles | Reference stays fixed, joining pane aligns immediately, group status truthful, latest choice wins |
| A6 | Delay conversion/load; navigate A/B/C, same-chapter verse changes, change module/group, close/reopen peer mid-await | Final state is latest live intent, no use-after-dispose, dropped final navigation or stale override |
| A7 | Links/cards/search/history opened from each pane, repeated Back/Forward, layout changes | Correct owner/focus and both-pane snapshots; no duplicate follower entries; AppBar hierarchy behavior unchanged |
| A8 | Scroll without tap; focus-only change; layer/ratio/link changes; exit/restart with independent passages | Both visible verses/settings/group/focus restored; explicit incoming link still wins; old/invalid JSON safe |
| A9 | 699/700/701 and 600/1400 logical widths; rotation and live resize; ratio endpoints, notes sidebar, large OS text | Only usable layouts, no overflow or state loss; compact selector retains hidden pane; width threshold refined if needed |
| A10 | One Bible; remove peer module; absent book/chapter; failed load; reinstall/retry | Clear distinct unavailable/loading/error/no-map states, controls usable, valid pane retained |
| A11 | Note/highlight edits in both panes; same and different passages/modules; TTS then focus change and owner close | No cross-pane stale data; one queue stays with owner; close stops it; progress/history follows accepted contract |
| A12 | RTL Hebrew, mixed scripts, keyboard-only focus, screen reader, scaling and touch | Correct direction/labels/order and reachable controls; divider and link buttons usable without precision gestures |
| A13 | Back up then upgrade published 1.1.2 (or explicitly chosen newer baseline); open old workspace and installed SB/SBZ | Notes/highlights/settings/modules intact; no automatic destructive migration; recovery and reinstall paths documented |
| A14 | Fresh-process release build; first compare open and repeated open/close on weak phone + Windows; real module mix | Existing chapter/search/startup/memory requirements retained; record worst and warm values, not unit-test timing as UI latency; ample headroom and no accumulating controllers/memory |
| A15 | Browser wide/compact with its actual available modules | Pane behavior and conversion correct within declared web scope, no claim of auxiliary-module parity |

For A3, the TSV's `org_refs` is not the same column as `kjv_ref`; validate the
chosen pair and source versifications. Engine golden parity is useful but does
not replace independent passage text checks or end-to-end pane tests.

### Commands and evidence to retain

Run from `apps/studybible-flutter` with a working pinned SDK/package config and
`STUDYBIBLE_DATA` set to the actual external fixture/module directory:

```text
flutter analyze
flutter test test/workspace_presets_test.dart test/settings_workspace_test.dart test/split_panes test/back_navigation test/vrs_test.dart test/vrs_golden_test.dart
```

Then run the complete relevant Flutter suite and repository `scripts/ci.ps1`.
Build local Android only with `flutter build apk --release --target-platform
android-arm64`, then `scripts/check-apk-api.ps1` per AGENTS. Run device/browser
and fresh-process performance checks separately; widget tests do not prove them.
Required split tests skip without `STUDYBIBLE_DATA/modules/russyn.sb`; fail the
acceptance record as blocked if fixtures are missing, not as verified.
Do not modify frozen `evals/` cards to make this delivery pass.

Retain commit/build, SDK/device/OS, module hashes + source rights, expected
coordinates, executed tests/counts/skips, screenshots where useful, worst-case
resource measurements and failures. No actual personal notes in public tests.

## 7. Approval and readiness

- [x] Source/test inspection and detailed plan recorded.
- [x] Owner approves scope including compact selector, effective rejoin,
  mapped visible-verse sync and amended detached-pane history/TTS contract.
- [x] Existing tests execute in a corrected local environment (offline
  locked `pub get`; process-local CARGO_HOME/RUSTUP_HOME/PUB_CACHE under
  C:\StudyBible-tools). Baseline: 46/46 targeted tests passed.
- [~] Implemented 2026-11-10: G1 pair-level link with joining-pane alignment;
  G2 verse-anchored scroll following (live correction recorded below); G3
  generation-guarded latest-intent sync, modules awaited before mapping,
  chapter entry anchored on verse 1, no-match notice; G4 conversion on
  Comparison preset and on translation change in a linked pair; G5/G6 link
  state and visible verses in stack/workspace snapshots, focus saved; G7
  compact one-visible-pane selector, split restore on narrow screens; G8
  missing second module drops only that pane; G10 44 px link header.
  Not done: 1:N range indication, explicit load-error/retry UI, divider
  keyboard/a11y review, device/browser/performance acceptance (A9-A15).
- [x] Regressions added in `split_panes_test.dart` (rsc->eng mapping both
  ways, rapid navigation, rejoin, link persistence, compact). Full Flutter
  suite 227/227 passed; analyzer clean except 5 pre-existing bench infos.
- [x] Continuous scrolling correction `2b5512a`: seven new gesture/lifecycle
  regressions; complete Flutter suite 234/234 passed. Frame-based mapped local
  progress replaces the trailing debounce; old lazy seeks are cancellable.
- [ ] Implementation steps 2-4 and acceptance A1-A15 pass on stated targets.
- [ ] User walkthrough, upgrade/recovery and resource evidence reviewed.
- [ ] Release artifact and required modules actually available to users.

Approval is not release acceptance. Device/user walkthroughs and resource
gates need their own evidence; OQ 36 stays out of scope.

### Android feedback: continuous linked scrolling (2026-11-10)

The owner confirmed correct cross-translation chapter/verse correspondence,
including shifted numbering. Continuous motion is not accepted: the follower
waits and then jumps. The reported build used a trailing 150 ms
debounce, iterative jump-to-verse seeking and a 1.5 s follower hold.

Correction: frame-coalesced mapped anchor interpolation, latest-position
coalescing, gesture-owned echo suppression and cancellable exact-anchor
fallback. Add a regression that asserts follower movement before drag release
and checks small intra-verse motion, reverse leadership and detach. Rerun the
mapping/race suite, then rebuild Android with official Cargo. On-device
smoothness/performance remains to be confirmed on that artifact.

Implemented in `2b5512a` and verified through the real reader widgets with
installed Synodal/KJV modules. The original held-drag case failed with peer
offset 0; it now passes before the finger is released. Tests also cover small
intra-verse movement, immediate leadership change, unequal translations,
unlink, final-verse boundary, active fling and closing a peer during work.
Full suite: 234/234; Dart format/agent-rules checks passed; analyzer has no new
diagnostics (five pre-existing bench-test infos).

Official Cargo 1.99.0 release builds passed for Android arm64 and Windows.
APK SHA-256:
`f524571550173659ba8f9b42090d845a08bf576180c9c03ae1cb901a23f4d17a`.
Signature verification passed with the existing certificate; the API check
reports bridge API 21 <= minSdk 26. Relative to the preceding APK, only
`lib/arm64-v8a/libapp.so` changed; the official native bridge is byte-identical.
Windows runtime DLLs, native-assets manifest and updated `data/app.so` were
checked. The pre-existing flutter_tts KGP migration warning remains.
Artifacts are in the normal Flutter release output directories; a rollback
APK and the fixed APK are retained under
`C:\StudyBible-tools\pane-scroll-fix-20261110`. Android on-device smoothness,
browser acceptance and real-device resource measurements remain pending.
