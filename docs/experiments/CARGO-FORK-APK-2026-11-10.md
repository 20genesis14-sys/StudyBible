# Cargo fork APK comparison (2026-11-10)

Status: experiment authorized by the owner; results pending.

## Goal

Compare the existing Windows-built arm64 release APK with an APK whose Rust
bridge is freshly built using huacnlee/cargo. This is not adoption of the fork,
a change to release tooling, or evidence of F-Droid reproducibility.

## Controls and safeguards

- Preserve the existing APK before any build. Its SHA-256 is
  `7c584ada1bfef06bc68e55f5bffb97603da2e37a611069ed1bca941bc7fab4c2`.
- Download the Windows release `v0.102.0-9` to a separate experiment directory.
  Verify the archive against the published SHA-256 before execution.
  Do not run the system-replacing installer.
- Keep official Cargo/rustup binaries, Windows user settings and WSL untouched.
  Record their hashes before and after the experiment.
- Keep the same checkout path, Rust 1.99.0, Flutter SDK, dependency locks,
  Android toolchain, release profile, arm64 target and signing configuration.
- Disable fork auto-updates and build garbage collection. Use only
  process-local settings.
- The Flutter hook invokes `rustup run <channel> cargo` and requires the
  `--target-dir` output layout. First test the fork without changing product
  source. If needed, use an experiment-only launcher that forwards non-Cargo
  rustup commands unchanged, runs the pinned fork through official rustup,
  and copies the produced library/dependency file to the hook's requested
  output directory. Record every such adaptation.
- Preserve generated Flutter build/cache trees outside the checkout before
  forcing the experimental build, then restore them afterwards. Require a
  launcher trace and fresh Rust build evidence, not a reused official library.

## Comparison

Record APK sizes and SHA-256 hashes. Compare all ZIP entry contents separately
from ZIP metadata/signatures; highlight `libstudybible_flutter_bridge.so`,
`libapp.so`, manifest, resources and DEX differences. Verify APK signatures and
native target API. If APKs differ, distinguish Rust payload differences from
packaging or ordinary rebuild differences, using an official-Cargo control
rebuild if needed. Do not infer F-Droid compatibility from a Windows-only test.

## Results

Pending.
