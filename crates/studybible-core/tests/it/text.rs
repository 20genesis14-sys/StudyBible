//! Подготовка текста: нормализация для поиска, чистый текст стихов, озвучиваемый текст.

use studybible_core::text::{Block, Chapter, Span};

fn text_span(t: &str) -> Span {
    Span::Text {
        text: t.into(),
        style: String::new(),
        attrs: String::new(),
    }
}

fn para(spans: Vec<Span>) -> Block {
    Block {
        marker: "p".into(),
        spans,
    }
}

#[test]
fn verse_texts_excludes_non_verse_content() {
    let ch = Chapter {
        number: 3,
        blocks: vec![
            Block {
                marker: "d".into(),
                spans: vec![text_span("Псалом Давида")],
            },
            Block {
                marker: "s1".into(),
                spans: vec![text_span("Заголовок раздела")],
            },
            para(vec![
                Span::Verse(1),
                text_span("Первый стих"),
                Span::Note {
                    kind: 'f',
                    caller: "+".into(),
                    text: "сноска".into(),
                    attrs: String::new(),
                },
                text_span(", продолжение"),
                Span::Verse(2),
                text_span("Второй стих"),
            ]),
        ],
    };
    let vs = ch.verse_texts();
    assert_eq!(vs.len(), 3); // 0 — надписание, 1, 2
    assert_eq!(vs[0], (0, "Псалом Давида".into()));
    assert_eq!(vs[1], (1, "Первый стих, продолжение".into()));
    assert_eq!(vs[2], (2, "Второй стих".into()));
}
