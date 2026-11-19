//! Модуль v1: детерминизм хэша, метаданные, пропуски, неизвестные виды промежутков.

use rusqlite::Connection;
use studybible_convert::usfm;
use studybible_core::BookCode;
use studybible_store::{Meta, Module, ModuleError, ModuleWriter};

const SRC: &str = "\\id GEN\n\\h Бытие\n\\toc1 Бытие\n\
\\c 1\n\\p\n\\v 1 Первый.\\f + \\ft сноска\\f*\n\\v 2 Второй.\n\
\\c 3\n\\v 1 Третья глава.\n";

fn meta() -> Meta {
    Meta {
        id: "t".into(),
        language: "ru".into(),
        versification: "rsc".into(),
        ..Meta::default()
    }
}

fn build(path: &std::path::Path) {
    let b = usfm::parse(SRC).unwrap();
    let mut w = ModuleWriter::create(path, &meta()).unwrap();
    w.add_book(b.code, 1, "Бытие", &b.header).unwrap();
    for ch in &b.chapters {
        w.add_chapter(b.code, ch).unwrap();
    }
    w.finish().unwrap();
}

#[test]
fn hash_golden() {
    // spec/05 С-12: алгоритм content_hash заморожен — эталонное
    // значение для фиксированного источника SRC не должно меняться.
    let dir = tempfile::tempdir().unwrap();
    let p = dir.path().join("a.sb");
    build(&p);
    let h = Module::open(&p).unwrap().meta().content_hash.clone();
    assert_eq!(
        h,
        "24312d5a6770d09872b9f80791d4356f89377b93ad226cafff04b0cdd0fd65fe"
    );
}

#[test]
fn open_bytes_empty_and_garbage_rejected() {
    let p = std::path::Path::new("mem.sbz");
    assert!(matches!(
        Module::open_bytes(p, &[]),
        Err(ModuleError::BadFormat(_))
    ));
    assert!(Module::open_bytes(p, b"not a sqlite database at all").is_err());
}

#[test]
fn sbz_unpack_limit() {
    use studybible_store::sbz;
    let data = vec![b'a'; 4096];
    let mut z = sbz::MAGIC.to_vec();
    z.push(0);
    z.extend(ruzstd::encoding::compress_to_vec(
        &data[..],
        ruzstd::encoding::CompressionLevel::Fastest,
    ));
    assert_eq!(sbz::unpack(&z).unwrap(), data);
    assert_eq!(sbz::unpack_limited(&z, 4096).unwrap().len(), 4096);
    assert!(matches!(
        sbz::unpack_limited(&z, 4095),
        Err(sbz::SbzError::TooLarge)
    ));
}

#[test]
fn bad_span_slice_is_error() {
    // ADR 0022: t-спаны упакованного модуля лежат в span_pack —
    // портим start внутри блоба, эффект тот же.
    let dir = tempfile::tempdir().unwrap();
    let p = dir.path().join("a.sb");
    build(&p);
    let conn = Connection::open(&p).unwrap();
    let mut blob: Vec<u8> = conn
        .query_row(
            "SELECT blob FROM span_pack
             WHERE book_id=1 AND chapter=1 AND block=0",
            [],
            |r| r.get(0),
        )
        .unwrap();
    let mut entries = studybible_store::pack::decode_spans(&blob).unwrap();
    entries
        .iter_mut()
        .find(|e| e.verse == Some(1) && e.start.is_some())
        .unwrap()
        .start = Some(100000);
    blob = studybible_store::pack::encode_spans(&entries);
    conn.execute(
        "UPDATE span_pack SET blob=?1
         WHERE book_id=1 AND chapter=1 AND block=0",
        [&blob],
    )
    .unwrap();
    drop(conn);
    let m = Module::open(&p).unwrap();
    assert!(matches!(
        m.chapter(BookCode::new("GEN").unwrap(), 1),
        Err(ModuleError::BadFormat(_))
    ));
}

#[test]
fn out_of_range_numbers_are_errors() {
    let dir = tempfile::tempdir().unwrap();
    let p = dir.path().join("a.sb");
    build(&p);
    let conn = Connection::open(&p).unwrap();
    conn.execute("INSERT INTO marks VALUES(1, 1, 70000, 0, 0, NULL, '')", [])
        .unwrap();
    drop(conn);
    let m = Module::open(&p).unwrap();
    assert!(m.marks(BookCode::new("GEN").unwrap(), 1).is_err());
}
