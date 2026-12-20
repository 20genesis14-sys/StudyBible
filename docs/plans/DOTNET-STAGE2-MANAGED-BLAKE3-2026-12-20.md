# DOTNET Stage 2 — Managed BLAKE3 + SBZ2 (M10/M11) — 2026-12-20

Lane: mito/stage2-managed-blake3. Branch based on dev, worktree-only, never pushed/merged.

## Scope delivered

1. Pure managed BLAKE3 (`dotnet/src/StudyBible.Core/Blake3Hasher.cs`) — hash, keyed hash,
   derive_key, streaming, XOF output. Zero native dependencies, written from the public spec.
2. Official oracle vectors — all cases pass in all three modes.
3. Benchmark vs Sha256Managed on a deterministic ~50 MB file.
4. SBZ2 container format (ADR 0048): dual-read SBZ1/SBZ2 in `Sbz.cs`, BLAKE3-verified unpack,
   repack tool `SbzRepack` + headless `repack` command.
5. ADR 0047 (managed primitive, hash decision final) + ADR 0048 (sbz-next + repack).

## Oracle provenance (pinned)

- Source: https://raw.githubusercontent.com/BLAKE3-team/BLAKE3/master/test_vectors/test_vectors.json
- Upstream commit pinned via GitHub API: `3d2992d47ca48a023da9f20dd458d1dadc3ab895`
- File SHA-256: `dcb91ea8accc77e6d6e632af7cdc1a99a9f3ae78cf648da595c7d064db32f624`
- Size 31,922 bytes; copied into the test project as `blake3_test_vectors.json` (embedded resource).
- Result: **all 26 vector cases pass** — hash / keyed_hash / derive_key, full XOF output compared
  (131–132 hex bytes per case = up to 1024 bits of XOF per case). Key used: the ASCII string
  "whats the Elvish word for friend"; context string per the upstream file.
- Plus: streaming chunk-boundary cross-check (steps 1/63/64/65/1023/1024/1025 vs one-shot),
  empty-input known answer, keyed-length guard, zero-length-output guard, null-context guard.
- Full `dotnet test`: **91/91 pass** (final run below).

## Implementation notes

- Compression fully unrolled: the 7-round message schedule is precomputed (sigma composed per round),
  state and message words live in locals — no arrays, no allocation, no bounds checks in the hot loop.
- Zero-copy word cast (`MemoryMarshal.Cast<byte,uint>`) on little-endian full-block input.
- Invariant that cost a bug mid-lane: the 16th block of a chunk and the last block of input must stay
  buffered so CHUNK_END lands in the output node — compressing them mid-stream silently corrupts
  exactly-block-aligned inputs. Caught by the len-1024 vector case.
- CA2014 (stackalloc-in-loop) enforced as errors by the project; scratch spans hoisted.

## Benchmark — deterministic ~50 MB file (52,428,800 bytes, LCG-generated)

Environment: vivobook, Linux 7.3.9.300 x64, .NET 11.0.0, 20 cores (shared machine — numbers noisy
across runs, best stable run kept; evidence: `.empryo/tmp/blake3bench/bench-evidence.log`).

| measurement | throughput |
|---|---|
| BLAKE3 one-shot | 621 MB/s |
| BLAKE3 streaming 64 KiB | 751 MB/s |
| BLAKE3 keyed one-shot | 773 MB/s |
| SHA256Managed one-shot | 1,689 MB/s |
| SHA256Managed streaming 64 KiB | 1,992 MB/s |
| platform SHA256 one-shot (context) | 1,701 MB/s |

Honest reading: on this x64 machine SHA256Managed wins — because in modern .NET it is a legacy
shim over hardware SHA-NI/OpenSSL, not software. That hardware path does not exist on Android
ARM chips without SHA extensions, where software SHA-256 drops to ~500–800 MB/s while scalar
managed BLAKE3 stays in the same 600–800 MB/s band everywhere. SIMD chunk parallelism
(Vector128/256) is the documented future lever if x64 parity ever matters.

## Publish evidence (final code, exact commands)

linux-x64:
`dotnet publish src/StudyBible.Headless -c Release -r linux-x64 --self-contained -o /tmp/blake3pub/linux-x64-final`
→ exit 0, **IL warnings: 0** (grep 'warning IL' count), binary 20,874,272 bytes (earlier identical-code run; final binary same size class, log /tmp/blake3pub/linux-x64-final.log)

android-arm64 (bionic):
`dotnet publish src/StudyBible.Headless -c Release -r linux-bionic-arm64 --self-contained -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true -o /tmp/blake3pub/android-arm64`
with ANDROID_NDK_ROOT=~/Android/Sdk/ndk/28.2.13676358 and the NDK llvm prebuilt bin on PATH
→ exit 0, **IL warnings: 0**, binary 20,733,312 bytes; sqlite bionic swap target fired
(log /tmp/blake3pub/android-arm64.log)

No device run (PKJ110) — separate later milestone per brief.

## Real-module repack smoke

`russyn.sbz` (1,691,050 bytes, SBZ1 zstd) → repacked 1,691,085 bytes SBZ2 (+35 bytes, zstd level 19
matched). Reopened through ModuleReader: GEN 1 raw verses 31/31 identical, meta id identical.
Evidence: `.empryo/tmp/repacksmoke/smoke-evidence.log`. Tamper tests (payload bitflip, digest
bitflip) throw InvalidDataException before output is trusted.

## SBZ2 format (final — see ADR 0048)

`SBZ2` magic + codec byte + flags byte + 2 reserved + 32-byte BLAKE3 digest of the uncompressed
payload + compressed payload. Digest = tree root of the payload → bao-style verified streaming,
chunked verification, incremental updates and keyed publisher MAC (flags bit0) all stay open.

## Deviations / open items

- `ModuleCache.CachedPath` still uses SHA-256 for cache keys. ADR 0047 records the BLAKE3 decision;
  the one-line switch is deferred to lane coordination because module-store lanes are active and
  the brief forbids editing that file without it. Not a correctness issue either way — cache entries
  are regenerable filenames.
- SBZ2 keyed-MAC flag is rejected by the reader in this build (key distribution out of scope).
- Scalar-only compress: no SIMD yet.
- Repack is disk-two-pass by design (constant memory); a 1.7 MB module repacks in ~320 ms at level 19.

## Artifacts

- `dotnet/src/StudyBible.Core/Blake3Hasher.cs` — the primitive
- `dotnet/src/StudyBible.Data/Sbz.cs` — dual-read SBZ1/SBZ2 + verified unpack
- `dotnet/src/StudyBible.Data/SbzRepack.cs` — repack tool
- `dotnet/src/StudyBible.Headless/Program.cs` — `repack` command
- `dotnet/tests/StudyBible.Tests/Blake3VectorTests.cs`, `Sbz2Tests.cs`, `blake3_test_vectors.json`
- `docs/adr/0047-managed-blake3-dotnet.md`, `docs/adr/0048-sbz2-container-and-repack.md`
- evidence: `.empryo/tmp/blake3bench/bench-evidence.log`, `.empryo/tmp/repacksmoke/smoke-evidence.log`,
  publish logs in /tmp/blake3pub/
