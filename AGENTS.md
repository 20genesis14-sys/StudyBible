# AGENTS.md

## Working rules

- Two local repositories: `C:\StudyBible` (working, candidate for
  GitHub) and `C:\StudyBible-priv` (private copy).
  **Never touch `C:\StudyBible-priv`** — do not read, write,
  or run commands there — except on an explicit user command for a
  specific action.

- All planned changes are written to documents first, then made in code.
- On any change to decisions, architecture or scope, update:
  - `docs/SPEC.md` and the relevant `docs/` section;
  - `docs/ROADMAP.md` (local only — never push it) and `docs/OPEN-QUESTIONS.md`;
  - a new or changed ADR in `docs/adr/`;
  - `docs/DECISIONS.md` — the source of truth for decisions.
- Do not start coding without an explicit user command.
- `unsafe` is allowed when justified; every block needs a `// SAFETY:` comment (clippy checks).
- Commit after each completed step; broad changes — per directory
  (`docs/`, root, `data/`, `apps/`…), so GitHub shows a readable
  message per path.
- CI is the local script `scripts/ci.ps1`.
- Navigation in `ReadingScreen`: bare `Navigator.pop`/`maybePop`/
  `pushReplacement` is forbidden — `PopScope(canPop: false)` swallows
  them silently. All intentional route exits go through `_popRoute()`.
  Two back semantics are named and kept separate: `_stackBack()`
  (position history — system gesture, Alt+←/→, mouse X1/X2) and
  `_hierarchyBack()` (strictly up: chapter → chapter grid → book grid —
  the AppBar arrow only).
- Documentation is English-only (owner decision 2026-11-05, ADR 0033).
  Do not create Russian mirrors or language-switch links. Remove `.ru.md`
  / `-ru.md` duplicates only when an original exists; preserve standalone
  documents, app localization, source quotations and Russian module data.
  New documentation text is English; existing historical passages are not
  implicitly scheduled for translation. `docs/ROADMAP.md` stays local-only.
- The agent harness improves through the loop in
  `docs/AGENT-HARNESS.md` (ADR 0031): mechanical rules live in
  `scripts/check-agent-rules.ps1` (a `ci.ps1` step; a `// nav:` line
  comment is a reviewable exemption), behavioral probes run on frozen
  cards in `evals/`.

## Source of decisions

`docs/DECISIONS.md` is the source of truth; the full document map lives
in `docs/SPEC.md` — do not duplicate it here.

## Verification

Direct Rust development uses `cargo-dev` (`scripts/cargo-dev.ps1`, ADR 0036).
Ordinary `cargo`, CI, Flutter hooks, release APKs and F-Droid stay official.
Never replace Cargo/rustup proxies or reuse fork-built libraries in releases.
The Windows dev wrapper does not change Flutter debug builds or WSL.

```
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
```

Steps: fmt, clippy (`-D warnings`), test, `cargo check` of the core for
`wasm32-unknown-unknown`, `cargo deny check`, agent-rules
(`check-agent-rules.ps1`) — prerequisites and build
variables are in `docs/ENVIRONMENT.md`.
APK builds — only arm64-v8a (the user tests on his device):
`flutter build apk --release --target-platform android-arm64`.
After building an APK check the native libraries' target API:
`powershell -NoProfile -ExecutionPolicy Bypass -File scripts\check-apk-api.ps1`
(the bridge must not exceed minSdk).
In the core, clippy forbids `std::fs` and `std::thread::sleep`
(`crates/studybible-core/clippy.toml`).

Flutter changes (app dir `apps/studybible-flutter`):
`C:\StudyBible-tools\flutter\bin\flutter analyze`; bridge tests need
`STUDYBIBLE_DATA=C:\StudyBible-data`.

## Data

External texts (translations, modules) live outside the repo in
`STUDYBIBLE_DATA` (`C:\StudyBible-data`) — never commit them.
Fetch/verify commands and the `data/` layout: `docs/ENVIRONMENT.md`.

## Environment

Toolchain paths and machine quirks — `docs/ENVIRONMENT.md`.

## WSL builds — permanent rule

All Linux-side work (F-Droid builds/verifies, `flutter build linux`,
heavy git/file operations) runs **inside the WSL ext4 filesystem**,
never over `/mnt/c` (9p — tens of times slower on metadata):

- Checkout and build from `~/StudyBible` in the Ubuntu distro
  (origin `file:///mnt/c/StudyBible`; sync via `git fetch` + checkout).
  `C:\StudyBible` remains the master copy.
- F-Droid workdir is `/home/vagrant/fdroiddata` (canonical path,
  mirrors the buildserver — required for `fdroid verify` parity).
- `C:\StudyBible-fdroid` is an outdated copy — do not build from it.
- `/mnt/c` is used only for inputs and exporting artifacts
  (e.g. `C:\StudyBible-dist`).
- Full layout and `fdroid verify` specifics: `docs/ENVIRONMENT.md`
  («WSL layout»).
