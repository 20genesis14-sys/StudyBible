//! Пользовательская база: ошибки импорта, фильтры, надгробия, ревизии.

use studybible_core::BookCode;
use studybible_store::{Anchor, Kind, UserData};

fn anchor<'a>(module: &'a str, book: &'a str, ch: u16, v: u16) -> Anchor<'a> {
    Anchor {
        module,
        book: BookCode::new(book).unwrap(),
        chapter: ch,
        verse: v,
    }
}

#[test]
fn tombstone_propagates_on_import() {
    let dir = tempfile::tempdir().unwrap();
    let db1 = UserData::open(&dir.path().join("a.db")).unwrap();
    let db2 = UserData::open(&dir.path().join("b.db")).unwrap();

    let id = db1
        .add(Kind::Note, anchor("syn", "GEN", 1, 1), "текст", "")
        .unwrap();
    let z1 = dir.path().join("1.zip");
    db1.export_zip(&z1).unwrap();
    db2.import_zip(&z1).unwrap();
    assert_eq!(db2.entries(Kind::Note, None).unwrap().len(), 1);

    // Удаляем во второй базе, импортируем обратно в первую — должно исчезнуть.
    std::thread::sleep(std::time::Duration::from_millis(5));
    db2.remove(&id).unwrap();
    let z2 = dir.path().join("2.zip");
    db2.export_zip(&z2).unwrap();
    let s = db1.import_zip(&z2).unwrap();
    assert_eq!(s.updated, 1, "надгробие обновило запись");
    assert!(db1.entries(Kind::Note, None).unwrap().is_empty());
}

#[test]
fn reopen_same_db() {
    let dir = tempfile::tempdir().unwrap();
    let p = dir.path().join("u.db");
    let id = {
        let db = UserData::open(&p).unwrap();
        db.add(Kind::Note, anchor("syn", "GEN", 1, 1), "x", "")
            .unwrap()
    };
    // Повторное открытие: записи и device сохранились.
    let db = UserData::open(&p).unwrap();
    let e = db.entries(Kind::Note, None).unwrap();
    assert_eq!(e.len(), 1);
    assert_eq!(e[0].id, id);
}
