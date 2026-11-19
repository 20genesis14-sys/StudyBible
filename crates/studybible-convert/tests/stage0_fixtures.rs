//! Испытательные наборы Этапа 0, которым нужны файлы: список канона пользователя
//! и тексты Библии из `STUDYBIBLE_DATA` (по умолчанию `../StudyBible-data`).
//! Проверки по текстам пропускаются с сообщением, если каталога нет.

use std::collections::{BTreeSet, HashMap};
use std::fs;
use std::path::{Path, PathBuf};

use studybible_convert::usfm;
use studybible_core::{BookCode, Versification};

fn repo() -> PathBuf {
    Path::new(env!("CARGO_MANIFEST_DIR")).join("../..")
}

pub fn texts_dir() -> Option<PathBuf> {
    let dir = std::env::var_os("STUDYBIBLE_DATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| repo().join("../StudyBible-data"))
        .join("sources");
    if dir.is_dir() {
        Some(dir)
    } else {
        eprintln!("SKIPPED: нет каталога текстов {}", dir.display());
        None
    }
}

fn vrs(name: &str) -> &'static Versification {
    Versification::builtin(name).unwrap()
}

/// Книги перевода: код → разобранный USFM.
fn load(dir: &Path, id: &str) -> HashMap<BookCode, usfm::Book> {
    fs::read_dir(dir.join(id))
        .unwrap()
        .filter_map(|e| {
            let p = e.unwrap().path();
            (p.extension()? == "usfm").then_some(p)
        })
        .map(|p| {
            let book = usfm::parse(&fs::read_to_string(&p).unwrap()).unwrap();
            (book.code, book)
        })
        .collect()
}

/// eBible russyn следует rsc, кроме Нав 24 и Притч 4, 13, где стоят вставки из Септуагинты по rso.
/// Ис 3 — осознанное исключение: источник исправлен по печатному
/// Синодальному (3:19 разделён на два стиха, 19b «увясла…» вынесена в
/// 3:20, глава стала 26 стихов) — ни rsc, ни rso её не описывают.
#[test]
fn russyn_follows_rsc_except_lxx_insertions() {
    let Some(dir) = texts_dir() else { return };
    let (rsc, rso) = (vrs("rsc"), vrs("rso"));
    // (книга, глава) → ожидаемое число стихов вне обоих профилей.
    let intentional = [("ISA", 3u16, 26u16)];
    let mut deviations = BTreeSet::new();
    for (code, book) in load(&dir, "russyn") {
        let sizes = book.chapter_sizes();
        assert_eq!(
            Some(sizes.len() as u16),
            rsc.chapter_count(code),
            "{code}: число глав"
        );
        for (i, &n) in sizes.iter().enumerate() {
            let c = i as u16 + 1;
            if Some(n) != rsc.last_verse(code, c) {
                if let Some(&(_, _, want)) = intentional
                    .iter()
                    .find(|(b, ch, _)| *b == code.to_string() && *ch == c)
                {
                    assert_eq!(n, want, "{code} {c}: исправленная разметка изменилась");
                    continue;
                }
                assert_eq!(
                    Some(n),
                    rso.last_verse(code, c),
                    "{code} {c}: не rsc и не rso"
                );
                deviations.insert((code.to_string(), c));
            }
        }
    }
    let expected = [("JOS", 24), ("PRO", 4), ("PRO", 13)].map(|(b, c)| (b.to_string(), c));
    assert_eq!(deviations, BTreeSet::from(expected));
}
