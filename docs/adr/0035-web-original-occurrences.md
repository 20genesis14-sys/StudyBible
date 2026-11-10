# ADR 0035 — original-index occurrences on web

Date: 2026-11-10. Status: accepted for implementation by owner.

## Decision

Read the existing `step-orig-idx` SQLite/SBZ artifact lazily using the web
SQLite connection, not an on-device model or a new format. Share the existing
module loader. Decode bounded unsigned delta-varints, resolve token ordinals
through `idx_off`, and deduplicate source verses before applying the requested
source-verse offset/limit, as native `orig_idx.rs` does.

Support strong, lemma, morph, sns and eid with exact dictionary keys. Convert
eng coordinates to the open translation and take the first mapped verse with
text, matching native behavior. A successful empty index result is not a reason
to fall back to translation tags. If the index is unavailable or invalid, retain
tag scanning only for strong, with an explicit limited-mode indication in the
occurrence UI. Other fields must not pretend to have full coverage.

Use a platform-neutral, testable reader over SQLite; exercise it on synthetic
fixtures and the actual external artifact, compare native/web coordinate order,
snippets and pagination. Serve the auxiliary artifact with the web build without
listing it as a Bible. No texts/artifacts from external data are committed.
Do not claim persistent browser caching or web lexicon parity from this change.

## Validation

Check repeated tokens, empty/invalid keys, supported fields, offset/limit edges,
malformed/truncated postings, missing index, same/shifted versifications and
first mapped text. Measure lazy load and common/heavy query costs separately.
Full device/browser resource acceptance remains explicit release evidence.
