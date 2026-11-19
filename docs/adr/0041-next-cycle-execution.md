# ADR 0041: Authorized next-cycle execution and evidence boundaries

Date: 2026-11-19. Status: accepted by owner.

## Decision

The owner authorized execution of PLAN-NEXT-CYCLE.md and useful parallel
subagents. M1 is the first implementation step. Independent P1 inventory/README
and P2 migration/restore tests and a proposed sync ADR may proceed alongside it.
The coordinator alone edits shared decision documents and stages commits.
Builds and performance measurements run serially; file-disjoint work does not
make concurrent Cargo/Flutter builds safe.

Preserve every existing scratch artifact in place. Its provenance may be unknown;
record evidence and uncertainty, not guesses. Inventory remains local/untracked
pending a tracking choice. Preserve the owner's existing OQ64 addition.

M1 removes only unreachable legacy column code, preserving inline comparison,
interlinear and logical panes. Comparison auto-selection uses actual module
kind, including uncached modules, not names or guessed IDs. The existing Back
tests are extended and run, not replaced by duplicate tests.

## Evidence boundaries

M2 must define disk-budget behavior when pinned modules exceed the budget,
validate cached files, stream decompression, preserve original module identity,
and measure cold/warm actual application paths. mmap is not an RSS guarantee;
the existing 150 MB requirement applies to one open translation. Multi-module
measurements are reported separately, without weakening the original limit.
Existing v2/VFS decisions are not canceled by estimates.

P2 derives schema fixtures from actual versioned contracts. ZIP record export
and attachment backup are verified separately. HLC ordering alone does not
detect concurrent edits; the sync ADR remains proposed.

P3 requires owner-approved queries and relevance rules before freezing evaluation.
Generated examples are labeled synthetic and do not satisfy real-user acceptance.
Search/card source rights remain explicit gates: extracting numeric facts from
a licensed dataset does not automatically establish redistribution permission.
Index size/model speed estimates are not measured acceptance results.

No phone installation, publication, push, Web work, sync implementation, ONNX
encoder, new text engine, or format v2 implementation is authorized here.

## Confirmed baseline blockers

The M1 CI baseline passed formatting but failed Clippy on a collapsible
alias lookup in semantic.rs. Apply the suggested behavior-preserving let chain.
The new P2 tests ran: 8 passed, 2 failed. Schema 3 is rejected before its
documented migration; malformed later imported entries leave earlier merges
committed. Fix these existing-contract defects with schema-3 recognition and
transactional migrations/import. Keep timestamp merge semantics unchanged.
Record ZIP still excludes metadata and attachments; this is not a full backup.
