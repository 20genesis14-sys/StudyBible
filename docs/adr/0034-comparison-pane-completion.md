# ADR 0034 — complete comparison using existing reader panes

Date: 2026-11-10. Status: accepted for implementation by owner.

## Context

The owner selected comparison/pane investigation and a documentation plan only.
Checkout `13c84d2` already exposes two full readers through Two panes and Layout
presets. A different legacy `_compare` renderer remains without an enabling
assignment in the inspected tree. Older roadmap/ADR status descriptions do not
describe all current implementation. Tests could not execute because local
package metadata references unavailable D: cache paths.

## Decision

Use the existing ReaderPaneController pair, workspace model and shared services
as the single interactive comparison architecture. Do not re-enable the old
fixed-width comparison column. Deliver two logical panes: side by side when
space permits, one visible pane with a selector on narrow screens, preserving
both positions. Existing interleaved comparison remains separate and unchanged.

Replace percentage-following with mapped visible-verse synchronization,
explicit range/no-match state and latest-request validation. Rejoining aligns
only the joining pane to its peer, establishing effective pair linkage.
Persist both-pane state and visible anchors consistently through history,
startup and width changes. Keep intentional route exits through `_popRoute()`.

Proposed amendment to ADR 0019: deliberate navigation in either focused pane,
including a detached pane, uses one shared stack with full snapshots; passive
following and focus/layout changes do not add entries. One TTS queue remains
bound to its starting pane; changing focus does not move running playback.
Owner approval of OQ 66 accepts these choices for this delivery.

### Continuous scroll correction (2026-11-10)

The owner verified mapped chapter/verse navigation on Android, but reported
that the peer stays still during scrolling and jumps after a pause. Following
must run during the gesture, not after a trailing debounce. Use frame-coalesced
updates, mapped adjacent verse anchors and measured local progress between
them; never substitute whole-chapter scroll percentages. Coalesce asynchronous
mapping to the latest live position and suppress follower echo by ownership,
not a fixed time during which the user cannot take control.

Use exact-anchor seeking only when lazy layout has not built the destination
anchor; new user input or newer navigation must cancel stale seeks. Verify
both leaders, unequal translations, continuous drag/fling, immediate reversal,
detach and closing a peer during outstanding work. A correct final coordinate
alone does not establish continuous-scroll acceptance.

No multi-pane editor, third pane, new backend/format, interlinear-highlight
redesign or platform expansion. Windows/Android receive device acceptance;
shared UI and supported web comparison receive regression checks.

## Consequences and acceptance

The work is correctness, restoration and responsive-UI completion, not a hidden
button toggle or reader rewrite. Historical ADR 0014/0019 implementation notes
remain historical; the observed baseline and exact staged plan are in
[PLAN-COMPARISON-PANES.md](../PLAN-COMPARISON-PANES.md), including G1-G10,
A1-A15, test blockers and approval checklist. The owner's subsequent explicit
implementation command authorizes the work; release gates remain binding.
