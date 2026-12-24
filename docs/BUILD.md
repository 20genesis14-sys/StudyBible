# StudyBible — build, environment and branching

Merged 2026-12-20 from BUILD-LINUX.md, ENVIRONMENT.md and BRANCHING.md.
Sections: **1** toolchain layout and local quirks of the working machines
(Windows, WSL, Linux); **2** the Linux reproduction recipe (build, run,
measurement method, results of 2026-10-08); **3** branches, releases and
feature flags. Decisions behind this file: ADR 0036 (development Cargo fork),
ADR 0011 (local CI), ADR 0038 (web in backlog).

# 1. Environment and toolchains

Toolchain paths and local quirks of the working machine.

### Layout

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

### Quirks

#### Rust development versus releases

Use the explicit Windows `cargo-dev` command for direct Rust development
(ADR 0036). Ordinary `cargo`, CI, Flutter native-assets builds, release APKs
and F-Droid continue using official Cargo. Windows development setup does not
change WSL. Do not copy development-built libraries into a release.

The pinned fork executable is
`C:\StudyBible-tools\cargo-fork\0.102.0-9\cargo.exe`; executable SHA-256:
`5f271e25bf2a8ae1c864812466dfbc81d1aaa81e3255197099383239b4430925`.
The verified release archive and experiment are recorded in
archive: `experiments/CARGO-FORK-APK-2026-11-10.md` ([HISTORY.md](HISTORY.md)).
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

#### Existing machine quirks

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

### WSL layout (F-Droid / Linux builds)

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

### APK signing — one key everywhere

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

### External data (`STUDYBIBLE_DATA`)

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

## .NET 11 + NativeAOT port (Stage 2+)

The migrated solution lives in `dotnet/`:

```bash
dotnet build dotnet/StudyBible.slnx -c Release          # 0 warnings, 0 errors (Stage 2)
dotnet test dotnet/StudyBible.slnx -c Release           # 190 passed at Stage 2 (2026-12-20)
dotnet publish dotnet/src/StudyBible.Headless -c Release -r linux-x64 -p:PublishAot=true
dotnet publish dotnet/src/StudyBible.Headless -c Release -r linux-bionic-arm64 -p:PublishAot=true
```

Expect 0 `IL2xxx`/`IL3xxx` publish warnings on both RIDs. Device runs use
PKJ110 over adb; the Stage 2 verification journals are archived (see
[HISTORY.md](HISTORY.md)). The Linux Flutter recipe below still applies to the
shipped v1.x app.

### userdata oracle (OQ 79)

`UserDataFlutterOracleTests` compares the .NET `UserData.ExportZip` against the
Rust export of the same Flutter database, row by row. Either input is real user
data, so neither is in the repository.

- Base: a personal copy of the production Flutter `userdata.db`
  (`/home/ged300/StudyBible-data/userdata.db` on the owner's machine); the test
  reads `STUDYBIBLE_FLUTTER_USERDATA` or that path and always copies the database
  (with its `-wal`/`-shm` companions) into a temp directory before opening it.
- Oracle zip: produced by `crates/ud-oracle` (workspace member, not shipped)
  from an independent copy of the same database:

  ```bash
  mkdir -p .empryo/tmp/userdata-work
  cp /home/ged300/StudyBible-data/userdata.db     .empryo/tmp/userdata-work/rust-run.db
  cp /home/ged300/StudyBible-data/userdata.db-wal .empryo/tmp/userdata-work/rust-run.db-wal  # if present
  cp /home/ged300/StudyBible-data/userdata.db-shm .empryo/tmp/userdata-work/rust-run.db-shm  # if present
  cargo run -p ud-oracle -- .empryo/tmp/userdata-work/rust-run.db .empryo/tmp/userdata-work/rust-export.zip
  ```

  The test looks for `STUDYBIBLE_RUST_ORACLE_ZIP` or
  `.empryo/tmp/userdata-work/rust-export.zip` in the checkout it runs in, so a
  fresh worktree needs its own export (the export of the same fixture is
  byte-identical between runs).
- Without the base, the test no-ops (nothing to compare). With the base but no
  oracle zip it also no-ops, so a clone without the oracle stays green; set
  `STUDYBIBLE_RUST_ORACLE_REQUIRED=1` to make a missing oracle a failure carrying
  the recipe above.

The reader app shell (Stage 3, `StudyBible.AppHost`, AwAUI windowed host):

```bash
dotnet build   dotnet/src/StudyBible.AppHost/StudyBible.AppHost.csproj -c Release
dotnet publish dotnet/src/StudyBible.AppHost/StudyBible.AppHost.csproj -r linux-x64 -c Release
# windowed run on a headless box (Xvfb) or a real X11 session:
#   --software forces the software raster, no flag uses the GPU path (GLES);
#   --dark starts in the dark theme.
```

Raw `-r linux-bionic-arm64` publish of an AOT project fails on SDK 11.0.100 with
`The PrivateSdkAssemblies ItemGroup is required for _ComputeAssembliesToCompileToNative`:
the SDK maps the NativeAOT runtime pack of `linux-bionic-*` to the glibc
`microsoft.netcore.app.runtime.nativeaot.linux-arm64` pack, which has no
`runtimes/linux-bionic-arm64` assets, and tries to link with the host clang
instead of the Android NDK. The same failure reproduces on `StudyBible.Headless`
and on an empty AOT console project (open question 87). Until it is fixed, pass
the six properties explicitly:

```bash
NDK=~/Android/Sdk/ndk/28.2.13676358/toolchains/llvm/prebuilt/linux-x86_64
P=~/.nuget/packages/microsoft.netcore.app.runtime.nativeaot.linux-bionic-arm64/11.0.0/runtimes/linux-bionic-arm64
dotnet publish dotnet/src/StudyBible.AppHost/StudyBible.AppHost.csproj -r linux-bionic-arm64 -c Release \
  -p:IlcSdkPath=$P/native/ -p:IlcFrameworkPath=$P/lib/ -p:IlcFrameworkNativePath=$P/native/ \
  -p:CppCompilerAndLinker=$NDK/bin/clang++ -p:SysRoot=$NDK/sysroot -p:ObjCopyName=$NDK/bin/llvm-objcopy
```

That produces an Android 24 aarch64 (bionic) NativeAOT ELF with 0 IL warnings.

### Android host (`StudyBible.AppHost.Android`, Stage 3 M1b)

The Android app is a sibling project, not a target of `dotnet/StudyBible.slnx`;
the desktop solution never needs the android workload.

```bash
# JDK 17 is the only JDK on this box while net11.0-android defaults to 21 (XA0031).
# Since 2026-12-24 the pin lives in the csproj itself
# (<MinimumSupportedJavaVersion>17.0</MinimumSupportedJavaVersion>), so plain commands
# and Kapsel builds all get it. In checkouts/branches OLDER than that pin (no
# MinimumSupportedJavaVersion in the csproj) keep passing
# -p:MinimumSupportedJavaVersion=17.0 explicitly on every build and publish.
dotnet build   dotnet/src/StudyBible.AppHost.Android/StudyBible.AppHost.Android.csproj -c Release
dotnet publish dotnet/src/StudyBible.AppHost.Android/StudyBible.AppHost.Android.csproj -c Release \
  -r android-arm64 -p:PublishAot=true
# -> bin/Release/net11.0-android/android-arm64/publish/dev.studybible.reader-Signed.apk (15 454 855 B / 14.7 MiB in the Stage 5 Kapsel release build 2026-12-24 — down from 24 457 878 B after the Stage 3 Exit start fix 839626a, mostly the slim onnxruntime of the owner decision 2026-12-22)
```

Install and start on PKJ110 (unlock the screen first — `pm install` hangs behind a
locked screen; the activity name differs between CoreCLR and NativeAOT, so resolve
it):

```bash
adb -s b2656e6b shell input keyevent 224
adb -s b2656e6b push <apk> /data/local/tmp/reader.apk
adb -s b2656e6b shell pm install -r /data/local/tmp/reader.apk
adb -s b2656e6b shell am start -n "$(adb -s b2656e6b shell cmd package resolve-activity --brief dev.studybible.reader | tail -1 | tr -d '\r')"
adb -s b2656e6b exec-out screencap -p > shot.png
adb -s b2656e6b shell dumpsys meminfo dev.studybible.reader | grep -E "TOTAL PSS|TOTAL RSS"
```

Data on the device lives in the app's external files directory
(`/sdcard/Android/data/dev.studybible.reader/files`, no storage permission); the
host exports it as `STUDYBIBLE_DATA`, so modules go into `.../files/modules`:

```bash
adb -s b2656e6b push /home/ged300/StudyBible-data/modules/russyn.sb /sdcard/Android/data/dev.studybible.reader/files/modules/
```

Measured on PKJ110 (2026-12-20, M1b shell): cold start 319 ms to the first frame, PSS
120 188 KB (117 MiB) with one translation present, 0 publish IL warnings. The
Stage 3 Exit pass (2026-12-21) installed the host on PKJ110: the first APK
(23 360 150 B) force-closed at launch because `MainActivity` never called
`ReaderSession.Start`; fixed in commit `839626a` (one call per process after
`PrepareDataDirectory`), rebuilt APK 24 457 878 B (23.3 MiB), 0 IL warnings,
and the device pass was taken (screens `.empryo/tmp/m8/shots-device/`, cold
start 161 ms median, PSS 123.3 MiB with one translation; see DECISIONS
"Migration Stage 3 — Exit").

### csharpc (2026-12-24, 0.2.0-alpha.2736, ab6f01f9)

The working strict path for `StudyBible.AppHost` with AwAUI 0.3.16 is through
csc's IL output (exit 0, 0 warnings / 0 errors, ~90 s, binary 35 229 120 B;
peak RSS ~3.7 GiB — on a 15 GiB machine do not run several such compiles in
parallel):

```sh
dotnet build dotnet/src/StudyBible.AppHost/StudyBible.AppHost.csproj -c Release
csharpc -c Release dotnet/src/StudyBible.AppHost/bin/Release/net11.0/StudyBible.AppHost.dll -o out
```

Limitations:

- Standalone `csharpc <csproj>` fails with `CS8034` on `AwAUI.Router.Generator.dll`
  at AwAUI 0.3.16: the native standalone csharpc cannot dynamically load a
  third-party Roslyn source generator (upstream #990). Workarounds: the IL input
  above or `Csharpc.Sdk`.
- `Csharpc.Sdk` / `PublishCsharpc=true` currently fails with
  `CSLLVM0001: Nullable<T>.get_HasValue` at `Div.cs:20,48` (upstream #1175).
- csharpc does not accept `.slnx` (`CS1525`); the test project fails with the
  same `CS8034`; a library project produces a `.so` without an entry point
  (a root / export is needed).
- Full check report: `.empryo/tmp/csharpc-check7/REPORT.md`.

### Desktop renderer / Vulkan (2026-12-24)

`UseGpuRenderer(true)` (launch without `--software`) on Linux/X11 selects
OpenGL ES by default (Mesa, Intel Iris Xe), even with `AwAUI.Rhi.Vulkan`
referenced by the project. Hardware Vulkan on Intel Iris Xe works when selected
explicitly:

```sh
AWAUI_RENDERER=vulkan \
AWAUI_VULKAN_LIBRARY=/lib64/libvulkan.so.1 \
VK_ICD_FILENAMES=/usr/share/vulkan/icd.d/intel_icd.x86_64.json \
./out
```

With `AWAUI_LINUX_LOG` the log shows
`renderer: Vulkan device 'Intel(R) Iris(R) Xe Graphics (ADL GT2)'`; the process
maps contain only `libvulkan*`, no GLES/EGL, and the window stays stable.
Without `AWAUI_RENDERER=vulkan` it remains GLES. This is AwAUI's backend
selection policy, not a csharpc bug; recorded here rather than as an issue.

# 2. Building and testing the Linux version (Flutter + Rust, 2026-10-08)

Test run date: 2026-10-08.

### 1. Environment used for building and testing

| Component | Value |
|---|---|
| OS | Ubuntu 22.04.5 LTS (jammy), kernel Linux 6.8.0-1061-aws x86_64 |
| Desktop | KDE Plasma, X11, 3200×2400 display (Wayland not required) |
| glibc | 2.35 |
| Flutter SDK | 3.47.6 (framework rev 5fc346839b, Dart 3.13.5) — same as the project |
| Rust | cargo/rustc 1.97.1 (needed for the native_toolchain_rust bridge) |
| clang | 14.0.0 (from the Ubuntu repository) |
| cmake | 3.22.1, ninja 1.10.1, pkg-config 0.29.2 |
| gtk | libgtk-3-dev 3.24.33 |
| gstreamer | libgstreamer1.0-dev 1.20.3, libgstreamer-plugins-base1.0-dev 1.20.1 (needed by audioplayers_linux) |
| other dev packages | libblkid-dev 2.37.2, liblzma-dev 5.2.5, libstdc++-12-dev 12.3.0 |
| python3 | 3.10 (for measurement scripts) |

### 2. Installing dependencies (Ubuntu/Debian)

```bash
sudo apt-get update
sudo apt-get install -y cmake ninja-build clang pkg-config \
    libgtk-3-dev libblkid-dev liblzma-dev libstdc++-12-dev \
    libgstreamer1.0-dev libgstreamer-plugins-base1.0-dev
```

Also required: Flutter SDK 3.47.6 (unpacked, on PATH or called directly)
and an installed Rust toolchain (rustup, stable — we had 1.97.1): the
Flutter command itself pulls `native_toolchain_rust` and builds
`libstudybible_flutter_bridge.so` from the crate.

### 3. Data

```bash
export STUDYBIBLE_DATA=/path/to/StudyBible-data   # directory with modules/*.sb and userdata.db
```

Modules live in `$STUDYBIBLE_DATA/modules/*.sb` (russyn, int_en,
comm-henry, oshb were used).

### 4. Build

```bash
cd StudyBible/apps/studybible-flutter
STUDYBIBLE_DATA=/path/to/StudyBible-data flutter build linux --release
```

Built binary: `build/linux/x64/release/intermediates_do_not_run/studybible`.
Notes:
- `ninja install` in the project hard-installs into `/usr/local` (no prefix
  choice). To avoid touching the system — install the bundle into a
  directory:
  ```bash
  cd build/linux/x64/release
  DESTDIR=$HOME/sb_linux ninja install
  # produces $HOME/sb_linux/usr/local/{studybible, lib/, data/}
  ```

### 5. Run

```bash
cd $HOME/sb_linux/usr/local
DISPLAY=:0 STUDYBIBLE_DATA=/path/to/StudyBible-data LD_LIBRARY_PATH=lib ./studybible
```

Renderer — Impeller (OpenGL ES via GTK). The `dbind-WARNING AT-SPI`
warnings are harmless (no a11y bus).

For profile measurements instead of release:
```bash
cd StudyBible/apps/studybible-flutter
DISPLAY=:0 STUDYBIBLE_DATA=/path/to/StudyBible-data flutter run -d linux --profile
## output contains "A Dart VM Service ... at: http://127.0.0.1:PORT/<token>/"
```

### 6. How it was measured

- **Cold start**: launch the release binary, timer until the window
  appears (`wmctrl -l`), 3 runs → 0.64–0.65 s.
- **Scroll frames**: profile mode, connect to VM Service over WebSocket,
  subscribe to the `Timeline` stream, collect b/e event pairs `Frame`
  (script `tools/collect_frames.py <ws_url> <sec> <out>`). Scrolling —
  `xdotool click 5/4` at the window center (~1 wheel click / 350 ms),
  ~80 scroll events total.
- **Search**: search field → "милости" → Enter, time until the result
  list renders.
- **Weak CPU**: `cpulimit -p <pid> -l 30` (30 % of one core) — observing
  responsiveness.
- Window UI control: `wmctrl` (maximize), `xdotool` (clicks/scroll;
  real coordinates = screenshot coordinates × 3.125 on a 3200×2400
  display).

### 7. Results (duplicates REPORT_linux.md)

| Metric | Value | Limit |
|---|---|---|
| Cold start to window | 0.64–0.65 s | — |
| Reading Ps 118, scroll | frame p50 10.0 ms, p90 19.8, max 34.8 (~60 fps) | smoothness |
| Inline comparison (RUSSYN+OSHB) | p50 19.2 ms, p90 33.6, max 64.8 | ~30–50 fps on jumps |
| Search "милости" | instant | ≤200 ms |
| Weak CPU (30 % of a core) | UI loses responsiveness, no crashes | — |

All limits № 11/№ 22 met. Inline comparison is the heaviest view (same
reason: the whole chapter in one Column without virtualization); not
critical on desktop.

# 3. Branches, releases and feature flags

Two permanent branches + temporary feature branches + feature flags for
long work.

```
main ────●─────────────●───   releases + tags only (v1.0.1, v1.1…)
          \           ↑
dev  ──────●──●──●──●─┘       all current work
              ↑    ↑
feature/… ───┘    └── short branches per task (days, not months)
```

### Rules

- **main** — only verified code. Merged from `dev` at release + tag `vX.Y.Z`.
- **dev** — the working branch: fixes, features, 1.0.x/1.1.
- **feature/…** or **fix/…** — a room for one task. Dies after merge.
- **hotfix** — a branch off `main`, merged into `main` AND `dev` (so it is
  not lost).
- No permanent "experimental": long work lands in `dev` in pieces behind
  a flag.

### Commands by heart

```powershell
git switch dev                       # stand on the working branch
git switch -c feature/task-name      # create a room
## …code, commits…
git switch dev && git merge feature/task-name   # merge it
git branch -d feature/task-name      # tear down the room
```

Release:
```powershell
git switch main && git merge dev
git tag -a vX.Y.Z -m 'Release X.Y.Z' && git push --tags
```

### Feature flag = "a switch in code"

```dart
const bool kColumnCompareEnabled = false;   // unfinished is hidden
if (kColumnCompareEnabled) { /* button/screen */ }
```

Lets you merge big work into `dev` in pieces — the code is there,
the user does not see it. Ready → `false` becomes `true`.
After stabilization the `if` and dead code are removed (the flag is
temporary).

### What goes where

| Task | Where |
|---|---|
| Fix, text, button | straight into `dev` |
| Days of work / risk | `feature/…` |
| Weeks+ (format v2, studybible-text) | `feature/…` in pieces + flag in `dev` |
| Urgent bug in a released version | `hotfix/…` off `main` |
