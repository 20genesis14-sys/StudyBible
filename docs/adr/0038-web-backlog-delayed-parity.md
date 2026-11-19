# ADR 0038: Web target moved to backlog with delayed full parity

Date: 2026-11-19. Status: accepted by owner.

## Context

Maintaining feature parity between the native Rust bridge and the separate
Dart/sqlite3.wasm web bridge (`native_bridge_web.dart` plus Dart ports of
versification, search normalization and index readers) adds ongoing dual
implementation and verification cost on every study feature. Meanwhile, the
core product focus is on native platforms (Android and desktop).

ADR 0011 established "web last" with a web-ready Rust core. After web became
usable, recent deliveries began absorbing web-specific porting and browser
acceptance work alongside native changes.

## Decision

Pause active development, porting and release-gating maintenance for the Web
target and move it to the backlog.

- **Delayed full parity**: Web is not permanently dropped or reduced to a
  thin showcase. Full functional parity with native platforms remains the
  long-term goal, delivered with a deliberate lag when the owner resumes the
  Web track.
- **No gating of native work**: New features, reader repairs and native
  releases (Android, Windows, Linux) do not require simultaneous Web bridge
  ports, Web module deployment or browser acceptance runs while Web is in the
  backlog.
- **Preserve the foundation**: Keep existing Web code and bridges in place
  (no deletion), and keep the ADR 0011 core invariants intact (`studybible-core`
  free of `std::fs` and blocking, plus the `wasm32-unknown-unknown` compile
  check in `scripts/ci.ps1`) so future parity can share core Rust logic via
  Wasm without a core rewrite.

## Consequences

- Development capacity concentrates on native delivery without dual-bridge
  drag on every change.
- Native and Web will diverge temporarily while Web sits in the backlog; the
  gap is explicit and intentional, not a defect in native releases.
- Existing Web open questions (OQ 24, OQ 31, OQ 43) and pending browser
  acceptance items stay deferred until the Web track is resumed.
