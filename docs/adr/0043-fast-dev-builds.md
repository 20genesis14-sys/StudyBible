# ADR 0043: Fast development builds and checks

Date: 2026-11-19. Status: accepted by owner.

## Context

After ADR 0042 the remaining time was build and test-harness overhead, not
test count. Measurements (Windows, warm): Flutter suite 81 s, of which
`split_panes_test.dart` took 78 s because its seven tests ran serially in
one file and each rescanned all ~75 data modules; Rust relink after a store
edit 16.2 s with ~30 test binaries, many of them empty. `rust-lld` did not
help (15.6 s); optimized dependencies did not help test time.

## Decision

- Development and test profile only: `[profile.dev] debug =
  "line-tables-only"` (relink 16.2 -> 12.4 s). Release profile, release
  APKs, the F-Droid recipe and reproducibility are untouched.
- No empty test targets: `test = false` for library and binary targets
  without unit tests, `doctest = false` for crates without doc tests.
- One integration-test binary per crate (`tests/it/main.rs`, one module per
  former file), so a change relinks one test binary per crate.
- Flutter: tests that boot the real reader are split one scenario per file
  so the runner executes them in parallel.
- Not adopted: `rust-lld` and optimized dependencies in test builds (no
  measured gain).

## Results 2026-11-19 (Windows, serial, warm)

| Check | Before | After |
|---|---|---|
| Flutter suite | 81 s | 28 s (`concurrency: 16` in `dart_test.yaml`) |
| Rust relink after a store edit | 16.2 s | 6-7 s |
| `cargo test --workspace` (run) | ~25 s | 12.8 s |
| `ci.ps1` up to `deny` | 20 s | 17 s |

Test binaries: ~38 -> 8. Release arm64 APK builds (56 s). Its hash differs
from the morning build because removed test modules shifted source lines
(panic locations); the release profile and recipe are unchanged, and
same-commit repeatability stays with `fdroid verify` in WSL.

`ci.ps1` now trusts only `$CARGO_HOME/advisory-dbs/*` for git, per process:
the moved advisory DB was owned by SYSTEM, every online `cargo deny` fetch
failed, and `--offline` checked a stale DB. With a fresh DB `deny` reports
seven advisories (ctutils, libsqlite3-sys, zip, zstd, zstd-safe x2,
zstd-sys); upgrading them is a separate owner decision (dependency change).
## Consequences

Faster edit-check loops. Backtraces in debug builds keep file/line but lose
local-variable debug info; use a full-debug build locally when debugging.
