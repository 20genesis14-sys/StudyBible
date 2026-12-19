# M7 — End-to-end android-arm64 pipeline: the NativeAOT app reads and renders a chapter on device

Date: 2026-12-20. Branch: mito/net-core. Status: **pipeline proven** (the phase-one render artifacts are drafts, see "Two phases").

## Result

The published NativeAOT application `StudyBible.Headless` (linux-bionic-arm64) was executed on a real
Android device **PKJ110, Android 17**: it read Ruth 1 and Genesis 1 from `russyn` and rendered PNGs.
All pipeline self-checks passed on device: `RENDER-RESULT: ALL-PASS`, exit 0 for both chapters.

## android vs linux equivalence evidence

| Check | Result |
|---|---|
| layout TSV Ruth 1: android vs linux-x64 | **byte-identical** (diff empty) |
| layout TSV Genesis 1: android vs linux-x64 | **byte-identical** |
| PNG Ruth 1: pixel-diff (ImageChops) | **0 differing pixels out of 1,661,600** (800×2077), max diff level 0 |
| PNG Genesis 1: pixel-diff | **0 differing pixels out of 1,899,200** (800×2374) |
| sha256 of the PNG files | differ — the PNG encoder emits a different byte stream for identical pixels; the pixel-diff, not the file hash, is the proof |

Shaping is guaranteed identical: skia/HarfBuzzSharp — the same sources compiled by AwAUI
for both platforms; the layout dumps confirm it byte-for-byte.

Artifacts: `.empryo/tmp/stage1-shared/m7/android-{ruth,gen}-ch1.{png,tsv}` + runlogs,
linux references in `.empryo/tmp/stage1-shared/m6/`.

## linux-bionic-arm64 toolchain

- Publish: `dotnet publish -c Release -r linux-bionic-arm64 -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true`
  with `PATH`/`ANDROID_NDK_ROOT` pointing at NDK 28.2.13676358 (`toolchains/llvm/prebuilt/linux-x86_64/bin`).
  The flags are needed because linux-bionic is an unsupported cross-target and the runtime pack is taken from the host.
- IL warnings during publish: **0** (grep of the log).
- Binary size: 19,873,192 bytes.

## Three platform defects found and their solutions

### 1. SQLitePCLRaw: glibc build instead of bionic (root cause of M7)

SQLitePCLRaw.lib.e_sqlite3 carries no runtime asset for `linux-bionic-*`; the NuGet RID fallback silently picks
the glibc build `linux-arm64` (NEEDED `libc.so.6` — absent on Android, where bionic has `libc.so`). The same package
contains the correct bionic build under `runtimes/android-arm64` (NEEDED `libc.so`, `liblog.so` — confirmed by readelf).

Solution (in `StudyBible.Headless.csproj`, only under the bionic RID): pin `SQLitePCLRaw.lib.e_sqlite3` 3.53.3
(the first version line with android assets; ≥2.1.14 required for CVE-2025-6965) + the MSBuild target
`SwapSqliteNativeForBionic` after Publish, copying `android-arm64/native/libe_sqlite3.so` into the publish directory.
Verified: `cmp` of the publish copy against the android asset — identical; the condition does not affect the linux publish (M6).

### 2. OpenSSL/libssl — "Cannot get required symbol a2d_ASN1_OBJECT"

Android has no openssl inbox; the .NET crypto shim fails on first use. The only crypto consumer
on our path is `SHA256` in `ModuleCache` (hashing during .sbz unpacking). Pilot solution: a
**pre-unpacked `.sb`** is pushed to the device (`russyn-77d9be76….sb`, 8.1 MB — the push takes 0.04 s at ~190 MB/s):
`Sbz.IsSbz` returns false, no hash is computed, crypto is never initialized. Consistent with the pilot decision
"transfer speed does not matter". For the production .sbz path on Android — a question for M8+ (libssl from the NDK ports or
a managed hash), recorded as open.

### 3. ICU — works, confirmed by a direct probe

The `icu-probe` probe (a separate NativeAOT binary, not part of the slnx): NFD input `е+U+0301, и+U+0308` (4 UTF-16
code units) after `Normalize()` → 3 code units, `equal=False` — normalization **actively transforms**
strings on device (without ICU the process would crash at startup / Normalize would be a no-op).
Conclusion: no managed-NFC crutch is needed in the Data layer; `string.Normalize` on bionic-arm64 works through
the device's system ICU.

## Device run

```
adb push publish/StudyBible.Headless + libe_sqlite3.so + russyn.sb → /data/local/tmp/studybible-pilot/
adb shell: ./StudyBible.Headless render russyn.sb RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv  → exit 0
           ./StudyBible.Headless render russyn.sb GEN 1 gen-ch1.png --layout gen-ch1-layout.tsv    → exit 0
```

Device log (RUT 1): verses=22 words=527, lines=61 height=2077, PASS glyphs/reconstruct/geometry/raster,
`RENDER-RESULT: ALL-PASS`. mmap/cache: the `.sb` is opened by `ModuleReader` as a plain file, repeated runs without
unpacking — no degradation observed.

## Two phases of the run (per steering from Mito)

Phase 1 (this document): the render-independent part was carried to completion — toolchain, sqlite, ICU, deployment,
engine startup, pipeline equivalence. The PNG/layout-TSV were produced by the binary **before** the M6 fix round
(the "30а" defect, superscriptions, self-checks) — they are valid as proof of the pipeline and cross-platform
equivalence (both sides run the same code), but are **not final** as rendering samples.
Phase 2: after the M6 fix round all render-dependent evidence (linux PNG RUT1/GEN1/PSA2 and
android PNG/layout) will be regenerated by the fixed binary, numbers updated here.

## Phase 2 — regeneration after the M6 fix round (2026-12-20)

The M6 fix round is done (details in the M6 document §9): the "30а" defect (root cause — GEN 1:30,
the inline verse-number label merged with the single-letter word «а»; fixed by per-word positioned
rendering with superscript bronze numbers), superscriptions rendered numberless in italic, self-checks
hardened (raw-verses cross-check, notdef glyphs, ink coverage over the re-decoded PNG).

Regeneration status:

- **linux-x64: DONE.** The published NativeAOT binary regenerated RUT 1, GEN 1, PSA 2 —
  all ALL-PASS, exit 0; artifacts in `.empryo/tmp/stage1-shared/m6/` replaced, numbers in M6 §9.
- **android-arm64: DONE (2026-12-19, the device returned to adb).** The binary rebuilt with the
  final fixes from commit `4406772` (publish linux-bionic-arm64 exit 0, sqlite-swap
  confirmed by cmp, 20,407,016 bytes), pushed to PKJ110 + the unpacked `russyn.sb` (crypto bypass,
  recorded in the open questions). All three chapters rendered on device: `RUT1 exit=0`,
  `GEN1 exit=0`, `PSA2 exit=0`, all self-checks ALL-PASS including the new ones (`italic-font:
  advance-reg=3859 advance-italic=3614`, `superscript: bottom-offset=6px num-ink=11px
  word-ink=15px`). Artifacts: `.empryo/tmp/stage1-shared/m7/final/android-{ruth,gen,psa}.{png,layout.tsv,runlog.txt}`.

  Cross-check android-arm64 vs linux-x64 (linux side — a clean `git archive HEAD` in
  `.empryo/tmp/repro-m6-head-archive/`, published NativeAOT):

  | chapter | layout TSV | raster PNG (pixels) |
  |---|---|---|
  | RUT 1 | byte-identical (cmp) | diff-bbox=None — pixel-identical |
  | GEN 1 | byte-identical | diff-bbox=None — pixel-identical |
  | PSA 2 | byte-identical | diff-bbox=None — pixel-identical |

  (The PNG file SHAs differ — encoder bytes/metadata; the decoded raster matches
  completely: `ImageChops.difference` empty in all three chapters.) External checks over the
  android artifacts: structure-check PASS ×3, superscript-pixel-check PASS ×3
  (offset=6, num-ink=11, word-ink=15/16 — the same numbers as on linux). Cross-architecture
  pipeline equivalence proven down to the raster.

Proof that the hardened checks catch the defects (requirement of finding 3): the external
structure-check (`.empryo/tmp/stage1-shared/m6/structure-check.py`, same rules as
in-program self-check 5) on the reviewer's stand `.empryo/tmp/review-m6-aot-100526/` — **FAIL on all
pre-fix TSVs** (psa: vnum-at-zero + full-size numbers; gen/ruth: full-size numbers,
gap to the one-letter word 4.4px) and **PASS on all fixed ones** — see M6 §9.

## Open questions for M8+

- crypto for .sbz unpacking on Android (libssl from the NDK ports vs managed SHA256 in ModuleCache — Data zone).
- ICU dependence on the device's system ICU: normalization covered, collation/culture — invariant
  (probe: `culture=` empty); sufficient for the pilot.
