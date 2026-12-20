# ADR 0048 — SBZ2 container format and the .NET repack tool

Date: 2026-12-20. Status: accepted — final (owner hash review confirmed BLAKE3, 2026-12-20).

## Context

SBZ1 (ADR 0016) is a bare transfer container: magic `SBZ1`, one codec byte, compressed
SQLite payload. It carries **no integrity digest at all** — SHA-256 never appears inside
the container; it only appears around it (cache filename keys in cache.rs, content_hash
of module text inside the payload). A truncated or tampered module is discovered late,
inside the SQLite or codec layer, with no distinction between corruption and attack.

Owner directive 2026-12-20: the .sbz format gains a new BLAKE3 crypto-path version.
Rust+Flutter stay frozen on the old format; write-side compatibility is not required.
.NET reads **both** formats, selected by an explicit magic, never by guessing.
Existing modules are repacked, not rebuilt from sources.

## What SHA-256 actually does in the Rust path (study result)

1. `cache.rs` — cache identity: first 128 bits of SHA-256 over the whole .sbz file bytes,
   as a filename component. Regenerable, never validated against anything.
2. `hash.rs` — `content_hash`: SHA-256 over the canonical text stream of a module,
   binds derived layers/indexes to translation content. Lives inside the SQLite payload
   as metadata and is untouched by container repacking — the payload bytes are identical,
   so all content_hash bindings survive repack unchanged.
3. The SBZ1 container itself — no crypto, no digest, no key derivation.

Consequence: a container-level BLAKE3 upgrade does not interfere with content_hash at all.
The only collision point is the cache key, which is a pure filename (see ADR 0047).

## Decision — SBZ2 format

Fixed 40-byte header, then the compressed payload:

| offset | bytes | meaning |
|---|---|---|
| 0–3 | 4 | magic `SBZ2` |
| 4 | 1 | codec id (0 = zstd, 1 = brotli — same numbering as SBZ1) |
| 5 | 1 | flags — bit0: keyed publisher MAC; all other bits reserved, must be zero |
| 6–7 | 2 | reserved, must be zero |
| 8–39 | 32 | BLAKE3 digest of the **uncompressed** .sb payload |
| 40+ | — | compressed payload |

Reader rules:

- Magic selects the format: `SBZ1` → legacy path, no verification; `SBZ2` → verified path.
  Never sniffed, never guessed.
- Verification is streaming: every decompressed byte is hashed during the unpack copy and
  compared against the embedded digest at end of stream. A mismatch throws before the output
  is trusted — in the cache pipeline the temp file is simply never moved into place.
- Unknown flags/reserved bits are rejected. Flags bit0 (keyed MAC) is rejected in this build
  because key distribution is out of scope — the bit is the designed door for a future
  publisher MAC, where keyed BLAKE3 acts as a one-pass MAC instead of the plain digest.

### Why the digest covers the uncompressed payload

- **Content addressing**: the same .sb image has the same identity regardless of codec or
  compression level — repacking never changes module identity.
- **Merkle foundation**: the digest is the BLAKE3 tree root of the payload. That is exactly
  the anchor bao-style verified streaming needs — chunked verification, HTTP range requests
  with proofs, and incremental module updates remain possible without redesigning the format.
  We do not design module format v2 here, but none of those doors are closed.

### Repack tool

`StudyBible.Data.SbzRepack` — disk-based two-pass pipeline, constant memory:

1. unpack input (SBZ1, SBZ2 or plain .sb) to a temp file while hashing every written byte;
2. emit the 40-byte SBZ2 header, then zstd-compress the temp file at level 19 (matching the
   Rust packer's level — a repacked russyn.sbz lands within 35 bytes of the original size).

Also exposed as a headless command: `StudyBible.Headless repack <in.sbz> <out.sbz>`.

## Consequences

- .NET reads both formats from day one; Rust/Flutter artifacts remain valid forever as SBZ1.
- Repack is a lossless container operation — payload bytes are preserved exactly, so every
  internal binding (content_hash, target_hash, search caches) survives.
- Compression-bomb protection (1 GiB ceiling) applies unchanged on both paths.
- Sync and content-addressed replication can adopt the SBZ2 digest as the module identity
  without any further format change.
