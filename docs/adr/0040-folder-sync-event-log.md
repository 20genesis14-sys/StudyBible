# 0040. Folder sync through immutable event batches

Status: accepted by owner 2026-12-13 as the synchronization direction
(OQ 69). Implementation starts only after backup/transfer completion; the
design gates listed below (membership/retirement, payload limits,
portable-settings scope, provider compatibility, encryption/key management,
compaction) must be settled before implementation.

## Context and current boundary

ADR 0008 and `docs/spec/06-user-data.md` define local SQLite userdata and
versioned JSON record exchange. The current implementation uses schema 4;
the `v1.1.2` tag already uses schema 4, not a v1-v3 release baseline.
Schemas 1 and 2 migrate through 3 to 4; direct schema-3 open currently
reaches the unsupported-schema branch before the intended 3-to-4 migration.

The existing ZIP contains only `userdata.json` with entries, including
tombstones. It does not contain `meta.settings`, `meta.last_position`,
`attachments.json`, or attachment bytes. Native attachments are separate
files at `<dataDir>/attachments/<id>` with an index at
`<dataDir>/attachments.json` containing `id`, `entryId`, `name`, and `mime`.
The Web adapter uses localStorage `sb.attach`; Web development remains
paused under ADR 0038. A retained entry ID is not proof of restored audio.

Current record import is timestamp-based newest-wins, with equal timestamps
retaining the existing row. Conflict preservation is explicitly deferred
by spec/06. Import processes entries individually, so invalid later entries
can leave earlier writes applied. P2 tests exercise synthetic schemas,
record parity, replay, corruption, and existing merge semantics. Their
late-invalid-entry atomicity assertion is a P2 safety gate, not a claim
that the existing implementation already promises transactions. No test
uses personal data or proves a full settings/audio backup.

## Proposed decision

### Transport and publication

Keep each device's live SQLite database local and outside the exchange
folder. Exchange per-device immutable batches at
`sync/<device_id>/<sequence>-<batch_sha256>.jsonl`; one writer owns each
device namespace. A restored/cloned device must obtain a new random device
ID before writing, so two active installations do not reuse a sequence.
Never append to a published file and never synchronize a live database,
WAL, or SHM file.

Each batch has a protocol version, device ID, contiguous sequence,
previous-batch hash, batch ID, operation count, bounded payload sizes, and
a final integrity record over the preceding exact bytes. Each operation
has a stable ID `(device_id, operation_sequence)` and entity ID.
Write to a unique staging file, flush/close it, then publish by rename
where supported. Receivers treat only complete, validated final batches as
eligible; remote transports may expose partial files despite local atomic
rename. Hashes detect corruption, not malicious authorship.

### Causality, ordering, and conflicts

Persist a hybrid logical clock (physical milliseconds plus logical counter)
and merge it with observed clocks. HLC gives stable presentation ordering
using device/operation ID as a final tie-break, but is **not a concurrency
detector** and does not repair arbitrary clock skew. Bound pathological
future clock values and report them rather than discarding causal history.

Carry causal versioning: each operation includes its unique dot and the
version vector of operations observed before the edit. An edit supersedes
only versions included in its causal context. Versions neither dominating
the other are concurrent regardless of HLC timestamps.

Preserve concurrent note versions as explicit conflict siblings with their
original author, IDs, content, and causal context. A user resolution is a
new operation observing all resolved siblings. For other editable entities
(highlights, bookmarks, tags, attachment links, portable settings), preserve
concurrent versions too; any deterministic primary display must expose
the alternatives rather than erase them. Local paths, device identity,
and last position remain device-local unless separately approved.

Deletion is an explicit tombstone with causal context. A causally later
delete hides the versions it observed. A causally later restore/edit can
revive an entity only as an explicit user operation. Concurrent edit versus
delete preserves the edited content and tombstone in a visible conflict
state, not a silently resurrected or silently discarded note. Tombstones
are retained until an approved compaction protocol demonstrates every
active device has acknowledged them; device retirement and long-offline
devices require an explicit membership decision.

### Attachments

Store immutable blobs at `attachments/<sha256>.<ext>`, with normalized
allowlisted extensions; verify size and full digest before accepting them.
An attachment-link entity carries note ID, hash, size, MIME, and display
name. Never use received display names or IDs as arbitrary filesystem paths.
Publish blobs before referring batches where possible. Out-of-order delivery
still leaves a visible pending attachment link; missing/corrupt bytes do not
erase the reference or mark transfer complete. Hash addressing deduplicates
bytes but does not imply encryption or authenticity.

Keep blobs needed by any live or conflicted version or retained tombstone.
No destructive blob garbage collection until acknowledged reachability and
membership rules are approved. Export/restore must eventually include both
link metadata and verified bytes, independently of ordinary record ZIPs.

### Replay and safe recovery

Validate the complete batch, supported version, identities, counts, hashes,
operation types, and bounded payloads before writes. Apply batch operations,
deduplication IDs, causal frontier, and replay checkpoint in one local SQLite
transaction. A crash either commits all of that state or none; replay after
a crash is idempotent. Duplicate operation IDs with differing payloads are
quarantined as corruption/identity collision, never silently skipped.

Accept files arriving out of order into a validated pending queue. Apply
only when predecessor and causal dependencies are present; missing batches
stay visible as gaps. Incomplete files are retried, invalid final batches
are quarantined with diagnostics, and unknown protocol versions are not
partially applied. Keep local unsent operations durable before reporting
an edit saved.

Recovery replays retained immutable batches into a fresh local database,
checks the materialized state, and swaps it only after validation while
retaining the old database for rollback. Never reset the existing database
on a parse or transport error. Snapshot/compaction design, causal frontier
verification, and recovery of locally unsent edits need separate approval
and tests before pruning logs.

## Consequences and approval gates

This avoids multiple devices writing the same live SQLite files and reduces
that corruption class; it does not eliminate provider races, namespace
collisions, disk exhaustion, corrupted files, lost devices, or human error.
Folder providers are transport only, not authoritative conflict resolvers.
The chosen folder/provider may disclose notes and audio: no project server
does not mean no third-party processing. Require informed opt-in; encryption,
key management, malicious-folder trust, and device enrollment remain design
gates, not implied guarantees.

Before implementation: settle membership/retirement, payload limits,
portable-settings scope, provider compatibility, authentication/encryption,
and compaction; update DECISIONS/SPEC and related shared docs through the main
agent after owner approval. Verify backup boundaries and fix direct schema-3
opening and partial-import recovery first. Required future tests include
clock skew, concurrent edits/deletes, reversed/duplicate/missing batches,
ID collisions, attachment delivery/corruption, crashes at publication and
transaction boundaries, and offline-device replay after recovery.
