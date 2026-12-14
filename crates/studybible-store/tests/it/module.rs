//! Формат модуля v1: круговая запись/чтение и защищённое открытие.

use std::fs;

use rusqlite::Connection;
use studybible_convert::usfm;
use studybible_store::{Meta, Module, ModuleError, ModuleWriter};

const GEN_USFM: &str = "\\id GEN Russian test\n\
\\h Бытие\n\
\\toc1 Бытие\n\
\\mt1 Бытие\n\
\\c 1\n\
\\p\n\
\\v 1 В начале сотворил Бог небо и землю.\n\
\\v 2 Земля же была безвидна и пуста.\n\
\\s1 Отделение света\n\
\\v 3 И сказал Бог: да будет свет.\\f + \\ft Сноска.\\f* И стал свет.\n\
\\c 2\n\
\\v 1 Так совершены небо и земля.\n";

fn meta() -> Meta {
    Meta {
        id: "test-syn".into(),
        title: "Синодальный".into(),
        language: "ru".into(),
        direction: "ltr".into(),
        versification: "rsc".into(),
        name_profile: "syn".into(),
        book_order: "syn".into(),
        version: "1.0.0".into(),
        license: "public domain".into(),
        attribution: "eBible.org".into(),
        source: "russyn".into(),
        ..Meta::default()
    }
}

fn build(path: &std::path::Path) -> usfm::Book {
    let book = usfm::parse(GEN_USFM).unwrap();
    let mut w = ModuleWriter::create(path, &meta()).unwrap();
    w.add_book(book.code, 1, "Бытие", &book.header).unwrap();
    for ch in &book.chapters {
        w.add_chapter(book.code, ch).unwrap();
    }
    w.finish().unwrap();
    book
}

#[test]
fn defensive_open() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("gen.sb");
    build(&path);
    let m = Module::open(&path).unwrap();

    // Только чтение.
    let r = m.conn().execute("CREATE TABLE t(x)", []);
    assert!(r.is_err(), "запись запрещена");
    // Формулы в схеме отключены.
    assert!(m.conn().execute("SELECT load_extension('x')", []).is_err());
}

#[test]
fn file_open_caps_sqlite_memory_windows() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("gen.sb");
    build(&path);
    let m = Module::open(&path).unwrap();
    let mmap: i64 = m
        .conn()
        .query_row("PRAGMA mmap_size", [], |row| row.get(0))
        .unwrap();
    let cache: i64 = m
        .conn()
        .query_row("PRAGMA cache_size", [], |row| row.get(0))
        .unwrap();
    assert_eq!(mmap, 8 << 20, "per-connection mmap window stays capped");
    assert_eq!(cache, -2000, "negative cache_size means a 2 MiB KiB budget");
}

#[test]
fn rejects_bad_files() {
    let dir = tempfile::tempdir().unwrap();

    // Не SQLite.
    let garbage = dir.path().join("garbage.sb");
    fs::write(&garbage, b"not a database").unwrap();
    assert!(matches!(
        Module::open(&garbage),
        Err(ModuleError::Sqlite(_)) | Err(ModuleError::BadFormat(_))
    ));

    // SQLite без нашей схемы.
    let plain = dir.path().join("plain.db");
    Connection::open(&plain)
        .unwrap()
        .execute_batch("CREATE TABLE x(y)")
        .unwrap();
    assert!(matches!(
        Module::open(&plain),
        Err(ModuleError::BadFormat(_))
    ));

    // Модуль с неверной версией формата.
    let wrong = dir.path().join("wrong.sb");
    build(&wrong);
    Connection::open(&wrong)
        .unwrap()
        .execute("UPDATE meta SET value='99' WHERE key='format_version'", [])
        .unwrap();
    assert!(matches!(
        Module::open(&wrong),
        Err(ModuleError::BadFormat(_))
    ));

    // Модуль с неподдерживаемой обязательной возможностью.
    let need = dir.path().join("need.sb");
    build(&need);
    Connection::open(&need)
        .unwrap()
        .execute(
            "UPDATE meta SET value='encryption' WHERE key='required'",
            [],
        )
        .unwrap();
    assert!(matches!(
        Module::open(&need),
        Err(ModuleError::UnsupportedFeature(_))
    ));

    // Модуль без таблицы.
    let truncated = dir.path().join("truncated.sb");
    build(&truncated);
    Connection::open(&truncated)
        .unwrap()
        .execute("DROP TABLE spans", [])
        .unwrap();
    assert!(matches!(
        Module::open(&truncated),
        Err(ModuleError::BadFormat(_))
    ));
}
