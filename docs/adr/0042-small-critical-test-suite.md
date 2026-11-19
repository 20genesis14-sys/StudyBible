# ADR 0042: Small critical test suite

Date: 2026-11-19. Status: accepted by owner.

## Context

The suite had about 500 automated tests (245 Flutter, 254 Rust). A full
Flutter run took about 5 minutes, 4.5 of them in `split_panes_test.dart`; two
Rust tests on real data took 61 s and 54 s. Optimizing dependencies in test
builds did not help (68 s and 56 s) and cost a 6-minute rebuild. Most tests
checked behavior that rarely breaks or that review and device checks catch.

## Decision

- Keep about 20% of the tests (target: about 45 Flutter, about 55 Rust) and
  delete the rest. Git history keeps the deleted tests.
- A test stays only if a regression would be expensive and hard to notice:
  loss or corruption of user data (persistence, schema migrations, restore,
  concurrent open); verse mapping between versifications; untrusted module
  and archive input; the disk cache; reader route exits and linked panes;
  core search; one key path per converter and CLI pack/check.
- Benchmarks are not tests: `render_bench_test.dart` is deleted;
  `bench_test.dart` stays as a manual tool tagged `bench` and skipped by
  default (`flutter test --run-skipped -t bench`).
- Real-data quality gates that take tens of seconds (Nave recall, Henry
  commentary import, stem parity) are deleted from the automated run.
- New tests are added only for a reproduced bug or a critical path above.
- Release builds, F-Droid recipe and reproducibility are unchanged; CI
  steps (fmt, clippy, test, wasm32, deny, agent-rules) stay.

## Consequences

Faster local checks. Less protection for UI details, voice text processing,
plans, themes and converter edge cases; such regressions are found by review
and device passes and then get a targeted regression test.
