//! Тесты конвертера BibleQuote: фикстуры bibleqt.ini + htm в temp-каталоге,
//! кодировка cp1251.

use encoding_rs::WINDOWS_1251;
use studybible_convert::biblequote;
use studybible_core::text::Span;

/// Записать текстовый файл в cp1251.
fn write1251(dir: &std::path::Path, name: &str, text: &str) {
    let (b, _, _) = WINDOWS_1251.encode(text);
    std::fs::write(dir.join(name), b).unwrap();
}

fn bq_dir() -> tempfile::TempDir {
    let dir = tempfile::tempdir().unwrap();
    let ini = "BibleName = Тестовый модуль\n\
               BibleShortName = TST\n\
               Bible = Y\n\
               ChapterSign = <h4>\n\
               VerseSign = <sup>\n\
               StrongNumbers = Y\n\
               BookQty = 2\n\
               \n\
               [Бытие]\n\
               PathName = first.htm\n\
               FullName = Бытие\n\
               ShortName = Быт\n\
               ChapterQty = 2\n\
               \n\
               [От Иоанна]\n\
               PathName = jhn.htm\n\
               FullName = Евангелие от Иоанна\n\
               ShortName = Ин\n\
               ChapterQty = 1\n";
    write1251(dir.path(), "bibleqt.ini", ini);
    write1251(
        dir.path(),
        "first.htm",
        "<h4>Глава 1</h4>\n<sup>1</sup>В начале<S>1254</S> сотворил <i>Бог</i> небо.\n\
         <sup>2</sup>Земля же была пуста.\n<h4>Глава 2</h4>\n<sup>1</sup>Источник.\n",
    );
    write1251(
        dir.path(),
        "jhn.htm",
        "<h4>Глава 1</h4>\n<sup>1</sup>В начале было Слово<S>3056</S>.\n",
    );
    dir
}

#[test]
fn parses_cp1251_books_strong() {
    let dir = bq_dir();
    let books = biblequote::parse_dir(dir.path()).unwrap();
    assert_eq!(books.len(), 2);
    assert_eq!(books[0].code.as_str(), "GEN");
    assert_eq!(books[1].code.as_str(), "JHN");
    let first = &books[0];
    assert_eq!(first.chapters.len(), 2);
    assert!(first.verse_text(1, 1).unwrap().contains("сотворил"));
    assert!(first.verse_text(1, 2).unwrap().contains("пуста"));
    // <S>1254</S> после «начале» → strong H (ВЗ), у JHN — G.
    let mut h = false;
    let mut g = false;
    for b in &first.chapters[0].blocks {
        for s in &b.spans {
            if let Span::Text { style, attrs, text } = s
                && style == "w"
                && text.contains("начале")
                && attrs.contains("H1254")
            {
                h = true;
            }
        }
    }
    for b in &books[1].chapters[0].blocks {
        for s in &b.spans {
            if let Span::Text { style, attrs, .. } = s
                && style == "w"
                && attrs.contains("G3056")
            {
                g = true;
            }
        }
    }
    assert!(h && g);
}
