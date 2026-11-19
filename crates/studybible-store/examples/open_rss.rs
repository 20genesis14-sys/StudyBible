//! Measure peak memory of opening `.sbz` modules in memory versus through
//! the disk cache (ADR 0039). Windows only; run each mode in a fresh process:
//! `cargo run --release -p studybible-store --example open_rss -- disk a.sbz b.sbz`

use std::path::Path;
use std::time::Instant;

use studybible_store::{Module, SearchIndex, cache, sbz};

#[cfg(windows)]
fn memory() -> (u64, u64) {
    #[repr(C)]
    #[derive(Default)]
    struct Counters {
        cb: u32,
        page_faults: u32,
        peak_working_set: usize,
        working_set: usize,
        quota_peak_paged: usize,
        quota_paged: usize,
        quota_peak_nonpaged: usize,
        quota_nonpaged: usize,
        pagefile: usize,
        peak_pagefile: usize,
    }
    unsafe extern "system" {
        fn GetCurrentProcess() -> isize;
        fn K32GetProcessMemoryInfo(process: isize, counters: *mut Counters, cb: u32) -> i32;
    }
    let mut c = Counters {
        cb: std::mem::size_of::<Counters>() as u32,
        ..Counters::default()
    };
    // SAFETY: `c` is a properly sized, writable PROCESS_MEMORY_COUNTERS with
    // `cb` set; the pseudo-handle of the current process needs no closing.
    let ok = unsafe { K32GetProcessMemoryInfo(GetCurrentProcess(), &mut c, c.cb) };
    assert!(ok != 0, "GetProcessMemoryInfo failed");
    (c.peak_working_set as u64, c.working_set as u64)
}

#[cfg(not(windows))]
fn memory() -> (u64, u64) {
    (0, 0)
}

fn open(mode: &str, path: &Path) -> Module {
    match mode {
        "mem" => {
            let raw = sbz::unpack(&std::fs::read(path).unwrap()).unwrap();
            Module::open_bytes(path, &raw).unwrap()
        }
        "disk" => {
            let dir = cache::cache_dir_for(path);
            let target = cache::cached_path(path, &dir).unwrap();
            if Module::open_as(&target, path).is_err() {
                cache::unpack_to(path, &target).unwrap();
            }
            Module::open_as(&target, path).unwrap()
        }
        other => panic!("mode {other}: mem | disk"),
    }
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let (mode, paths) = args.split_first().expect("mode and module paths");
    let (peak0, _) = memory();
    let t = Instant::now();
    let mut mods = Vec::new();
    for p in paths {
        let m = open(mode, Path::new(p));
        // Typical first use: the book/verse-count catalog (whole `verses`
        // scan, as the reader's module document), two chapters, one search.
        let counts: i64 = m
            .conn()
            .query_row(
                "SELECT count(*) FROM (SELECT book_id, chapter, count(*) FROM verses GROUP BY 1, 2)",
                [],
                |r| r.get(0),
            )
            .unwrap();
        eprintln!("{p}: {counts} chapters");
        let mut st = m
            .conn()
            .prepare("SELECT text FROM verses WHERE chapter IN (1, 3) LIMIT 120")
            .unwrap();
        let n = st.query_map([], |r| r.get::<_, String>(0)).unwrap().count();
        drop(st);
        let hits = if m.has_search_index() {
            SearchIndex::without_cache(&m)
                .search("свет", 20)
                .map(|h| h.len())
                .unwrap_or(0)
        } else {
            0
        };
        eprintln!("{p}: {n} verses, {hits} hits");
        mods.push(m);
    }
    let elapsed = t.elapsed();
    let (peak, ws) = memory();
    println!(
        "mode={mode} modules={} open_ms={} peak_mb={:.1} ws_mb={:.1} baseline_peak_mb={:.1}",
        mods.len(),
        elapsed.as_millis(),
        peak as f64 / 1048576.0,
        ws as f64 / 1048576.0,
        peak0 as f64 / 1048576.0
    );
}
