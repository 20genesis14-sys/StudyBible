# ADR 0039: Bounded disk cache for unpacked `.sbz` modules

Date: 2026-11-19. Status: accepted for implementation (owner-authorized
next-cycle plan, ADR 0041). Measurements decide whether it is kept.

## Context

Native readers open `.sbz` by decompressing the whole module into RAM and
`sqlite3_deserialize`. Every open module costs its full unpacked size in
process memory. ADR 0018 (v2) and OQ 47 (block VFS / `text_pack`) are the
long-term options; this change tests a cheaper step first.

## Decision

- `.sbz` stays the installed and transport artifact. On native open the
  bridge streams decompression into `<module dir>/.sbcache/<stem>-<key>.sb`
  and opens that file read-only with `PRAGMA mmap_size` (64 MiB cap per
  connection). Pages are loaded on demand by SQLite/OS instead of copied
  into the heap.
- Identity: `key` = first 128 bits of SHA-256 over the whole `.sbz` file.
  A replaced module gets a new cache file; the old one ages out.
- Safety: the existing `SBZ1` magic, codec and 1 GiB unpack limit apply to
  the streamed path. Output is written to a unique temporary file, synced and
  renamed; a failed or interrupted write never leaves a valid-looking entry.
  A cache hit is re-validated by the normal module open checks
  (application_id, schema); a failing entry is deleted and rebuilt once.
- Identity of the module is preserved: `Module::path()` reports the original
  `.sbz` path, so `.idx` caches, diagnostics and layer lookup are unchanged.
- Budget: 400 MiB per cache directory by default (owner amendment).
  Native Settings exposes an integer size from 100 to 2000 MiB, persisted
  across restarts and applied before module loading. Reducing it evicts
  unused entries immediately in active cache directories; other directories
  are trimmed on the next open, including warm hits. The UI calls these MB
  (one unit = 1,048,576 bytes), and explains pinned overflow.
  LRU by file modification time
  (touched on every hit). Entries used by open modules in this process are
  pinned and never evicted; if pinned entries alone exceed the budget, the
  cache overflows rather than failing an open. Stale temporary files older
  than one hour are removed. Locked files are skipped.
- Fallback: any cache failure (read-only/full disk, rename error) falls back
  to the previous in-memory open, so opening never gets worse than today.
  Module scanning (`list_modules`) keeps the in-memory path to avoid filling
  the cache with modules that are only listed.
- `Module::open_bytes` remains for tests and in-memory callers.

## Evidence required before keeping it

Measure the actual bridge path from fresh processes: one translation, then
two translations plus auxiliary layers, cold and warm, comparing peak working
set and open time for in-memory versus disk-cache opens. mmap is not an RSS
guarantee: mapped pages read count toward the working set. The 150 MB
one-translation requirement is unchanged. v2 and VFS decisions are not
cancelled by this change; they are revisited only with these measurements.

## Measurement 2026-11-19 (Windows desktop, release, store-level path)

`crates/studybible-store/examples/open_rss.rs`, a fresh process per run,
three runs each; workload per module: full book/verse-count scan, two
chapters, one search. Copies of the real modules in `tmp/m2-bench`.
Numbers were identical within ~1 MB across runs.

| Set | Mode | Open ms | Peak WS MB | Final WS MB |
|---|---|---|---|---|
| russyn | memory | 34-39 | 22.5 | 14.0 |
| russyn | disk cold / warm | 39-42 / 5 | 13.3 / 6.1 | 6.2 / 6.1 |
| eng-kjv2006 | memory | 119-121 | 61.4 | 30.6 |
| eng-kjv2006 | disk cold / warm | 133-142 / 9-10 | 13.2-14.0 / 6.4 | 6.5 / 6.4 |
| 5 modules* | memory | 483-499 | 182.8 | 135.2 |
| 5 modules* | disk cold / warm | 555-588 / 30-33 | 17.9-18.5 / 8.0 | 8.1 / 8.0 |

*russyn, eng-kjv2006, xrefs-consensus, strongs-step-ru, step-orig-idx:
23.9 MB `.sbz`, 126.7 MB cache. Cold open is 5-15 % slower (one write);
warm open is 7-15x faster. This is the store path, not the Flutter process,
and not a phone: Android accounting of mapped file pages, startup and
worst-case reading still need device measurement (M3). Finding: the
installed `semantic-vec.sbz` is a raw zstd frame without the `SBZ1` header,
so neither path opens it as `.sbz`; not changed here (data outside repo).

## Device check 2026-11-19 (OPPO PKJ110, Android 17 / API 37, release arm64)

APK SHA-256 `45852B87…887701`, installed over 1.1.1 with data kept. Settings
shows "Module cache 400 MB"; 50 is rejected, 650 persists across a forced
restart (after the userdata open-race fix, BUGS 2026-11-19), reset to 400.
`dumpsys meminfo` reading one translation (Synodal, 1 Kings 3): TOTAL PSS
355 MB, RSS 489 MB; native heap 43 MB, Unknown (Dart/engine) 48 MB, graphics
62 MB, Other mmap 88 MB almost entirely private clean (file pages the kernel
may reclaim). Home screen: PSS 219 MB. No same-device baseline of the
in-memory build was taken, so the saving is not measured on the phone; the
cache directory size is not readable from adb on a release build.
## Consequences

Disk use grows by the unpacked size of recently used modules, bounded by the
budget except for pinned overflow. The cache directory is regenerable and may
be deleted while the app is closed.
