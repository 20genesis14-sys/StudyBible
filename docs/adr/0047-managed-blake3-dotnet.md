# ADR 0047 — Pure managed BLAKE3 as the single hash for new .NET formats

Date: 2026-12-20. Status: **accepted — final** (owner hash review received 2026-12-20, preliminary status removed).

## Context

.NET Stage 2 needs a cryptographic hash inside NativeAOT builds for internal formats:
cache keys, content addressing, container integrity, future sync. The Android pilot (M7)
showed the trap: SHA-256 through the platform path drags in OpenSSL native crypto, which
does not exist in the bionic runtime pack — the same trap the Blake3.NET wrapper from GitHub
carries, since it is a native-library wrapper around the Rust/C implementation, not managed code.

## Decision

Implement BLAKE3 as a pure managed C# class — `StudyBible.Core.Blake3Hasher` — written
directly from the public BLAKE3 specification. BLAKE3 is **the single hash for all new and
internal .NET formats**: cache keys, content addressing, sbz-next (ADR 0048), and every future
internal format. No native dependencies, no exceptions.

Facts behind the choice (owner review, 2026-12-20):

- BLAKE3 is the fastest cryptographic hash in the 2025 comparison — roughly 3–4 GB/s on ARM64
  even without hardware crypto instructions. Software SHA-256 on such chips drops to roughly
  500–800 MB/s — exactly the managed-code-on-Android case.
- BLAKE3's tree/bao structure enables parallelism and verified streaming, which SHA-256 cannot provide.
- xxHash3 can be faster on one core but is explicitly non-cryptographic — unsuitable for
  externally supplied content. At most it would be an internal non-crypto checksum, and mixing
  two hashes is not worth it.
- HighwayHash is for hash tables only: 64-bit, not a MAC.
- Keyed BLAKE3 is a real one-pass MAC, simpler and faster than HMAC.

## Alternatives rejected

- **Blake3.NET (GitHub)** — native-library wrapper, the same Android/OpenSSL trap in reverse. Rejected.
- **SHA-256 everywhere** — no tree structure, no verified streaming, slow in pure software on ARM,
  and pulls native crypto on the paths where the runtime delegates. Kept only as read-compatible legacy.
- **xxHash3 / HighwayHash** — non-cryptographic or too narrow, see above.

## Implementation shape

`Blake3Hasher` supports hash mode, keyed hash mode (32-byte key), derive_key mode,
incremental streaming and XOF-style arbitrary-length output. The compression hot path is
fully unrolled scalar code (generated round schedule, zero allocation, zero-copy word cast
on little-endian inputs). Correctness is proven against the **official upstream oracle**
(`test_vectors.json` from github.com/BLAKE3-team/BLAKE3): every case passes in all three modes.

### Where BLAKE3 is used now vs future

| Use | Status |
|---|---|
| SBZ2 container integrity digest (ADR 0048) | adopted now |
| .NET internal keys / validation in future formats | adopted as the default |
| Content addressing (.sbcache, sync) | next step, see below |
| Keyed publisher MAC | designed for, not yet enabled (SBZ2 flags bit0) |
| .sbz module payloads produced by Rust | unchanged — Rust/Flutter frozen on SBZ1 |

### .sbcache decision

Rust cache.rs parity is **not required** (owner directive 2026-12-20). BLAKE3 is intended
for internal .NET formats without looking back at Rust. The cache key is a filename component
derived from the hash of the whole .sbz file, so switching the .NET cache key to BLAKE3 breaks
nothing correctness-wise: entries are regenerable, and a shared cache directory would at worst
hold one entry per hash family. The actual switch of `ModuleCache.CachedPath` to BLAKE3 is
deferred to the cache-owning lane as a one-line change, because module-store lanes are active
and the file is under coordination. This ADR records the decision; the edit itself is pending
lane coordination.

### Performance honesty note

The measured managed implementation (scalar, no SIMD) reaches 621–773 MB/s on linux-x64.
`SHA256Managed` on the same machine measures ~1.7–2.0 GB/s — but only because on modern .NET
it is a legacy shim over hardware SHA-NI, not software. On ARM chips without SHA extensions
(the managed-code-on-Android case) software SHA-256 falls to 500–800 MB/s while BLAKE3 keeps
its lead; a future SIMD lane (Vector128/256 chunk parallelism) can close the remaining gap on
x64. The tree structure, one-pass MAC and verified streaming stand regardless of the
per-platform microbenchmark.

## Consequences

- Zero native crypto dependencies in the .NET publish — the M7 OpenSSL gap is closed by construction.
- Old SBZ1/SHA-256 paths remain only as read-compatible legacy.
- The SBZ2 digest is the BLAKE3 tree root of the payload, which keeps the door open for
  bao-style verified streaming, chunked verification and incremental module updates.
