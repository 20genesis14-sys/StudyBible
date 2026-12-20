# Stage 2 M2 — layers / indexes / xref readers (.NET)

Branch `mito/stage2-layers-index-xref`, based on `dev`. Lane: layers/indexes engineer.

## What landed

- `dotnet/src/StudyBible.Data/StrongLayerReader.cs` — `*-strongs` layer reading:
  strong-chain parsing (`H776`, `G1722` + multi-key lists), layer fit checks
  (target id hash + tokenizer), fast path over packed tokens and the scan oracle
  matrix, module-own-markup fallback chain `tokens` → `span_pack` → `spans`,
  window/offset search semantics matching Rust `strong_scan`/`strong_search_window`.
- `dotnet/src/StudyBible.Data/OriginalIndexReader.cs` — original-language index
  reading (orig_idx): wid parsing (`ParseWid`), `ReadOrigTokens`, packed postings
  decode (`DecodePostings`), `Occurrences` with dedupe, skip-window and snippet
  extraction from a translation module; absent tables are legal empty results,
  malformed forward blobs are corrupt errors, never silent empties.
- `dotnet/src/StudyBible.Data/XrefReader.cs` — xref behavior: `ReadXrefTargets`
  (structural targets from `xrefs_pack` with strict book-code validation),
  `ReadXrefMeta` (consensus JSON rows, additive table), `MergeLayerXrefs`
  (eng → target-versification merge with verse-boundary drops, structural targets
  win over legacy text rows), `TargetLabels`/`fmt_ref_key` English-profile labels,
  `DecodeXrefs` blob decoder.
- `dotnet/tests/StudyBible.Tests/LayerIndexXrefTests.cs` — 28 oracle tests.

## Verification

- Focused: 28/28 pass (`--filter FullyQualifiedName~LayerIndexXrefTests`).
- Full suite: 113/113 pass (`dotnet test dotnet/tests/StudyBible.Tests`).

## Oracle decisions caught while testing

- `BookCode` validation is format-only (3 uppercase alnum) in both Rust and C#;
  the invalid-book-code oracle therefore uses lowercase `zzz` — `ZZZ` is a legal
  code and must NOT error.
- `rsc.vrs` carries the same adaptation line as eng (`MAL 4:1-6 = MAL 3:19-24`),
  so eng→rsc conversion of Malachi 4 is an identity. The merge-drop oracle uses
  the `org` grid, where eng Mal 4:1 genuinely lands in chapter 3.
- `books.code` is TEXT storage; scan queries must `CAST(b.code AS BLOB)` like
  `ModuleReader` does, otherwise the strict `Utf8(Bytes(...))` boundary rejects
  the row as corrupt.

## Review fixes (independent M2 review, round 1)

- xref end-book asymmetry restored: invalid range-END book code degrades to a
  single-verse target (`end: None`), exactly module.rs:1465-1471; only the `to`
  coordinate is a hard corrupt error. Oracle test: Xref_invalid_end_book_degrades_to_single_verse_target.
- Strong window overflow: `want` is long-clamped (Rust saturating_add) — offset/limit
  at int.MaxValue scans the corpus fully. Oracle test: Strong_window_offset_plus_limit_overflow_scans_fully.
- idx_fwd row-count compares in ulong: count ≥ 2^63 reads rows until truncation →
  corrupt error, never a silent empty. Oracle test: Orig_fwd_count_over_int63_is_error_not_silent_empty.

## Deviations / integration notes

- `XrefReader.DecodeXrefs` is a TEMPORARY INTEGRATION DUPLICATE of the pack format:
  the module-store lane (mito/stage2-module-store) owns `PackReader.DecodeXrefs`
  with Rust-golden byte tests. At branch integration, swap the local decoder for
  the PackReader contract — the adapter is confined to that one method.
- Rust `rvarint` panics on truncated blobs; the C# decoders surface
  `ModuleException(BadFormat)` instead, which the malformed-input tests pin down.
