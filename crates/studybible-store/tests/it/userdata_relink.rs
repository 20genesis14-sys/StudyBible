//! Перепривязка записей к модулям (вопрос №12, этап Б):
//! миграция схемы 1→2, метаполя, `UserData::relink`.

use studybible_convert::usfm;
use studybible_core::BookCode;
use studybible_core::versification::{VerseKey, Versification};
use studybible_store::{Anchor, Bind, Kind, Meta, Module, ModuleWriter, UserData, canon_range};

const SRC: &str = "\\id GEN\n\\h Бытие\n\\toc1 Бытие\n\
\\c 1\n\\p\n\\v 1 Первый стих.\n\\v 2 Второй стих.\n\\v 3 Третий стих.\n\\v 4 Четвёртый стих.\n";

// «Обновлённая» редакция: стих 1 изменён и сдвинут на позицию 2.
const SRC2: &str = "\\id GEN\n\\h Бытие\n\\toc1 Бытие\n\
\\c 1\n\\p\n\\v 1 Первый стих (испр).\n\\v 2 Второй стих.\n\\v 3 Третий стих.\n\\v 4 Четвёртый стих.\n\\v 5 Пятый стих.\n";

fn meta(id: &str) -> Meta {
    Meta {
        id: id.into(),
        language: "ru".into(),
        versification: "rsc".into(),
        ..Meta::default()
    }
}

fn build(path: &std::path::Path, id: &str, src: &str) {
    let b = usfm::parse(src).unwrap();
    let mut w = ModuleWriter::create(path, &meta(id)).unwrap();
    w.add_book(b.code, 1, "Бытие", &b.header).unwrap();
    for ch in &b.chapters {
        w.add_chapter(b.code, ch).unwrap();
    }
    w.finish().unwrap();
}

fn anchor() -> Anchor<'static> {
    Anchor {
        module: "m1",
        book: BookCode::new("GEN").unwrap(),
        chapter: 1,
        verse: 1,
    }
}

/// Bind с canon, как пишут мост/CLI: vrs+hash модуля и org-диапазон якоря.
fn bind(m: &Module) -> Bind {
    let meta = m.meta();
    let (from, to) = Versification::builtin(&meta.versification)
        .and_then(|v| canon_range(v, VerseKey::new(anchor().book, 1, 1)))
        .map(|(f, t)| (Some(f), Some(t)))
        .unwrap_or_default();
    Bind {
        vrs: meta.versification.clone(),
        module_ver: meta.content_hash.clone(),
        canon_from: from,
        canon_to: to,
    }
}

#[test]
fn relink_moves_to_nearby_verse() {
    let dir = tempfile::tempdir().unwrap();
    let mp1 = dir.path().join("old.sb");
    build(&mp1, "m1", SRC);
    let old = Module::open(&mp1).unwrap();

    let ud = UserData::open(&dir.path().join("u.db")).unwrap();
    let id = ud
        .add_ex(
            Kind::Note,
            anchor(),
            "заметка",
            "Второй стих.", // запись висела на стихе 1 с этим контекстом
            &bind(&old),
        )
        .unwrap();

    // Модуль обновился: у стиха 1 другой текст, «Второй стих.» уехал на v=2…
    // нет — в SRC2 «Второй стих.» остался на v=2, якорь v=1 не совпадёт.
    let mp2 = dir.path().join("new.sb");
    build(&mp2, "m1", SRC2);
    let s = ud.relink(|_| Some(Module::open(&mp2).unwrap())).unwrap();
    assert_eq!(s.moved, 1, "{s:?}");
    assert!(s.orphaned.is_empty());

    let e = ud
        .entries(Kind::Note, None)
        .unwrap()
        .into_iter()
        .find(|e| e.id == id)
        .unwrap();
    assert_eq!(e.verse, 2);
    assert_eq!(e.vrs, "rsc");
    assert_eq!(e.rev, 2, "переезд поднял ревизию для синхронизации");
}

#[test]
fn orphan_when_context_gone() {
    let dir = tempfile::tempdir().unwrap();
    let mp1 = dir.path().join("old.sb");
    build(&mp1, "m1", SRC);
    let old = Module::open(&mp1).unwrap();

    let ud = UserData::open(&dir.path().join("u.db")).unwrap();
    let id = ud
        .add_ex(
            Kind::Note,
            anchor(),
            "",
            "Такого текста нет нигде",
            &bind(&old),
        )
        .unwrap();

    let mp2 = dir.path().join("new.sb");
    build(&mp2, "m1", SRC2);
    let s = ud.relink(|_| Some(Module::open(&mp2).unwrap())).unwrap();
    assert_eq!(s.orphaned, vec![id.clone()]);
    // Запись не тронута.
    let e = ud
        .entries(Kind::Note, None)
        .unwrap()
        .into_iter()
        .find(|e| e.id == id)
        .unwrap();
    assert_eq!(e.verse, 1);
    assert_eq!(e.rev, 1);
}
