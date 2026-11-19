//! Кэш-индекс FTS5: нормализация, пересечение слов, перестройка по хэшу.

use studybible_convert::usfm;
use studybible_store::{Meta, Module, ModuleWriter, SearchIndex};

const SRC: &str = "\\id GEN\n\\mt1 Бытие\n\
\\c 1\n\\p\n\
\\v 1 В начале сотворил Бог небо и землю.\n\
\\v 2 Земля же была безвидна и пуста.\n\
\\v 3 И сказал Бог: да будет свет. И стал свет.\n\
\\c 2\n\\v 1 Так совершены небо и земля.\n";

fn meta() -> Meta {
    Meta {
        id: "test".into(),
        language: "ru".into(),
        versification: "rsc".into(),
        ..Meta::default()
    }
}

fn module(dir: &tempfile::TempDir, name: &str, src: &str) -> (std::path::PathBuf, Module) {
    let path = dir.path().join(name);
    let b = usfm::parse(src).unwrap();
    let mut w = ModuleWriter::create(&path, &meta()).unwrap();
    w.add_book(b.code, 1, "Бытие", &b.header).unwrap();
    for ch in &b.chapters {
        w.add_chapter(b.code, ch).unwrap();
    }
    w.finish().unwrap();
    let m = Module::open(&path).unwrap();
    (path, m)
}

#[test]
fn basic_and_normalization() {
    let dir = tempfile::tempdir().unwrap();
    let (_, m) = module(&dir, "a.sb", SRC);
    let idx = SearchIndex::open(&dir.path().join("a.idx"), &m).unwrap();

    // Регистр безразличен.
    let hits = idx.search("СВЕТ", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].verse, 3);
    assert!(hits[0].snippet.contains('['), "сниппет метит совпадение");

    // Два слова — пересечение.
    let hits = idx.search("небо землю", 10).unwrap();
    assert_eq!(hits.len(), 1); // только 1:1 — «небо и землю»; 2:1 имеет «земля» без «небо»
    assert_eq!(hits[0].chapter, 1);
    assert_eq!(hits[0].verse, 1);

    // Слова из разных стихов не сходятся в один ответ.
    let hits = idx.search("начале совершены", 10).unwrap();
    assert!(hits.is_empty());

    // Ничего не найдено.
    assert!(idx.search("мамба", 10).unwrap().is_empty());
    // Пустой запрос — пустой результат, не ошибка.
    assert!(idx.search("", 10).unwrap().is_empty());
    assert!(idx.search("   ", 10).unwrap().is_empty());
}

#[test]
fn operators_phrase_prefix_glob() {
    let dir = tempfile::tempdir().unwrap();
    let (_, m) = module(&dir, "a.sb", SRC);
    let idx = SearchIndex::open(&dir.path().join("a.idx"), &m).unwrap();

    // Фраза — порядок слов важен.
    let hits = idx.search("\"начале сотворил\"", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].verse, 1);
    assert!(idx.search("\"сотворил начале\"", 10).unwrap().is_empty());
    // Незакрытая кавычка — всё до конца как фраза.
    assert_eq!(idx.search("\"да будет", 10).unwrap().len(), 1);

    // Префикс `w*`: «свет*» — «свет» в 1:3 (дважды — один стих).
    let hits = idx.search("свет*", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert!(hits.iter().all(|h| h.chapter == 1 && h.verse == 3));
    // Префикс + слово — AND.
    let hits = idx.search("св* стал", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].verse, 3);

    // `?` — односимвольный wildcard: «све?» → «свет», «земл?» → «земля»/«землю».
    let hits = idx.search("све?", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].verse, 3);
    assert!(hits[0].snippet.contains("[свет]"));
    let hits = idx.search("земл?", 10).unwrap();
    assert_eq!(hits.len(), 3); // «землю» (1:1), «земля» (2:1)… и «земля» в 1:2
    // Внутренняя `*` — тоже glob: «н*е» → «небо»/«небо.».
    let hits = idx.search("н*е", 10).unwrap();
    assert!(hits.iter().any(|h| h.verse == 1));
    // Glob AND слово.
    let hits = idx.search("земл? совершены", 10).unwrap();
    assert_eq!(hits.len(), 1);
    assert_eq!(hits[0].chapter, 2);
    // Glob без совпадений.
    assert!(idx.search("кот?", 10).unwrap().is_empty());
}

/// Модуль со встроенной `fts` старой версии нормализации — читатель
/// игнорирует её и строит кэш `.idx`.
#[test]
fn embedded_fts_old_version_falls_back() {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("emb.sb");
    let b = usfm::parse(SRC).unwrap();
    let mut w = ModuleWriter::create(&path, &meta()).unwrap();
    w.add_book(b.code, 1, "Бытие", &b.header).unwrap();
    for ch in &b.chapters {
        w.add_chapter(b.code, ch).unwrap();
    }
    w.build_search_index().unwrap();
    w.finish().unwrap();
    // Откатываем маркер на старую версию — как у модулей, собранных
    // до расширения нормализации (ключа вообще не было).
    {
        let conn = rusqlite::Connection::open(&path).unwrap();
        conn.execute("UPDATE meta SET value='1' WHERE key='norm_version'", [])
            .unwrap();
    }
    let m = Module::open(&path).unwrap();
    assert!(m.has_search_index());
    let cache = dir.path().join("emb.idx");
    let idx = SearchIndex::open(&cache, &m).unwrap();
    assert_eq!(idx.search("свет", 10).unwrap().len(), 1);
    assert!(cache.exists(), "старый fts должен откатываться на кэш");
}

/// Слой разметки с заданными ячейками (`links.strong`) поверх GEN 1.
fn layer_with(dir: &tempfile::TempDir, name: &str, cells: &[(u16, u16, u16, &str)]) -> Module {
    let gen_ = studybible_core::BookCode::new("GEN").unwrap();
    let lp = dir.path().join(name);
    let mut w = ModuleWriter::create(
        &lp,
        &Meta {
            id: "a-strongs".into(),
            kind: "layer".into(),
            ..Meta::default()
        },
    )
    .unwrap();
    w.add_book(gen_, 1, "Genesis", &Default::default()).unwrap();
    for (ch, verse, word, strong) in cells {
        w.add_link(
            gen_,
            *ch,
            &studybible_store::Link {
                verse: *verse,
                word: *word,
                strong: (*strong).into(),
                ..Default::default()
            },
        )
        .unwrap();
    }
    w.finish().unwrap();
    Module::open(&lp).unwrap()
}

/// Производные объекты слоя (`derive.rs`): быстрый путь по индексу даёт
/// **ту же** выдачу, что скан, — включая номер, стоящий в ячейке первым
/// вместе со списком (`H1254A H0776G`), и номер «только вторым»
/// (`H0776G H1254A`). Именно на первом случае пути расходились до
/// правки: точное равенство всей ячейки теряло стих `H1254A H0776G`.
#[test]
fn strong_fast_path_matches_scan() {
    let dir = tempfile::tempdir().unwrap();
    let (_, m) = module(&dir, "a.sb", SRC);

    let fast = layer_with(
        &dir,
        "fast.sb",
        &[
            (1, 1, 0, "H1254A"),
            (1, 1, 1, "H1254A H0776G"),
            (1, 2, 0, "H0776G H1254A"),
            (1, 3, 0, "H0430G"),
            (2, 1, 0, "H1254"),
        ],
    );
    // Скан-вариант: те же данные без производных объектов.
    let scan_path = dir.path().join("scan.sb");
    std::fs::copy(dir.path().join("fast.sb"), &scan_path).unwrap();
    rusqlite::Connection::open(&scan_path)
        .unwrap()
        .execute_batch("DROP INDEX IF EXISTS links_strong; DROP TABLE IF EXISTS links_extra;")
        .unwrap();
    let scan = Module::open(&scan_path).unwrap();

    assert!(
        fast.has_strong_fast_path(),
        "сборщик обязан создать индекс и links_extra"
    );
    assert!(!scan.has_strong_fast_path(), "без объектов — только скан");

    let idx = SearchIndex::without_cache(&m);
    for code in ["H1254A", "H1254", "H0776G", "H0430", "H9999"] {
        let a = idx
            .search_strong_words(code, usize::MAX, Some(&scan), &m)
            .unwrap();
        let b = idx
            .search_strong_words(code, usize::MAX, Some(&fast), &m)
            .unwrap();
        assert_eq!(a.len(), b.len(), "код {code}: число стихов");
        for (x, y) in a.iter().zip(&b) {
            assert_eq!(
                (x.book, x.chapter, x.verse, &x.words),
                (y.book, y.chapter, y.verse, &y.words),
                "код {code}"
            );
            assert_eq!(x.snippet, y.snippet, "код {code}: сниппет");
        }
    }
}
