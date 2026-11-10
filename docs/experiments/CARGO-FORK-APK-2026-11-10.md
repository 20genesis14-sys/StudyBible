# Cargo fork APK comparison (2026-11-10)

Status: completed. The tested fork APK differs; the official control reproduces
the original APK exactly. Official release tooling remains unchanged.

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

### Preliminary run: rejected as a fork APK comparison

The unadapted launcher did invoke the pinned fork and it produced a fresh Rust
library under `C:\StudyBible\target\aarch64-linux-android\release`. However,
Flutter's stable native-assets directory outside the checkout still contained
the previous official library. The hook read that old file after the fork
ignored `--target-dir`. The resulting APK matched the original exactly, but
that match is **not** evidence that the fork produces an identical APK.

The fresh unstripped fork library was 35,503,944 bytes with SHA-256
`d0df9ef10f2176fac5d2f6b358e5c1bf7976206a85256fe96766927fd2725db6`;
the old native-assets library was 35,496,688 bytes with SHA-256
`2af42809e5d4d9aad389ddf9f6315d1718ffaabbb9cee226e2e7fd1aac3b7a5d`.

For the valid comparison, preserve and remove the old stable native-assets
directory from its normal location, invalidate the Flutter build/hook caches,
then use the launcher to copy the fork's `.so` and `.d` to the requested hook
output directory. No product source or compiler flags are changed by this
adapter. Keep a compiler log and launcher copy trace.

Flutter sanitizes the hook process environment, including `CARGO_HOME` and the
experiment mode environment variable. The effective fork cache therefore lives
under `%USERPROFILE%\.cargo\targets`, not the shell's `CARGO_HOME`. The launcher
sets auto-update suppression directly on the fork child and passes
`--config build.gc.enabled=false`; adapter selection uses a local mode file.
Both baseline and experimental builds use the same existing app hook.

### Adapted fork APK

The Windows release archive's verified SHA-256 is
`79fce48a68e86857b04c45b77157215da006d0333dc16234891aa10e930bd42c`.
The binary identifies itself as Cargo 1.101.0, huacnlee/cargo 0.102.0-9,
commit `e611c7a874df37e3a44338b6fb38993398f4bd94`. It ran through official
`rustup run 1.99.0`, with the existing release profile, NDK 28.2.13676358,
API-21 linker and the app hook's original path-remapping flags. Fork sharing
defaults remained enabled; dev-only defaults are irrelevant to this release
build. The adapter only copied artifacts and added offline/locked/verbose
Cargo options plus disabled build garbage collection.

The valid APK differs from the original:

| Artifact | Original official Cargo | Fork with output adapter |
|---|---|---|
| APK bytes | 70,801,305 | 70,801,305 |
| APK SHA-256 | `7c584ada1bfef06bc68e55f5bffb97603da2e37a611069ed1bca941bc7fab4c2` | `275cfd86dfc9891208e272b66f23a6fcbe8e848339b1005a2a81c070baf2611d` |
| Packaged bridge bytes | 22,905,328 | 22,908,544 |
| Packaged bridge SHA-256 | `06c187355ba7c823b139a835e26cbc08b04a02c5294316765a650ac578d8478c` | `b604417b886cdebe60ae8918218436aa68f0f3044a1be4b30d9d01ba11700e80` |

All 123 ZIP entries were read and hashed. Exactly one payload changed:
`lib/arm64-v8a/libstudybible_flutter_bridge.so`; the other 122 payloads,
including `libapp.so`, DEX, manifest and resources, match. Entry order matches.
Both signatures verify under APK Signature Scheme v2 using the same certificate
(SHA-256 `34be45e323246553a4f48ef75fd658017f3913d578c86b65260e20f41e360494`).
The API validator passes: the bridge targets API 21, below minSdk 26.

The difference survives Gradle's symbol stripping and is not merely a signature,
ZIP timestamp or debug-information difference. Independent `llvm-readelf`
inspection confirms changed `.text` and `.gcc_except_table` sections; section
hashes also differ for read-only data and relocation tables. The 163 dynamic
symbol records match when addresses and sizes are excluded. This is not a
runtime/device correctness test and does not identify one specific fork
optimization as the cause.

The first fork invocation produced the fork library; the adapted packaging run
reused that fork-built artifact. Its source
and copied native-assets file have the same unstripped SHA-256 recorded above.
Build timings therefore are not a fair cold-build speed comparison.

### Official control and restoration

A control rebuild used official Cargo 1.99.0 without the experimental launcher,
with fresh Flutter build/hook outputs and a fresh stable native-assets temp
directory. It produced an APK identical to the original: all 123 entry payloads
and the entire signed APK match SHA-256
`7c584ada1bfef06bc68e55f5bffb97603da2e37a611069ed1bca941bc7fab4c2`.
This rules out ordinary rebuild variation for this observed difference.

The original `build`, `.dart_tool/flutter_build`, `.dart_tool/hooks_runner`
and stable native-assets temp directories were restored. The restored
`app-release.apk` has the original SHA-256. Official Cargo/rustup/rustc binary
hashes and both dependency lockfiles match the pre-experiment snapshots.
No product source, user configuration, WSL checkout or F-Droid tooling changed.
The owner's OQ 64 working-tree addition remains uncommitted.

Experiment binaries, launcher source, build scripts, compiler evidence,
unpacked libraries, per-entry inventories and comparison reports are retained
locally under `C:\StudyBible-tools\cargo-fork-experiment-20261110`.
Fork build caches remain separate from official build intermediates; they were
not globally activated. User-facing APK copies are under the ignored local
directory `C:\StudyBible\tmp\cargo-fork-20261110`.

## Conclusion

Do not mix this fork/version/configuration with the official release toolchain
when expecting byte-identical APKs. The test compares official Cargo 1.99.0
with a fork based on Cargo 1.101.0 using the same Rust 1.99.0 compiler; it does
not isolate a single optimization or establish that every fork configuration
must differ. The fixed output-directory behavior also needs adaptation for our
Flutter hook and can silently package stale libraries without it.

Keep official Cargo for releases and F-Droid. This Windows experiment is not
`fdroid verify`, not a Linux reproducibility test and not device acceptance.
The successful signature/API/export checks do not prove runtime equivalence.
