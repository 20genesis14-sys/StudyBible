//! Разбор USFM: краевые случаи и круговая запись.

use studybible_convert::usfm;
use studybible_core::text::BlockKind;

#[test]
fn superscription_is_verse_zero() {
    let b = usfm::parse(
        "\\id PSA\n\\c 3\n\\d Псалом Давида.\n\\q1\n\\v 1 Господи! как умножились враги мои!",
    )
    .unwrap();
    let ch = b.chapter(3).unwrap();
    assert_eq!(ch.blocks[0].kind(), BlockKind::Superscription);
    let vs = ch.verse_texts();
    assert_eq!(vs[0], (0, "Псалом Давида.".into()));
    assert_eq!(vs[1].0, 1);
}

#[test]
fn roundtrip_usfm() {
    let src = "\\id GEN\n\\h Бытие\n\\mt1 Бытие\n\
\\c 1\n\\p\n\\v 1 В начале сотворил Бог небо и землю.\n\
\\v 2 \\add Приблизительно\\add* \\w слово|strong=\"H1\"\\w* текст.\\f + \\ft Сноска.\\f*\n\
\\s1 Заголовок\n\\v 3 Третий.";
    let a = usfm::parse(src).unwrap();
    let b = usfm::parse(&a.to_usfm()).unwrap();
    assert_eq!(a.chapters, b.chapters, "круговая запись сохраняет поток");
}
