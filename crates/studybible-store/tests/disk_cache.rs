//! Disk cache of unpacked `.sbz` modules (ADR 0039).

use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};

use studybible_convert::usfm;
use studybible_store::cache::{self, CacheError};
use studybible_store::sbz::SbzError;
use studybible_store::{Meta, Module, ModuleWriter, SearchIndex};

const SRC: &str = "\\id GEN\n\\mt1 Бытие\n\
\\c 1\n\\p\n\
\\v 1 В начале сотворил Бог небо и землю.\n\
\\v 2 Земля же была безвидна и пуста.\n\
\\v 3 И сказал Бог: да будет свет. И стал свет.\n";

fn meta(id: &str) -> Meta {
    Meta {
        id: id.into(),
        language: "ru".into(),
        versification: "rsc".into(),
        ..Meta::default()
    }
}

/// Raw-block zstd frame (RFC 8878), as in tests/search.rs.
fn zstd_raw_frame(data: &[u8]) -> Vec<u8> {
    let mut out = Vec::with_capacity(data.len() + 16);
    out.extend_from_slice(&0xFD2FB528u32.to_le_bytes());
    out.push(0x00);
    out.push(0x70);
    let mut rest = data;
    loop {
        let n = rest.len().min(1 << 16);
        let (chunk, tail) = rest.split_at(n);
        let last = u32::from(tail.is_empty());
        out.extend_from_slice(&(last | (chunk.len() as u32) << 3).to_le_bytes()[..3]);
        out.extend_from_slice(chunk);
        if last == 1 {
            return out;
        }
        rest = tail;
    }
}

/// Build `<name>.sbz` with an embedded FTS index; returns its path.
fn sbz(dir: &Path, name: &str, id: &str, src: &str) -> PathBuf {
    let sb = dir.join(format!("{name}.build.sb"));
    let b = usfm::parse(src).unwrap();
    let mut w = ModuleWriter::create(&sb, &meta(id)).unwrap();
    w.add_book(b.code, 1, "Бытие", &b.header).unwrap();
    for ch in &b.chapters {
        w.add_chapter(b.code, ch).unwrap();
    }
    w.build_search_index().unwrap();
    w.finish().unwrap();
    let raw = fs::read(&sb).unwrap();
    fs::remove_file(&sb).unwrap();
    let mut out = studybible_store::sbz::MAGIC.to_vec();
    out.push(0);
    out.extend_from_slice(&zstd_raw_frame(&raw));
    let path = dir.join(format!("{name}.sbz"));
    fs::write(&path, out).unwrap();
    path
}

fn open_cached(src: &Path) -> Module {
    let dir = cache::cache_dir_for(src);
    let target = cache::cached_path(src, &dir).unwrap();
    if !target.exists() {
        cache::unpack_to(src, &target).unwrap();
    }
    Module::open_as(&target, src).unwrap()
}

fn sb_files(dir: &Path) -> Vec<PathBuf> {
    let mut v: Vec<_> = fs::read_dir(dir)
        .unwrap()
        .flatten()
        .map(|e| e.path())
        .collect();
    v.sort();
    v
}

#[test]
fn cached_module_reads_text_search_and_keeps_source_identity() {
    let tmp = tempfile::tempdir().unwrap();
    let src = sbz(tmp.path(), "a", "a", SRC);
    let m = open_cached(&src);
    assert_eq!(m.path(), src.as_path(), "path() must report the .sbz");
    assert_eq!(m.meta().id, "a");
    let idx = SearchIndex::open(&tmp.path().join("a.idx"), &m).unwrap();
    assert_eq!(idx.search("свет", 10).unwrap()[0].verse, 3);
    assert!(!idx.search("све?", 10).unwrap().is_empty());
    // A second open is a hit on the same file, not a new entry.
    drop(idx);
    let again = open_cached(&src);
    assert_eq!(again.meta().id, "a");
    assert_eq!(sb_files(&cache::cache_dir_for(&src)).len(), 1);
}

#[test]
fn replaced_source_gets_a_new_identity() {
    let tmp = tempfile::tempdir().unwrap();
    let src = sbz(tmp.path(), "m", "first", SRC);
    let dir = cache::cache_dir_for(&src);
    let before = cache::cached_path(&src, &dir).unwrap();
    sbz(tmp.path(), "m", "second", SRC);
    let after = cache::cached_path(&src, &dir).unwrap();
    assert_ne!(before, after);
    assert_eq!(open_cached(&src).meta().id, "second");
}

#[test]
fn eviction_removes_oldest_unpinned_and_keeps_pinned() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join(".sbcache");
    fs::create_dir_all(&dir).unwrap();
    let old = dir.join("old-1.sb");
    let mid = dir.join("mid-2.sb");
    let new = dir.join("new-3.sb");
    for (p, age) in [(&old, 300), (&mid, 200), (&new, 100)] {
        fs::write(p, vec![0u8; 1000]).unwrap();
        let t = std::time::SystemTime::now() - std::time::Duration::from_secs(age);
        fs::File::options()
            .write(true)
            .open(p)
            .unwrap()
            .set_modified(t)
            .unwrap();
    }
    let keep: HashSet<PathBuf> = [old.clone()].into();
    let left = cache::evict(&dir, 2000, &keep).unwrap();
    assert_eq!(left, 2000);
    assert!(old.exists(), "pinned entry survives even when oldest");
    assert!(!mid.exists(), "oldest unpinned entry goes first");
    assert!(new.exists());
    // Pinned entries alone may exceed the budget: overflow, not failure.
    let keep: HashSet<PathBuf> = [old.clone(), new.clone()].into();
    assert_eq!(cache::evict(&dir, 500, &keep).unwrap(), 2000);
}

#[test]
fn touch_moves_entry_to_most_recent() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().to_path_buf();
    let a = dir.join("a-1.sb");
    let b = dir.join("b-2.sb");
    for (p, age) in [(&a, 300), (&b, 100)] {
        fs::write(p, vec![0u8; 1000]).unwrap();
        let t = std::time::SystemTime::now() - std::time::Duration::from_secs(age);
        fs::File::options()
            .write(true)
            .open(p)
            .unwrap()
            .set_modified(t)
            .unwrap();
    }
    cache::touch(&a);
    cache::evict(&dir, 1000, &HashSet::new()).unwrap();
    assert!(a.exists() && !b.exists());
}

#[test]
fn corrupt_and_foreign_containers_fail_without_leftovers() {
    let tmp = tempfile::tempdir().unwrap();
    let dir = tmp.path().join(".sbcache");
    // zlib magic instead of SBZ1 (the 2026-10-19 shadowing bug).
    let zlib = tmp.path().join("z.sbz");
    fs::write(&zlib, [0x78, 0xDA, 1, 2, 3, 4, 5]).unwrap();
    let target = cache::cached_path(&zlib, &dir).unwrap();
    assert!(matches!(
        cache::unpack_to(&zlib, &target),
        Err(CacheError::Sbz(SbzError::NotSbz))
    ));
    // Truncated zstd frame after a valid header.
    let src = sbz(tmp.path(), "t", "t", SRC);
    let bytes = fs::read(&src).unwrap();
    fs::write(&src, &bytes[..bytes.len() / 2]).unwrap();
    let target = cache::cached_path(&src, &dir).unwrap();
    assert!(cache::unpack_to(&src, &target).is_err());
    assert!(!target.exists());
    if dir.exists() {
        assert!(sb_files(&dir).is_empty(), "no entry or tmp file may remain");
    }
}

#[test]
fn invalid_cache_entry_is_rejected_by_module_checks() {
    let tmp = tempfile::tempdir().unwrap();
    let src = sbz(tmp.path(), "v", "v", SRC);
    let dir = cache::cache_dir_for(&src);
    let target = cache::cached_path(&src, &dir).unwrap();
    fs::create_dir_all(&dir).unwrap();
    fs::write(&target, b"not sqlite").unwrap();
    assert!(Module::open_as(&target, &src).is_err());
}
