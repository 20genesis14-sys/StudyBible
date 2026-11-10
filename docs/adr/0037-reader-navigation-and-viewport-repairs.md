# ADR 0037: Reader navigation intent and viewport repairs

Date: 2026-11-10. Status: accepted by owner.

## Context

Rendered web/Android audit found seven defects in navigation restoration,
asynchronous verse seeking, Book feed anchors and pane presentation.
The old phone APK is a control, not acceptance of current HEAD.

## Decision

Implement [the repair plan](../PLAN-READER-AUDIT-REPAIRS.md). Explicit incoming
position wins over saved focus. Initial verse is an initialization seed;
subsequent load completion cannot overwrite the current navigation target.
Use measured viewport-relative geometry for both explicit seeking and linked
following, with chapter-qualified Book feed anchors. Give split clearance one
owner and keep module/passage identity visible in wide and compact headers.

Retain existing pane models, lazy rendering, conversion, generation/liveness
guards, independent panes and TTS ownership. No data/schema migration.

## Consequences

Regression assertions must check requested coordinates and actual rendered
marker visibility, not merely node existence or eventual peer movement.
Keep previous held-drag/fling tests. Phone installation needs separate owner
permission; test results must identify the tested binary. Previously deferred
pane acceptance work is not implicitly completed.
