# Environment

Toolchain paths and local quirks of the working machine.

## Layout

- The Windows checkout, data and tools live on drive `C:`:
  repo `C:\StudyBible`, data `C:\StudyBible-data`, tools `C:\StudyBible-tools`.
- Windows; Rust 1.99.0 (cargo, rustup installed).
- Flutter SDK 3.47.6 — `C:\StudyBible-tools\flutter` (not in PATH, call
  `C:\StudyBible-tools\flutter\bin\flutter`); Android SDK —
  `C:\StudyBible-tools\android-sdk`.
- Python — `C:\Users\Ольга\AppData\Local\Programs\Python\Python311\python.exe`
  (the `python` command does not work — Microsoft Store alias).
- Git 2.55.0 (`C:\Program Files\Git\cmd\git.exe`). Already-open shells may
  have a stale PATH — re-read it from the registry or open a new shell.
- User tool variables: `CARGO_HOME=C:\StudyBible-tools\cargo`,
  `RUSTUP_HOME=C:\StudyBible-tools\rustup`; the user PATH includes
  `C:\StudyBible-tools\cargo\bin`. Restart existing terminals after migration.
- Flutter's persisted SDK setting takes precedence over `ANDROID_HOME`.
  After moving the tools, set it with
  `C:\StudyBible-tools\flutter\bin\flutter config --android-sdk C:\StudyBible-tools\android-sdk`.
  Update the ignored `android/local.properties` and `android/key.properties`
  paths as well. Old-drive caches are not active build inputs; do not delete
  them as part of a path-only migration.
- Windows C++ toolchain files live at `C:\StudyBible-tools\VS` (Visual Studio
  Build Tools 2022). Moving the files alone does not update Visual Studio
  discovery. On 2026-11-10, the owner authorized repair of the stale instance
  paths after `flutter build windows` reported no suitable toolchain.
  Back up instance metadata before changing paths; retain the local copies in
  `C:\StudyBible-tools\vs-path-repair-20261110`, then verify `vswhere`, Flutter
  discovery and an actual release build. Do not change unrelated installations.
  Repair evidence: only the stale VS path strings in `state.json` for instances
  `5274ee7a` / `ded7f1d4` and `ded7f1d4/state.ngen.json` were changed.
  `vswhere` now reports both as complete/launchable and `flutter doctor -v`
  recognizes the C++ toolchain at the new path.
  `flutter build windows --release --no-pub` then passed with official Cargo
  1.99.0. The executable is
  `apps/studybible-flutter/build/windows/x64/runner/Release/studybible.exe`;
  keep the complete Release directory, including DLLs and `data`, together.
  The bridge DLL and native-assets manifest were checked. This build is not
  evidence of visual, accessibility, upgrade or performance acceptance.

## Quirks

### Rust development versus releases

Use the explicit Windows `cargo-dev` command for direct Rust development
(ADR 0036). Ordinary `cargo`, CI, Flutter native-assets builds, release APKs
and F-Droid continue using official Cargo. Windows development setup does not
change WSL. Do not copy development-built libraries into a release.

The pinned fork executable is
`C:\StudyBible-tools\cargo-fork\0.102.0-9\cargo.exe`; executable SHA-256:
`5f271e25bf2a8ae1c864812466dfbc81d1aaa81e3255197099383239b4430925`.
The verified release archive and experiment are recorded in
[experiments/CARGO-FORK-APK-2026-11-10.md](experiments/CARGO-FORK-APK-2026-11-10.md).
Do not use the upstream proxy-replacing installer.

`C:\StudyBible-tools\cargo\bin\cargo-dev.cmd` forwards to the repository's
`scripts/cargo-dev.ps1`; the existing PATH already includes that directory.
Without the local launcher, run the script directly:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\StudyBible\scripts\cargo-dev.ps1 --version
cargo-dev check --workspace
cargo-dev test -p studybible-core --lib
cargo-dev clippy -p studybible-core --all-targets -- -D warnings
```

The wrapper runs from the workspace root with official rustup and the Rust
version pinned in `apps/studybible-flutter/rust/rust-toolchain.toml`.
Shared caching is enabled; auto-updates and automatic build garbage collection
are disabled. It rejects release/custom profiles, target-directory overrides
and non-development commands. It restores the caller's environment/directory.
It does not switch Flutter debug builds to the fork.

Verify the installed wrapper with
`powershell -NoProfile -ExecutionPolicy Bypass -File C:\StudyBible\scripts\test-cargo-dev.ps1`.
This local integration check requires the pinned fork installation; it is not
added to portable official-Cargo CI.

### Existing machine quirks

- Default shell (bash) — WSL Git Bash; run Windows builds and checks in
  PowerShell.
- Save `.ps1` scripts with Cyrillic as UTF-8 with BOM: Windows PowerShell 5
  otherwise reads them as ANSI.
- Build Flutter with isolated caches:
  `PUB_CACHE=C:\StudyBible-tools\pub-cache`,
  `GRADLE_USER_HOME=C:\StudyBible-tools\gradle-home`.
  This is not cosmetic: the user profile path `C:\Users\Ольга` contains
  Cyrillic, and Gradle-invoked `ninja -C` fails to `chdir` into it —
  plugin CMake steps (e.g. `jni`) die with
  `ninja: fatal: chdir ... No such file or directory`. Without
  `PUB_CACHE` the build silently falls back to
  `C:\Users\Ольга\AppData\Local\Pub\Cache` and hits exactly that.
  Emergency workaround if the env var is missing: junction
  `mklink /J C:\pcache <default pub cache>` and `PUB_CACHE=C:\pcache`.
- CI prerequisites: `rustup target add wasm32-unknown-unknown`,
  `cargo install cargo-deny --locked`.

## WSL layout (F-Droid / Linux builds)

The `Ubuntu` distro lives on `C:` (`C:\WSL\Ubuntu`, ext4.vhdx) — everything
inside `~` is physically on `C:` but accessed as native ext4, avoiding the
`/mnt/c` (9p/DrvFs) penalty on metadata-heavy work.
The earlier host-mount timing predates the drive migration and is not a
measurement of the current layout.

- `~/StudyBible` — second checkout of the repo in ext4;
  `origin = file:///mnt/c/StudyBible`, sync via `git fetch` + checkout.
  `C:\StudyBible` stays the master copy for Windows tools.
- `/home/vagrant/build/dev.studybible` — **canonical** F-Droid `--on-server`
  checkout path (F-Droid's CI and buildserver run `fdroid build` from
  `/home/vagrant`, baking `file:///home/vagrant/build/dev.studybible/...`
  into `libapp.so`); reference APKs for GitHub Releases must be built here
  with `PUB_CACHE=/home/vagrant/build/dev.studybible/apps/studybible-flutter/.pub-cache`
  and signed with `apksigner sign --alignment-preserved --v1-signing-enabled false`.
  `/home/vagrant/fdroiddata` is the local `fdroid` workspace.
- `~/fdroid-fork` — fdroiddata fork for the upstream MR (GitHub-source
  recipe with `binary:` + `AllowedAPKSigningKeys`).
- `~/flutter` — Flutter SDK checkout at tag `3.47.6` (= `5fc346839b`),
  used by F-Droid builds (srclib `flutter@stable` + `checkout -f` of the
  `flutter-version` pin from `.github/workflows/release.yml`) and Linux
  builds.
- `~/Android/Sdk` — Android SDK + NDK 28.2 inside ext4; rustup 1.99.0 in
  `~/.cargo`.
- `C:\StudyBible-fdroid` — **outdated** copy of an old local-repo
  fdroiddata; kept as backup, do not build from it.
- `fdroid verify`: downloads go to `f-droid.org` by default; for local
  comparison copy reference APKs to `tmp/<name>.apk` and run
  `fdroid verify --reuse-remote-apk`.
- Rule of thumb: sources, build trees and caches inside ext4 (`~` or
  `/home/vagrant`); `/mnt/c` only for inputs and exported artifacts.

## APK signing — one key everywhere

Every build (release **and** debug) is signed with the same release
key so any APK installs over any other:

- Keystore (not in git): Windows `C:\StudyBible-tools\keys\studybible-release.jks`,
  WSL copy `~/StudyBible-keys/studybible-release.jks`.
- `android/key.properties` (gitignored, per machine): Windows
  `storeFile=C:/StudyBible-tools/keys/...`, WSL
  `~/StudyBible/apps/studybible-flutter/android/key.properties` with
  `storeFile=/home/gedeon/StudyBible-keys/...`; same passwords/alias
  on both.
- `build.gradle.kts`: `debug` and `release` build types both use the
  `release` signingConfig when `key.properties` exists; without the
  file release falls back to the debug key (foreign machines, CI).
- F-Droid `fdroid verify` builds run without key.properties — the
  signature is injected by `apksigcopier` at verification, as usual.

## External data (`STUDYBIBLE_DATA`)

`C:\StudyBible-data`.
The directory is deliberately outside the repository: Bible texts must
not be published on GitHub together with the code.

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\fetch-data.ps1        # download and verify SHA-256
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\fetch-data.ps1 -Pin   # re-pin hashes after a source update
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-data.ps1        # verify contents
```

In the repo: `data/canon/canon-66-knig.md` — the original canon list
from the user; `data/profiles/` — book and deuterocanonical profiles;
`data/versification/` — Paratext files (MIT); `data/tests/` — test
fixtures. Checks — `crates/studybible-convert/tests/stage0_fixtures.rs`;
text-based checks are skipped (SKIPPED) when the data directory is absent.
