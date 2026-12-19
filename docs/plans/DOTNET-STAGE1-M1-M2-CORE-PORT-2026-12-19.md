# Stage 1 milestones M1–M2: solution skeleton and full StudyBible.Core port (.NET 11 + NativeAOT)

> Date: 2026-12-19
> Status: done on branch `mito/net-core` (worktree mito-net-core). Implements Variant 1 §4 steps 1–2 of DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md. This file is the deviation log required by the architecture document; the architecture document itself is unchanged.

## What exists now

- `dotnet/StudyBible.slnx` + `global.json` (SDK 11.0.100) + `Directory.Build.props`:
  - `IsAotCompatible=true` and every IL2xxx/IL3xxx warning promoted to error for all product assemblies;
  - `PublishAot=true` on the console smoke host `src/StudyBible.Smoke`.
- Four assemblies per the approved architecture: `StudyBible.Core`, `StudyBible.Data` (stub boundary), `StudyBible.App` (stub boundary), `StudyBible.UI.AwAUI` (stub boundary), plus the smoke host and `tests/StudyBible.Tests` (xunit + NetArchTest.Rules).
- Architecture tests are mechanical law since day one (NetArchTest over IL dependencies):
  Core/Data/App must not depend on `AwAUI.*`; `Microsoft.Data.Sqlite` is forbidden outside Data;
  Core must not depend on `System.IO.File`/`System.IO.Directory`/`System.IO.FileStream`/`System.IO.Path`,
  `System.Net`, SQLite or threading; assembly-reference direction is one-way.
- Full port of studybible-core (Rust, 1 618 lines incl. tests) and the dictionary part of studybible-accent:
  - `BookCatalog` (books.tsv), `Versification` + `VerseMap` (6 .vrs + verse_map.tsv), `Reference`/`ReferenceParse`,
    `Normalize.ForSearch`, `Chapter`/`Block`/`Span` + `TextTools.Words` (w1) + `CollapseSpaces`,
    `Frag` with explicit `Utf8Range`/`Utf16Range` + `TextEncodingBridge`, `ISpeechEngine` + `Speech.Speakable`,
    `IAccentor` + `DictAccentor` (yo_words.tsv, lexicon.tsv), `PronounceDict` (port of lib/voice/pronounce.dart),
    `SearchQuery` operators (port of lib/search_norm.dart), `InlineRefs` (port of lib/refs.dart).
- Oracles, all green (39 tests): vrs_golden.json line-by-line 100%, references.tsv, versification.tsv,
  references_ext, versification_ext, text.rs oracle, refs_test.dart, search_norm_test.dart, plans_test.dart,
  DictAccentor oracles, frag oracles on Russian/Greek/Hebrew + UTF-8/UTF-16 round-trip, architecture tests.

## Data flow decisions

- Data files are **linked, not copied**: csproj `EmbeddedResource` items point at the canonical files in
  `data/profiles/`, `data/versification/`, `data/tests/` and (until the app migrates)
  `apps/studybible-flutter/assets/voice/ru/`. Single source of truth is preserved.
- Embedded manifest resources are not filesystem IO: bytes live inside the assembly, so the Core zero-IO
  guarantee holds on every platform including NativeAOT and WASM. This matches the Rust `include_str!` mechanism.

## Deviations from the architecture document and the Rust/Dart originals

1. **Solution file format**: .NET 11 SDK emits the new XML `StudyBible.slnx` instead of the legacy `StudyBible.sln`.
   Same role, one file, no functional difference.
2. **Neural accentuation not ported** (owner decision, unchanged): `DictAccentor` covers yo-dictionary → stress
   lexicon. The letter-level fallback `AccentWord` is a pass-through instead of the ONNX inference — homographs
   and uncovered words stay unaccented rather than wrong. The `IAccentor` port is the future ONNX adapter seat.
   Accent oracles were adapted to pin dictionary behaviour only (same inputs as accent.rs, minus neural-only assertions).
3. **SearchQuery lives in Core**, although the Rust original of the operators sits in studybible-store: the parsing,
   glob matching and scan/snippet logic is pure domain logic with zero IO, and the Dart oracle
   (search_norm_test.dart) tests it in isolation. FTS5 execution itself stays in Data.
4. **Two reference parsers coexist by design**, mirroring the original split: `ReferenceParse` (strict,
   versification-validating, port of reference.rs) and `InlineRefs` (lenient in-text scanner for footnote
   hyperlinks + the search omnibox, port of refs.dart). The book-name tables of refs.dart are ported as data.
5. **PronounceDict.Merged takes TSV content**, not a directory path — the core does no IO; reading
   `pronounce.tsv` from the voice pack is the platform adapter's job.
6. **Frag ranges are explicitly typed** (`Utf16Range` for string land, `Utf8Range` for .sb span_pack land) with
   `TextEncodingBridge` conversions, per the UTF-8/UTF-16 boundary rule. Rust returned raw byte tuples.
7. **Test assembly is not AOT-clean** by design: xunit/NetArchTest use reflection. AOT enforcement applies to the
   product assemblies and the smoke host; the test csproj opts out explicitly.
8. **Plans oracle**: the Dart test's chapter checksums are validated against plans.json as-is. An added cross-check
   against the org versification is presence-only, because org follows the Hebrew layout (Joel 4 chapters vs 3,
   Malachi 3 vs 4) — count equality across versifications is false by design.
9. **Normalize oracle values**: three examples of the ported search_norm suite had to be written with their true
   normalized outputs (final mem → plain mem, final sigma → plain sigma at string end) — the port reproduces the
   Rust NFD behaviour exactly, which the mirrored Dart examples only implied.
10. **Surrogate pairs in Frag matching**: astral letters count as one alphanumeric character (matching Rust char
    iteration over Unicode scalar values); UTF-16 length is tracked per map entry.

## Verification numbers (2026-12-19)

- `dotnet test`: 39/39 passed (~0.4 s), including NetArchTest boundary tests.
- `dotnet publish -c Release -r linux-x64` of StudyBible.Smoke: NativeAOT binary, 0 IL warnings (see final report).
- Ported surface: ~2 300 lines of C# in StudyBible.Core covering 1 147 lines of Rust core sources
  (+ accent dictionary part ~120 lines, + Dart refs/search_norm/pronounce ~830 lines).
- Wall clock for M1+M2 in this lane: started 07:37 MSK, all oracles green plus NativeAOT publish proof at
  07:53 MSK the same day — about 16 minutes of agent time for the Core port including the solution skeleton,
  against the rough estimate of 1–1.5 weeks for the whole of Stage 1 (which still includes TierComposer,
  the .sbz smoke slice and headless rendering outside this lane).
