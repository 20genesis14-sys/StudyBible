# Stage 2 milestone M5 — search boundary, ONNX accentuation, ICU decision

> **Date:** 2026-12-20  
> **Branch:** mito/stage2-search-onnx-icu  
> **Status:** implementation complete; verification green on linux-x64, publish green for linux-x64 and linux-bionic-arm64.

## Scope

This milestone closes the Stage 1 open items assigned to this lane:

1. decide and implement the `ISearchEngine` boundary (deviation 5);
2. seat and implement the ONNX accentuation adapter behind `IAccentor` (deviation 7);
3. decide ICU/culture/collation beyond invariant for search normalization (deviation 12).

No production module file was modified. FTS verification used only the prepared copy
`.empryo/tmp/m5-oracle/russyn-fts.sb`.

## 1. Search boundary decision

ADR: `docs/adr/0046-dotnet-search-engine-port.md`.

Decision: **narrow port in Core, module-bound adapter in Data**.

New files:

- `dotnet/src/StudyBible.Core/ISearchEngine.cs` — `SearchHit` and one-method
  `ISearchEngine.Search(string query, int limit)`;
- `dotnet/src/StudyBible.Data/FtsSearchEngine.cs` — adapter constructed with a live
  `ModuleReader`, delegating execution to the proven `FtsSearch.Search` path.

The scan oracle deliberately remains outside the production port as
`FtsSearch.ScanOracle`. This keeps the port thin: no SQL, cache paths, index
management or module-store internals cross into Core or application code.

Preserved semantics:

- embedded FTS is trusted only when `meta.norm_version == SearchQuery.NormVersion`;
- absent or stale embedded FTS falls back to the scan answer;
- glob terms fall back to the scan path;
- a present but malformed embedded FTS surface fails loudly and is not silently
  reclassified as absent.

## 2. ONNX accentuation

New file: `dotnet/src/StudyBible.Data/OnnxAccentor.cs`.

The adapter implements `IAccentor` and mirrors
`crates/studybible-accent/src/lib.rs`:

- model bytes, `vocab.txt`, yo dictionary and stress lexicon are constructor data;
  the adapter itself does not decide asset packaging and does not touch the file system;
- token order is `[bos]` + lowercased characters + `[eos]`;
- model inputs are matched by graph input names (`input_ids`, `attention_mask`,
  `token_type_ids`);
- the best `STRESS_PRIMARY` candidate with softmax score >= 0.55 is accepted;
- the mark is emitted as U+0301 after the stressed vowel;
- word order is yo dictionary → stress lexicon → neural fallback;
- punctuation, spacing, hyphen boundaries, case and single-vowel pass-through are preserved.

Dependency: `Microsoft.ML.OnnxRuntime` **1.32.0** in
`dotnet/src/StudyBible.Data/StudyBible.Data.csproj`.

### Linux NativeAOT proof

A temporary harness in `.empryo/tmp/onnxspike` references the real
`StudyBible.Data` project and calls the real `OnnxAccentor` (not a copied
implementation). Its NativeAOT publish completed with 0 warnings and 0 IL2xxx/IL3xxx
warnings. The native binary output is stored at
`.empryo/tmp/m5-logs/onnx-adapter-native-linux-x64.log`:

```text
word1=сотвори́л
word2=не́бо
text=В нача́ле сотвори́л Бог не́бо и зе́млю.
```

This is actual neural inference: `AccentWord` bypasses the dictionaries. Neural
support is therefore proven on linux-x64. No claim is made here for platforms where
the binary was not executed.

### Android/bionic packaging constraint and resolution

The first linux-bionic-arm64 publish completed but copied
`runtimes/linux-arm64/native/libonnxruntime.so` through NuGet RID fallback. Its
`readelf` dependencies were glibc-only (`libc.so.6`, `ld-linux-aarch64.so.1`),
so it could not load on Android. This is the same defect class already fixed for
sqlite in Stage 1.

`dotnet/src/StudyBible.Headless/StudyBible.Headless.csproj` now has an additive
bionic-only publish target which extracts `jni/arm64-v8a/libonnxruntime.so` from the
package's Android `onnxruntime.aar` and overwrites the publish copy. Final evidence:

```text
NEEDED libdl.so
NEEDED liblog.so
NEEDED libandroid.so
NEEDED libm.so
NEEDED libc.so
```

Thus Android/bionic publish and packaging are correct. Actual neural inference was
not executed on the Android device in this lane, so Android neural runtime remains
unproven even though the correct bionic library is now published.

### Size consequence

The ONNX runtime is large and is currently part of the Data dependency surface:

- linux-x64 `libonnxruntime.so`: 34,824,680 bytes;
- android-arm64 bionic `libonnxruntime.so`: 36,307,784 bytes.

This is a deliberate consequence of implementing the real adapter now. If product
packaging later needs a small-no-TTS variant, the correct follow-up is feature-level
packaging/composition, not weakening the `IAccentor` boundary.

## 3. ICU, culture and collation decision

New file: `dotnet/src/StudyBible.Core/SearchNormalizationRuntime.cs`.

Decision: **full Unicode normalization is required; culture-sensitive collation and
culture-sensitive casing are not required for this stage's search contract.**

Reasoning:

- Microsoft documents globalization-invariant mode as returning the original string
  from normalization APIs because normalization data is unavailable. That silently
  breaks Hebrew/Greek/Russian search normalization.
- The existing hosts already set `InvariantGlobalization=false`
  (`StudyBible.Smoke.csproj`, `StudyBible.Headless.csproj`). Stage 1 also proved
  on-device Android normalization through system ICU.
- `Normalize.ForSearch` now calls `SearchNormalizationRuntime.RequireActive()`.
  If a future host enables invariant globalization, search fails fast with an explicit
  configuration error instead of silently searching the wrong text.
- Rust uses unconditional Unicode lowercase, not locale-sensitive casing. Turkish
  casing of ASCII `I` is intentionally not the search behavior.
- FTS result order is BM25 rank; scan order is canonical module order
  (`book ord, chapter, verse`). Neither requires linguistic collation. SQLite
  collation is not part of user-visible ordering in this stage. Therefore adding an
  ICU collation abstraction now would be speculative and wider than the production need.

Tests: `dotnet/tests/StudyBible.Tests/IcuTests.cs`. These tests intentionally fail
in invariant-only mode because normalization is a no-op there.

## Test results

Focused runs:

- `SearchEngineTests`: **4/4 passed**;
- `AccentOnnxTests`: **5/5 passed**;
- `IcuTests`: **3/3 passed**.

Full suite:

```sh
dotnet test dotnet/StudyBible.slnx --no-restore
```

Result: **97/97 passed, 0 failed, 0 skipped**.

## FTS oracle evidence

Prepared test index:

```sh
dotnet run --project dotnet/src/StudyBible.Smoke --no-restore -- \
  mkfts apps/studybible-flutter/assets/modules/russyn.sbz \
  .empryo/tmp/m5-oracle/russyn-fts.sb
```

Result: 31,249 rows indexed; size 8,069,120 → 19,202,048 bytes.

Native linux-x64 verification:

```sh
dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke \
  ftsverify .empryo/tmp/m5-oracle/russyn-fts.sb
```

Artifact: `.empryo/tmp/m5-logs/ftsverify-native-linux-x64.log`.

All 12 query families matched the scan oracle:

| query | FTS hits | scan hits |
|---|---:|---:|
| бог | 1629 | 1629 |
| свет | 106 | 106 |
| свет* | 289 | 289 |
| "в начале сотворил бог" | 1 | 1 |
| бог небо | 9 | 9 |
| земл* | 2582 | 2582 |
| св*т | 183 | 183 |
| его | 5647 | 5647 |
| всё | 2413 | 2413 |
| все | 2413 | 2413 |
| мои мой | 55 | 55 |
| аааааанет | 0 | 0 |

## Publish/build warning scans

Linux x64:

```sh
dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64 --self-contained true
```

Log: `.empryo/tmp/m5-logs/publish-smoke-linux-x64-final.log`.  
Result: success; warnings = **0**, IL2xxx/IL3xxx = **0**.  
Binary sizes: `StudyBible.Smoke` 12,415,160 bytes; `libonnxruntime.so`
34,824,680 bytes.

Android/bionic arm64:

```sh
export ANDROID_NDK_ROOT=$HOME/Android/Sdk/ndk/28.2.13676358
export PATH=$ANDROID_NDK_ROOT/toolchains/llvm/prebuilt/linux-x86_64/bin:$PATH
dotnet publish dotnet/src/StudyBible.Headless -c Release -r linux-bionic-arm64 \
  --self-contained true -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true
```

Log: `.empryo/tmp/m5-logs/publish-headless-bionic-arm64-final.log`.  
Result: success; warnings = **0**, IL2xxx/IL3xxx = **0**.  
Binary sizes: `StudyBible.Headless` 20,547,288 bytes; bionic
`libonnxruntime.so` 36,307,784 bytes.

An attempted bionic publish without the documented NDK environment failed at the
system linker (`crtbegin_dynamic.o`, `-llog`, clang builtins missing). That is an
environment setup error, not a product regression; the documented NDK command above
is the valid oracle.

## Deviations and risks

- Android neural inference was not executed on a device in this lane. The publish
  succeeds, the correct bionic ONNX library is packaged, and linux-x64 NativeAOT
  inference is proven; Android execution remains a device-verification follow-up.
- ONNX Runtime adds a large native dependency to every publish that includes Data.
  This is visible in the sizes above and should be considered in product packaging.
- `FtsHit` remains in Data and is mapped to Core `SearchHit` in the adapter. The
  small duplication is deliberate to keep this lane additive and avoid disturbing
  module-store internals owned by other lanes.
- No linguistic collation feature was added: the stage's search contract provably
  does not need one. If a future UI sorts user-visible multilingual lists, that
  feature should receive its own culture-aware boundary instead of changing search
  normalization or FTS ordering.

## Final verification

Branch `mito/stage2-search-onnx-icu`. Run on 2026-12-20 UTC.

```sh
dotnet test dotnet/StudyBible.slnx -c Release
dotnet clean dotnet/StudyBible.slnx -c Release >/dev/null 2>&1
dotnet build dotnet/StudyBible.slnx -c Release --no-restore
dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64 --self-contained true
```

- Tests: **97 passed, 0 failed, 0 skipped** (log: `.empryo/tmp/m5-logs/final-dotnet-test.log`).
- Build: **0 warnings, 0 errors** across all 6 projects (log: `.empryo/tmp/m5-logs/final-dotnet-build.log`).
- Linux x64 NativeAOT publish: success, **0 warnings, 0 IL2xxx/IL3xxx** (log: `.empryo/tmp/m5-logs/final-publish-smoke-linux-x64.log`).

## Commits

- `b03fdf0` — search port, adapter, oracle tests, ADR 0046;
- `4d98959` — ONNX accent adapter, deterministic tests, Android/bionic packaging;
- `e54bf1d` — ICU normalization gate and culture/collation tests.

## Artifacts

- Prepared FTS module: `.empryo/tmp/m5-oracle/russyn-fts.sb`
- Native FTS oracle log: `.empryo/tmp/m5-logs/ftsverify-native-linux-x64.log`
- JIT FTS oracle log: `.empryo/tmp/m5-logs/ftsverify-dotnet-run.log`
- ONNX NativeAOT inference log: `.empryo/tmp/m5-logs/onnx-adapter-native-linux-x64.log`
- linux-x64 publish log: `.empryo/tmp/m5-logs/publish-smoke-linux-x64-final.log`
- linux-bionic-arm64 publish log: `.empryo/tmp/m5-logs/publish-headless-bionic-arm64-final.log`
