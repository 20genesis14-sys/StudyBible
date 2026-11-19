//! Bounded disk cache of unpacked `.sbz` modules (ADR 0039).
//!
//! A `.sbz` stays the installed artifact; readers open a streamed,
//! atomically written `.sb` copy instead of deserializing the whole module
//! into RAM. The cache is regenerable: deleting it loses nothing.

use std::collections::HashSet;
use std::fmt;
use std::fs::{self, File};
use std::io::{self, BufReader, Read, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU32, Ordering};
use std::time::{Duration, SystemTime};

use sha2::{Digest, Sha256};

use crate::sbz::{self, Codec, HEADER_LEN, MAX_UNPACKED, SbzError};

/// Default budget of one cache directory.
pub const DEFAULT_BUDGET: u64 = 400 << 20;

/// Temporary files of crashed writers older than this are removed.
const STALE_TMP: Duration = Duration::from_secs(3600);

#[derive(Debug)]
pub enum CacheError {
    Io(io::Error),
    Sbz(SbzError),
}

impl fmt::Display for CacheError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Io(e) => write!(f, "кэш модулей: {e}"),
            Self::Sbz(e) => write!(f, "кэш модулей: {e}"),
        }
    }
}

impl std::error::Error for CacheError {}

impl From<io::Error> for CacheError {
    fn from(e: io::Error) -> Self {
        Self::Io(e)
    }
}

impl From<SbzError> for CacheError {
    fn from(e: SbzError) -> Self {
        Self::Sbz(e)
    }
}

/// Cache directory for modules stored next to `source`.
pub fn cache_dir_for(source: &Path) -> PathBuf {
    source
        .parent()
        .unwrap_or_else(|| Path::new("."))
        .join(".sbcache")
}

/// Cache file of `source` inside `dir`: the name carries the first 128 bits
/// of the SHA-256 of the whole `.sbz`, so a replaced module never reuses a
/// stale entry.
pub fn cached_path(source: &Path, dir: &Path) -> io::Result<PathBuf> {
    let mut f = File::open(source)?;
    let mut hasher = Sha256::new();
    let mut buf = vec![0u8; 1 << 16];
    loop {
        let n = f.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    let key: String = digest[..16].iter().map(|b| format!("{b:02x}")).collect();
    let stem = source
        .file_stem()
        .and_then(|s| s.to_str())
        .unwrap_or("module");
    Ok(dir.join(format!("{stem}-{key}.sb")))
}

/// Stream-decompress `source` into `target` through a unique temporary file.
/// The limit and codec rules are those of [`sbz::unpack`].
pub fn unpack_to(source: &Path, target: &Path) -> Result<(), CacheError> {
    static SEQ: AtomicU32 = AtomicU32::new(0);
    if let Some(dir) = target.parent() {
        fs::create_dir_all(dir)?;
    }
    let mut input = BufReader::new(File::open(source)?);
    let mut head = [0u8; HEADER_LEN];
    input.read_exact(&mut head).map_err(|_| SbzError::NotSbz)?;
    if !sbz::is_sbz(&head) {
        return Err(SbzError::NotSbz.into());
    }
    let codec = Codec::from_id(head[4]);
    let seq = SEQ.fetch_add(1, Ordering::Relaxed);
    let tmp = target.with_extension(format!("tmp.{}.{seq}", std::process::id()));
    let written = (|| -> Result<(), CacheError> {
        let mut out = File::create(&tmp)?;
        let n = match codec {
            Codec::Zstd => {
                let mut dec = ruzstd::decoding::StreamingDecoder::new(&mut input)
                    .map_err(|e| SbzError::Corrupt("zstd", e.to_string()))?;
                copy_limited(&mut dec, &mut out, "zstd")?
            }
            Codec::Brotli => copy_limited(
                &mut brotli_decompressor::Decompressor::new(&mut input, 4096),
                &mut out,
                "brotli",
            )?,
            other => return Err(SbzError::UnsupportedCodec(other).into()),
        };
        if n == 0 {
            return Err(SbzError::Corrupt("payload", "пустой модуль".into()).into());
        }
        out.sync_all()?;
        Ok(())
    })();
    if let Err(e) = written {
        let _ = fs::remove_file(&tmp);
        return Err(e);
    }
    if let Err(e) = fs::rename(&tmp, target) {
        let _ = fs::remove_file(&tmp);
        // A concurrent writer of the same identity may own the target now.
        if !target.exists() {
            return Err(e.into());
        }
    }
    Ok(())
}

fn copy_limited(dec: &mut dyn Read, out: &mut File, name: &'static str) -> Result<u64, CacheError> {
    let mut buf = vec![0u8; 1 << 16];
    let mut total: u64 = 0;
    loop {
        let n = dec
            .read(&mut buf)
            .map_err(|e| SbzError::Corrupt(name, e.to_string()))?;
        if n == 0 {
            return Ok(total);
        }
        total += n as u64;
        if total > MAX_UNPACKED as u64 {
            return Err(SbzError::TooLarge.into());
        }
        out.write_all(&buf[..n])?;
    }
}

/// Mark an entry as recently used (LRU order is the modification time).
pub fn touch(path: &Path) {
    if let Ok(f) = File::options().write(true).open(path) {
        let _ = f.set_modified(SystemTime::now());
    }
}

/// Remove least recently used entries until `dir` fits `budget` bytes.
/// Entries in `keep` are never removed, so the result may exceed the budget;
/// files that cannot be removed (open elsewhere) are skipped.
/// Returns the cached bytes left.
pub fn evict(dir: &Path, budget: u64, keep: &HashSet<PathBuf>) -> io::Result<u64> {
    let now = SystemTime::now();
    let mut entries = Vec::new();
    for e in fs::read_dir(dir)?.flatten() {
        let path = e.path();
        let Ok(md) = e.metadata() else { continue };
        let modified = md.modified().unwrap_or(SystemTime::UNIX_EPOCH);
        let name = path.file_name().and_then(|s| s.to_str()).unwrap_or("");
        if name.contains(".tmp.") {
            if now.duration_since(modified).unwrap_or_default() > STALE_TMP {
                let _ = fs::remove_file(&path);
            }
            continue;
        }
        if path.extension().and_then(|s| s.to_str()) == Some("sb") {
            entries.push((modified, md.len(), path));
        }
    }
    let mut total: u64 = entries.iter().map(|e| e.1).sum();
    entries.sort_by_key(|e| e.0);
    for (_, len, path) in entries {
        if total <= budget {
            break;
        }
        if keep.contains(&path) {
            continue;
        }
        if fs::remove_file(&path).is_ok() {
            total -= len;
        }
    }
    Ok(total)
}
