# StudyBible

A cross-platform, offline app for reading and studying the Bible.
Personal notes and reading data stay on your device; no account is required.

## Install and publication status

[Install from F-Droid](https://f-droid.org/packages/dev.studybible/).

**Dated publication evidence:** F-Droid listed **1.1.2**, added
**2026-10-29**, as recorded in
the post-release plan (архив: top/POST-RELEASE-PLAN.md). This is a historical
observation, not a live check of the latest listing or proof that this `dev`
checkout matches the installed release. That record identifies search
operators, reader updates and ZIP module-bundle import in the publication.

The development branch also contains newer comparison-pane and reader work.
Those changes are not asserted to be published or device-verified.
See comparison panes (архив: top/PLAN-COMPARISON-PANES.md) and
reader verification (архив: top/PLAN-READER-AUDIT-REPAIRS.md) for their scope and gates.
The [changelog](CHANGELOG.md) contains development notes; its historical
1.1.2 "unreleased" heading is not the publication evidence above.

## Reading and study

- **Read without distractions:** choose a book and chapter, adjust reading
  presentation, and return to your passage.
- **Compare translations:** investigate wording with inline comparison.
  The newer two-pane workspace is development work, with separate acceptance
  checks; availability depends on the installed build and translations.
- **Find a passage:** use literal search, `"exact phrase"`, `word*`, and
  `?`/in-word `*` operators; combine words with boolean `AND`/`OR`/`NOT`,
  a leading `-` negation and parentheses; narrow the search to a book or
  testament.
- **Follow a word or reference:** open Strong's entries and cross-references,
  then return to the passage. Coverage depends on installed markup and layers.
- **Keep your study offline:** save personal notes, highlights and bookmarks
  on the device. Backup/transfer is distinct from automatic multi-device sync;
  live synchronization is not promised.

## Bible and study modules

Bible texts are distributed separately from the source code. Each module has
its own license and attribution; see [module licenses](docs/MODULE-LICENSES.md).
Use the translations included with your installed build, or obtain compatible
`.sbz` modules (compressed StudyBible modules) from their publisher or the
project maintainer, subject to redistribution rights. This README does not
assert a public download catalog for every development module.

In the native app, open **Modules**, choose **Import .sb** (the picker accepts
both `.sb` and `.sbz`), and select the downloaded file. A ZIP bundle of
`.sb`/`.sbz` files can be imported with the ZIP action on the same screen.
Importing an existing module replaces that module; keep the original package
if you need to roll back. An upstream Bible file in another format is not
automatically a StudyBible module: developers can use the repository's
conversion/build tooling described in [the environment guide](docs/BUILD.md).

## System requirements

| Platform | Minimum |
|---|---|
| Android | Android 8.0 (API 26); local release verification targets arm64-v8a |
| Windows | Windows 10 (64-bit) or newer |
| Linux / macOS / iOS | Source-build targets; consult platform prerequisites, not a claim of published binaries |
| Web | Active development is paused; full native parity is a delayed backlog goal |

**Possible additional target (not supported):** under the accepted .NET 11 +
NativeAOT + AwAUI direction ([ADR 0045](docs/ADR.md#adr-0045))
the move to our own AwAUI UI stack opens one more target-candidate — HarmonyOS
NEXT — because AwAUI's upstream sources already carry a HarmonyOS backend
(`src/Mobile/AwAUI.HarmonyOS`, OHOS NDK via P/Invoke, no JNI). Candidate only:
upstream code verified by reading the sources; we have not built or run
anything for HarmonyOS and it is not a supported platform.

Web is not dropped, but new native features do not require simultaneous Web
ports or browser release gates. See [ADR 0038](docs/ADR.md#adr-0038).

## For developers

The core is Rust with a ports-and-adapters design; the UI is Flutter.
External texts belong in `STUDYBIBLE_DATA` (locally `C:\StudyBible-data`),
outside the repository. Do not commit downloaded Bible texts.

Start with [the specification and document map](docs/SPEC.md),
[decisions](docs/DECISIONS.md), [open questions](docs/OPEN-QUESTIONS.md), and
[toolchains, data and build prerequisites](docs/BUILD.md).

## Structure

| Path | Purpose |
|---|---|
| `crates/studybible-core` | Core: domain and ports |
| `crates/studybible-convert` | Module format converters (library) |
| `crates/studybible-store` | SQLite module, search, user data |
| `crates/studybible-accent` | Lexicon and stress marks for TTS |
| `apps/studybible-cli` | Console frontend (`studybible`) |
| `apps/studybible-flutter` | The app (Flutter + Rust bridge) |
| `data/` | Canon, book profiles, versifications, test fixtures |
| `docs/` | Specification, decisions (DECISIONS), ADRs, plans |

## Building

Console and core:

```
cargo build
cargo test
cargo run -p studybible-cli
```

Use official Cargo for CI, Flutter hooks and release builds.
Run the local CI from the repository root:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
```

The app lives in `apps/studybible-flutter`. From that directory, the local
Android release command is:

```powershell
flutter build apk --release --target-platform android-arm64
```

Then, from the repository root, check the native libraries' target API:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-apk-api.ps1
```

Use the [environment guide](docs/BUILD.md) for machine setup and
[Linux build instructions](docs/BUILD.md) for that target. Linux-side
builds must use the WSL ext4 checkout, not `/mnt/c`.

## License

The code is distributed under your choice of:

- MIT ([LICENSE-MIT](LICENSE-MIT))
- Apache License 2.0 ([LICENSE-APACHE](LICENSE-APACHE))

Bible texts and other data are distributed separately; each module carries
its own license and attribution.
