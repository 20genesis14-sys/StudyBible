# Stage 2 — Step 1: Android .sbz crypto path and production .sbcache (2026-12-19/20)

Lane: worktree mito-stage2-sbz-cache, branch mito/stage2-sbz-cache. First milestone of
DOTNET-STAGE2-PLAN-2026-12-19.md (Stage 2, item 1). Owner-facing report; no external
publishing. Lands in commit 381629f "dotnet: managed SHA-256 + bounded .sbcache
(LRU 400 MiB)". The file name keeps the milestone date requested by the lane brief;
the work and measurements were made on 2026-12-20 MSK.

## 1. Goal and boundaries

Goal: make the real production path work on Android — opening a real .sbz module on
the device through the bounded disk cache (.sbcache), exactly as a user install would.
Stage 1 (M7) proved rendering on PKJ110 only because a pre-unpacked .sb was pushed to
the device, bypassing crypto entirely (deviation log item 11). This step removes that
bypass.

Boundaries (what this step is not):

- no userdata.db, no Strong's layers, no original-language index, no semantic search;
- no UI work — the headless render harness is the evidence vehicle, as in M6/M7;
- no ISearchEngine port decision, no ONNX accentuation adapter, no ICU work beyond
  what Stage 1 already established;
- the module format is unchanged — the .sbz container, the cache key derivation
  (first 128 bits of the source SHA-256) and the .sbcache layout mirror the Rust
  cache.rs semantics byte-for-byte;
- Flutter/Rust sides untouched; Rust remains the oracle.

## 2. Decision: managed SHA-256

`SHA256.Create()` on Linux/Android NativeAOT resolves to the OpenSSL shim, and
Android ships no libssl — the published app dies with 'Cannot get required symbol
a2d_ASN1_OBJECT' before a single module opens. The digest here is not a security
primitive: it only names a regenerable cache entry whose content is revalidated by
SQLite on every open, so collision or preimage resistance beyond what SHA-256
trivially gives in pure arithmetic buys nothing. A managed implementation is ~100
lines of branch-free arithmetic over 64 KiB streaming blocks, adds no NuGet package,
no native library, no IL2xxx/IL3xxx trimming surface, and hashing a 5–10 MiB .sbz
costs tens of milliseconds at worst (~28 ms for 8 MiB streamed through ComputeHash,
measured on the host) once per module install — not measurable against the
decompress-and-write that follows it. Dropping the OpenSSL dependency entirely is
worth infinitely more than the theoretical speed of a hardware-accelerated native
hash the platform cannot load.

Implementation: `Sha256Managed` (dotnet/src/StudyBible.Data/Sha256Managed.cs) — pure
managed FIPS 180-4, streamed in 64 KiB blocks, no use of
System.Security.Cryptography anywhere on the hash path (verified by grep: the only
remaining mention of `SHA256.Create` in dotnet/src is the doc comment inside
Sha256Managed.cs itself).

**Rejected alternative: libssl from the NDK ports.** Carrying a ported libssl into
the NativeAOT binary would (a) add a large native dependency to every Android build
for exactly one hash of one file per module install, (b) reintroduce the
symbol-resolution fragility that caused the original crash (the bionic OpenSSL shim
expects the platform libssl ABI), (c) expand the trimming/keep surface with
IL2xxx/IL3xxx risk for zero functional gain, and (d) pull a security library into
the supply chain for a non-security use. Recorded as rejected; not revisited unless
a real security primitive (TLS, signature verification) ever needs OpenSSL on
device — at which point the cache hash still would not share it.

## 3. Implementation summary

### New cache semantics (ModuleCache.cs, mirrors Rust cache.rs)

- **LRU with a budget** — `DefaultBudgetBytes = 400 MiB` (same as Rust
  DEFAULT_BUDGET). After every unpack the directory is trimmed: entries are sorted
  by modification time, least-recently-used first, and deleted until the total fits
  the budget.
- **Touch/keep-set** — a cache hit refreshes the entry's mtime (`Touch`); entries
  pinned by this process (every path it unpacked or hit this run) are passed to
  `Evict` as the keep set and are never evicted, so the directory may exceed the
  budget rather than delete a live module. Eviction failures never fail an open.
- **Stale temporary cleanup** — writer-crash leftovers matching `.tmp.` older than
  `StaleTmpSeconds = 3600` are deleted during eviction passes.
- **Atomic write** — unpack goes to a unique `target.tmp.<pid>.<guid>` file,
  fsynced, validated (see below), then moved into place with an atomic rename; a
  losing concurrent writer deletes its own tmp.
- **Rebuild-once** — `ModuleReader.Open` catches a failure of the cached copy,
  deletes it and unpacks once more from the source, mirroring Rust
  open_via_disk_cache; the `Open(path, cacheDirectory)` signature is unchanged.
- **Corrupt-input handling** — the empirical exception behavior of the decompressors
  was probed directly (2026-12-20, ZstdSharp.Port): a garbage zstd frame throws
  `ZstdSharp.ZstdException`, which derives **directly from System.Exception** —
  outside the IOException tree, so a catch(IOException) silently misses it;
  truncated zstd surfaces as a bare `EndOfStreamException`; a truncated
  `BrotliStream` is **silent** — Read returns 0 exactly like a clean EOF, producing
  a truncated output with no error at all. The first two are wrapped as
  `InvalidDataException` ("module: corrupt compressed stream") which
  `ModuleReader.Open` maps to `ModuleException.BadFormat`. The brotli case is
  caught by `ValidateSqliteImage`: before any bytes enter the cache, the unpacked
  payload is checked against the SQLite header — the 16-byte magic, the page size,
  and page size × page count must fit the actual file length. No partial target and
  no leftover tmp survive any of these paths.

### Public API of ModuleCache

```
public const long DefaultBudgetBytes = 400L << 20;   // 400 MiB
public const long StaleTmpSeconds = 3600;
public static string DefaultDirectoryFor(string source);
public static string CachedPath(string source, string cacheDirectory);
public static string EnsureUnpacked(string source, string cacheDirectory);
public static string EnsureUnpacked(string source, string cacheDirectory, long budgetBytes);
public static void   Touch(string path);
public static long   Evict(string dir, long budgetBytes, ISet<string>? keep = null);
```

A plain .sb source is never cached: `IsSbz` is probed first and a non-sbz path is
returned unchanged.

## 4. Deviations recorded

### (a) Sub-5-byte input classifies as Sqlite, not BadFormat — closed-accepted

A file shorter than the 5-byte SBZ1 header fails the `IsSbz` sniff, so
`EnsureUnpacked` passes it through as a plain .sb untouched; SQLite then rejects it
and the caller sees `ModuleException` of kind **Sqlite** rather than **BadFormat**.
The Rust original differs slightly here: its 4-byte sniff treats the bare prefix
"SBZ1" as an sbz. Recorded as **closed-accepted**, reasoning: the failure itself is
correct and clean — garbage input is refused before any cache write, so there is no
cache pollution either way; the difference is only which error label a 0–4 byte
non-module carries, a diagnostic detail with no behavioral consequence; and fixing
it would mean adding a special-case sniff for inputs that can never be valid
modules. If a future reviewer disagrees, the fix is a two-line length check in
`EnsureUnpacked`.

### (b) Non-writable .sbcache crashes instead of a clean error — closed by e959032

Found on device during the PKJ110 run (2026-12-20): when the .sbcache directory is
not writable, the unpack path died with an **unhandled IOException (exit 134)**
instead of surfacing a clean ModuleException. **Closed** by commit e959032
"dotnet data: harden sbz cache open failures": a non-writable or uncreatable cache
directory now surfaces a clean catchable `ModuleException` of kind **Io** naming
the directory ("module cache directory is not writable: …"), with the temporary
file removed and no cache pollution. Evidence on scratch: a `u-w` cache directory
and a non-writable parent both produce the clean error, and after restoring write
permission the module opens fine — the failure leaves nothing half-written behind.
The same commit fixed three reviewer-found defects in the retry path:

- **SQLite Pooling=false** — with pooled connections a reopened pooled connection
  could serve stale reads and defeat the rebuild-once logic in-process;
- **connection disposed on Open() throw** — the connection is now opened inside the
  try that disposes it on failure;
- **retry restricted to a pre-existing cached entry** — `EnsureUnpacked` reports
  whether it reused an existing entry, and the rebuild-once branch fires only when
  the invalid bytes came from the cache, never for a fresh unpack of a corrupt
  source (which would otherwise be pointlessly unpacked twice).

One further commit closes the last observable symptom of the same defect: e959032 left
the failure as a clean catchable `ModuleException`, but an exception escaping `Main`
still aborted the process. Commit **91e233c** "headless: catch
ModuleException/IOException at top level, clean exit 2" makes the harness print the
single stderr line and exit **2** — verified on device in §5.

Regression coverage: dotnet test **85/85 green** — the 63 of the first commit plus
22 new tests (commits 1dfbe74, a1a17ab, 0cfa188) pinning the SHA-256 vectors and
the russyn cache key, cache constants, LRU/eviction semantics, corrupt-input
handling and the non-writable-cache error. Independent reviewer verdict after the
fix: **PASS (round 2)** — all findings fixed and re-verified.

### (c) Publish/test numbers after the test and fix lanes

Test count resolved: **85/85 green** (63 + 22 new, see §4b) — final. Post-fix
publish at commit 0cfa188: bionic-arm64 **0 warnings** (grep count of the publish
log, .empryo/tmp/stage2-device/postfix/pub-bionic.log), binary **20,546,848 bytes**.
The linux-x64 numbers in §5 predate e959032; the fix touches only failure paths
(no change to the happy path). The post-fix **device** re-run at commit 91e233c is
recorded in §5 — ALL-PASS on russyn, clean exit 2 on the non-writable cache.

## 5. Evidence

### Host (linux-x64, commit 381629f)

- **SHA vectors: 5/5 pass** — FIPS 180-4 known-answer vectors against Sha256Managed.
- **Cache-name parity with sha256sum** — independent re-verification in this lane:
  `sha256sum` of the real assets gives russyn.sbz =
  77d9be76e7a63ac190962c7864252205… and eng-kjv2006.sbz =
  2f63374ccc5822496903e2904e5fdf9f…; the first 128 bits lowercase-hex produce exactly
  the cache entry names the Rust side would produce:
  - `russyn-77d9be76e7a63ac190962c7864252205.sb`
  - `eng-kjv2006-2f63374ccc5822496903e2904e5fdf9f.sb`
- **dotnet test: 85/85 green** — the 63 tests of commit 381629f plus 22 new
  xunit tests from the test lane (SHA-256 FIPS vectors and russyn cache-key parity,
  cache constants, LRU/eviction, corrupt input, non-writable cache error;
  commits 1dfbe74, a1a17ab, 0cfa188).
- **dotnet publish linux-x64: 0 warnings**, IL2xxx/IL3xxx count 0.
- **Render proof: ALL-PASS** on the headless harness, and the layout TSV is
  **cmp-identical** against the pre-change baseline — the cache change does not
  alter a single laid-out glyph position.

### Device (PKJ110, android-arm64) — pre-fix run, 2026-12-20

The device run passed on the happy path; the non-writable-cache defect of §4b was
found in the same run and is being fixed separately. Numbers as reported by the
publish/device lane (artifacts in `.empryo/tmp/stage2-device/fixed/`):

- publish linux-x64: **18 s**, binary **20,870,128 B**; publish bionic-arm64:
  **16 s**, binary **20,546,080 B** plus `libe_sqlite3.so` **1,771,632 B**;
  **0 warnings both RIDs**;
- russyn and eng-kjv2006 opened on device **from the real .sbz path** — cache
  entries created on device: russyn-… **8,069,120 B**, eng-kjv2006-…
  **25,083,904 B**;
- render **ALL-PASS** on both modules; layout TSV **byte-identical**, raster
  **pixel-identical** with the host/Stage 1 baselines;
- warm-cache reuse with mtime touch confirmed: warm open **~469 ms** vs
  cold-reunpack **~535 ms**;
- **post-fix:** the non-writable-cache error path is closed on scratch evidence
  (§4b) and reviewer round 2 PASS; post-fix publish verified 0 warnings (§4c).
  The on-device re-run of the fixed build happened on 2026-12-20 ~13:04 — see the
  postfix2 run below.

### Device (PKJ110, android-arm64) — post-fix run (postfix2), 2026-12-20 ~13:04

Build of commit 91e233c; artifacts in `.empryo/tmp/stage2-device/postfix2/`.
Facts as reported by the publish/device lane:

- publish linux-bionic-arm64: **0 warnings**, binary **20,547,288 B**
  (`pub-bionic.log`);
- russyn RUT 1 **RENDER-RESULT: ALL-PASS**, DEVRC=0 (`normal-run.log`);
- non-writable cache (chmod u-w, russyn cache entry removed): one clean stderr line,
  exact — `I/O: module cache directory is not writable:
  /data/local/tmp/studybible-pilot/.sbcache` — device exit code **2**, no
  "Aborted", no stack trace (`nonwritable-run.log`): the exit-134 crash of §4b is
  gone on device;
- recovery after chmod u+w: **RENDER-RESULT: ALL-PASS**, DEVRC=0
  (`recovery-run.log`);
- warm-cache hit without re-unpack was already shown in the first post-fix run
  (`.empryo/tmp/stage2-device/postfix/`: cache-entry mtime advanced, eng-kjv2006
  run 1 + run 2 ALL-PASS) and was not re-measured in postfix2.

## Open questions / next-lane items

- Post-fix device evidence: **landed** — postfix2 run of commit 91e233c, 2026-12-20
  ~13:04 on PKJ110 (see §5). Everything in this step is final — reviewer round 2
  PASS, 85/85 tests, 0-warning publish, ALL-PASS on device. No follow-up commit is
  outstanding; the milestone's device evidence is no longer pre-fix-plus-scratch.
- The broader Stage 2 scope (userdata.db, Strong's layers, ISearchEngine decision,
  ONNX, ICU culture/collation) is untouched here by design.
