# ADR 0036 — development-only Cargo fork

Date: 2026-11-10. Status: accepted by owner.

## Context

The [APK experiment](../experiments/CARGO-FORK-APK-2026-11-10.md) found that
huacnlee/cargo 0.102.0-9 changes the native bridge bytes while a clean official
Cargo rebuild reproduces the original signed APK. Its fixed target directory
also conflicts with Flutter's native-assets hook. The owner chose the fork
for development and official Cargo for releases and F-Droid.

## Decision

- Keep ordinary `cargo`, rustup toolchain binaries, CI, Flutter hooks and
  release/F-Droid commands official. Do not replace proxies or add the fork
  directory to the user/system PATH.
- Provide `scripts/cargo-dev.ps1` for explicit Rust development commands in
  this workspace. A local `cargo-dev.cmd` in the existing official Cargo bin
  directory forwards to it without changing PATH.
- Install the checksum-verified Windows fork 0.102.0-9 under
  `C:\StudyBible-tools\cargo-fork\0.102.0-9`. Pin its binary hash. Use official
  rustup and the app's pinned Rust toolchain, not an upgraded compiler.
- Disable fork auto-updates. Initially disable its automatic garbage
  collection so adoption cannot silently remove existing build outputs.
  Shared build caching remains active. Do not claim measured speed savings.
- Limit the wrapper to development/inspection commands. Reject release and
  custom profiles, unsupported commands and target-directory overrides.
  Restore the caller's environment and working directory afterwards.
- Do not use the experimental rustup launcher/output adapter for normal
  development. `cargo-dev` applies to direct Rust work; `flutter run/build`
  still uses the official native-assets pipeline, including debug builds.
- Never copy fork-built native libraries into release or F-Droid outputs.
  WSL is unchanged; Windows setup is not a machine-wide or Linux migration.

## Verification

Exercise version reporting, actual workspace check/test/Clippy commands,
argument forwarding and nonzero exits. Check rejected release/profile/target
options and unsupported commands. Verify caller-state restoration, unchanged
official binary/APK hashes, unchanged CI/release files and the independent
ordinary `cargo` version.

Verified on Windows 2026-11-10:

- `cargo-dev check --workspace` passed; the newer Cargo reports an unused
  `serde_json` dependency in `studybible-convert`. No dependency was removed.
- `cargo-dev test -p studybible-core --lib -- --test-threads=2`: 7 passed.
- `cargo-dev clippy -p studybible-core --all-targets -- -D warnings` passed.
- `scripts/test-cargo-dev.ps1` passed: version/launcher routing, rejected
  release/profile/directory/unsupported options, error-code forwarding and
  caller environment/directory restoration after success and failure.
- Official binary hashes and the existing release APK hash are unchanged.
  Ordinary Cargo still reports 1.99.0. CI, release workflow and Flutter hooks
  are unchanged; no new APK or F-Droid build was needed for this routing setup.
