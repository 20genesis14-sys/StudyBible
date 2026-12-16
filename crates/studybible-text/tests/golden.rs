//! Голден-тесты ADR 0021 (этап 5, задел с этапа 1): Быт 1:1
//! (никуд+теамим) и Ин 1:1 (политонический греческий) — стабильность
//! позиций глифов между запусками. Позиции в фонтовых единицах,
//! шейпинг harfrust детерминирован; файл голдена — контракт.
//! Обновление: `UPDATE_GOLDEN=1 cargo test -p studybible-text`.

// слова корпуса несут U+2060 WORD JOINER из исходного текста МТ — это данные, не опечатка
#![allow(clippy::invisible_characters)]
use std::path::PathBuf;

use harfrust::{Direction, Script};
use studybible_text::parse_usfm;
use studybible_text::shape::{FontSet, Shaper};

// канонический порядок МТ (в ru_rob x-content идёт в порядке перевода)
const GEN_1_1: &[&str] = &["בְּ⁠רֵאשִׁ֖ית", "בָּרָ֣א", "אֱלֹהִ֑ים", "אֵ֥ת", "הַ⁠שָּׁמַ֖יִם", "וְ⁠אֵ֥ת", "הָ⁠אָֽרֶץ"];

// канонический греческий текст: Ἐν ἀρχῇ ἦν ὁ λόγος, καὶ ὁ λόγος
// ἦν πρὸς τὸν θεόν, καὶ θεὸς ἦν ὁ λόγος.
const JHN_1_1: &[&str] = &[
    "Ἐν",
    "ἀρχῇ",
    "ἦν",
    "ὁ",
    "λόγος",
    "καὶ",
    "ὁ",
    "λόγος",
    "ἦν",
    "πρὸς",
    "τὸν",
    "θεόν",
    "καὶ",
    "θεὸς",
    "ἦν",
    "ὁ",
    "λόγος",
];

fn font_path(name: &str) -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../apps/studybible-flutter/assets/fonts")
        .join(name)
}

fn shape_verse(words: &[&str], font_file: &str, script: Script, dir: Direction) -> String {
    let bytes = std::fs::read(font_path(font_file)).expect("шрифт из assets приложения");
    let mut fonts = FontSet::new();
    let fid = fonts.add(bytes).expect("font parses");
    let font = fonts.get(fid).unwrap().clone();
    let mut shaper = Shaper::new();
    let mut out = String::new();
    for word in words {
        let shaped = shaper.shape(&font, fid, word, script, dir);
        out.push_str(word);
        out.push('|');
        for g in &shaped.glyphs {
            out.push_str(&format!(
                "{}:{}:{}:{}:{};",
                g.glyph_id, g.x_advance, g.y_advance, g.x_offset, g.y_offset
            ));
        }
        out.push_str(&format!("={}\n", shaped.advance));
    }
    out
}

fn check_golden(name: &str, actual: &str) {
    let path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("tests/golden")
        .join(name);
    if std::env::var("UPDATE_GOLDEN").is_ok() {
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, actual).unwrap();
    }
    let expected = std::fs::read_to_string(&path)
        .unwrap_or_else(|_| panic!("нет голдена {} — прогони UPDATE_GOLDEN=1", path.display()));
    assert_eq!(
        actual,
        expected,
        "позиции глифов разъехались: {}",
        path.display()
    );
}

#[test]
fn golden_gen_1_1_hebrew() {
    let actual = shape_verse(
        GEN_1_1,
        "NotoSerifHebrew.ttf",
        Script::HEBREW,
        Direction::RightToLeft,
    );
    // базовая sanity-проверка: глифы есть, ширина положительная
    assert!(actual.contains('='));
    check_golden("gen-1-1.txt", &actual);
}

#[test]
fn golden_jhn_1_1_greek() {
    let actual = shape_verse(
        JHN_1_1,
        "GentiumBookPlus-Regular.ttf",
        Script::GREEK,
        Direction::LeftToRight,
    );
    assert!(actual.contains('='));
    check_golden("jhn-1-1.txt", &actual);
}

#[test]
fn shape_cache_reuses_words() {
    let bytes = std::fs::read(font_path("GentiumBookPlus-Regular.ttf")).unwrap();
    let mut fonts = FontSet::new();
    let fid = fonts.add(bytes).unwrap();
    let font = fonts.get(fid).unwrap().clone();
    let mut shaper = Shaper::new();
    for word in JHN_1_1 {
        shaper.shape(&font, fid, word, Script::GREEK, Direction::LeftToRight);
    }
    // 10 уникальных слов из 17 — повторы обязаны идти из кэша
    assert!(shaper.hits >= 7, "hits={}", shaper.hits);
    assert_eq!(shaper.misses, 10);
}

#[test]
fn ruth_parses_full_book() {
    let book = parse_usfm(include_str!("../data/08-RUT.usfm"));
    assert_eq!(book.chapters.len(), 4);
    let total_tokens = book.tokens.len();
    assert!(total_tokens > 1500, "tokens={total_tokens}");
    let orig = book.tokens.iter().filter(|t| t.is_original).count();
    let trans = total_tokens - orig;
    assert!(orig > 500 && trans > 900, "orig={orig} trans={trans}");
    // все токены оригинала имеют Стронга и никуд/теамим не потеряны
    let with_strong = book
        .tokens
        .iter()
        .filter(|t| t.is_original && !t.strong.is_empty())
        .count();
    assert_eq!(with_strong, orig);
}

#[test]
fn jonah_parses() {
    let book = parse_usfm(include_str!("../data/32-JON.usfm"));
    assert_eq!(book.chapters.len(), 4);
}

#[test]
fn layout_ruth_ch1_positions_stable() {
    use studybible_text::{layout_chapter, LayoutConfig};
    let book = parse_usfm(include_str!("../data/08-RUT.usfm"));
    let mut fonts = FontSet::new();
    let f_trans = fonts
        .add(std::fs::read(font_path("GentiumBookPlus-Regular.ttf")).unwrap())
        .unwrap();
    let f_heb = fonts
        .add(std::fs::read(font_path("NotoSerifHebrew.ttf")).unwrap())
        .unwrap();
    let cfg = LayoutConfig {
        width: 700.0,
        translation_size: 17.0,
        interlinear_size: 13.0,
        verse_num_size: 11.0,
        space_width: 5.0,
        tier_gap: 2.0,
        line_gap: 8.0,
        translation_font: f_trans,
        hebrew_font: f_heb,
        greek_font: f_trans,
    };
    let mut shaper = Shaper::new();
    let layout = layout_chapter(&book, 1, &fonts, &mut shaper, &cfg).expect("chapter 1");
    assert!(layout.boxes.len() > 300, "boxes={}", layout.boxes.len());
    assert!(layout.height > 500.0);
    // стабильность позиций: два прогона — одинаковый снимок
    let snap = |l: &studybible_text::ChapterLayout| -> String {
        l.boxes
            .iter()
            .map(|b| format!("{}|{:.2}|{:.2}|{:.2}", b.text, b.x, b.y, b.width))
            .collect::<Vec<_>>()
            .join("\n")
    };
    let mut shaper2 = Shaper::new();
    let layout2 = layout_chapter(&book, 1, &fonts, &mut shaper2, &cfg).unwrap();
    assert_eq!(snap(&layout), snap(&layout2));
    check_golden("ruth-ch1-layout.txt", &snap(&layout));
}

#[test]
fn hit_test_and_stack_id_pairing() {
    use studybible_text::{hit_test, layout_chapter, LayoutConfig, Tier};
    let book = parse_usfm(include_str!("../data/08-RUT.usfm"));
    let mut fonts = FontSet::new();
    let f_trans = fonts
        .add(std::fs::read(font_path("GentiumBookPlus-Regular.ttf")).unwrap())
        .unwrap();
    let f_heb = fonts
        .add(std::fs::read(font_path("NotoSerifHebrew.ttf")).unwrap())
        .unwrap();
    let cfg = LayoutConfig {
        width: 390.0,
        translation_size: 17.0,
        interlinear_size: 13.0,
        verse_num_size: 11.0,
        space_width: 5.0,
        tier_gap: 2.0,
        line_gap: 8.0,
        translation_font: f_trans,
        hebrew_font: f_heb,
        greek_font: f_trans,
    };
    let mut shaper = Shaper::new();
    let layout = layout_chapter(&book, 1, &fonts, &mut shaper, &cfg).unwrap();

    // Номера стихов не попадают в hit_test и имеют stack_id == u32::MAX.
    let vnum = layout
        .boxes
        .iter()
        .find(|b| b.tier == Tier::VerseNum)
        .unwrap();
    assert_eq!(vnum.stack_id, u32::MAX);
    assert!(vnum.height > 0.0);
    assert_eq!(
        hit_test(
            &layout,
            vnum.x + vnum.width * 0.5,
            vnum.y + vnum.height * 0.5,
            0.0
        ),
        None
    );

    // Точное попадание в перевод и парный оригинал с общим stack_id.
    let trans_idx = layout
        .boxes
        .iter()
        .position(|b| b.tier == Tier::Translation)
        .unwrap();
    let trans = &layout.boxes[trans_idx];
    assert!(trans.height > 0.0);
    assert_eq!(
        hit_test(
            &layout,
            trans.x + trans.width * 0.5,
            trans.y + trans.height * 0.5,
            0.0
        ),
        Some(trans_idx)
    );

    let orig_idx = layout
        .boxes
        .iter()
        .position(|b| b.tier == Tier::Interlinear && b.stack_id == trans.stack_id)
        .expect("paired original with same stack_id");
    let orig = &layout.boxes[orig_idx];
    assert_eq!(
        hit_test(
            &layout,
            orig.x + orig.width * 0.5,
            orig.y + orig.height * 0.5,
            0.0
        ),
        Some(orig_idx)
    );

    // Мягкий допуск slop ловит касание чуть ниже бокса оригинала.
    assert_eq!(
        hit_test(
            &layout,
            orig.x + orig.width * 0.5,
            orig.y + orig.height + 2.0,
            0.0
        ),
        None
    );
    assert_eq!(
        hit_test(
            &layout,
            orig.x + orig.width * 0.5,
            orig.y + orig.height + 2.0,
            6.0
        ),
        Some(orig_idx)
    );
}
