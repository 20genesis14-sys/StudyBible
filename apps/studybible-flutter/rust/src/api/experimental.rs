//! Экспериментальный текстовый движок (ADR 0021, этапы 0–2b):
//! Rust считает раскладку главы `studybible-text`'ом, Flutter рисует
//! боксы через CustomPainter. Вертикальный срез — книга Руфь из
//! ru_rob с `\zaln`-выравниванием.

use std::sync::{LazyLock, Mutex};

use studybible_text::shape::{FontSet, Shaper};
use studybible_text::{layout_chapter, parse_usfm, LayoutConfig};

static BOOK: LazyLock<Mutex<Option<studybible_text::Book>>> = LazyLock::new(|| Mutex::new(None));
static FONTS: LazyLock<Mutex<FontSet>> = LazyLock::new(|| Mutex::new(FontSet::new()));
static SHAPER: LazyLock<Mutex<Shaper>> = LazyLock::new(|| Mutex::new(Shaper::new()));

/// Разбор книги из USFM с `\zaln`-разметкой (вызывается один раз;
/// текст приходит ассетом из Dart — на устройстве нет доступа к
/// файловым источникам).
pub fn exp_load_book(usfm: String) -> u32 {
    let book = parse_usfm(&usfm);
    let tokens = book.tokens.len() as u32;
    *BOOK.lock().unwrap_or_else(|e| e.into_inner()) = Some(book);
    tokens
}

/// Регистрация шрифта (те же байты, что FontLoader во Flutter —
/// иначе позиции разъедутся). Возвращает id шрифта, 0 при ошибке
/// разбора + 1 сдвиг: 0 зарезервирован под «ошибка».
pub fn exp_register_font(bytes: Vec<u8>) -> u32 {
    let mut fonts = FONTS.lock().unwrap_or_else(|e| e.into_inner());
    fonts.add(bytes).map(|id| id + 1).unwrap_or(0)
}

/// Один бокс раскладки для CustomPainter.
pub struct ExpWordBox {
    pub token_ids: Vec<u32>,
    pub text: String,
    pub x: f64,
    pub y: f64,
    pub width: f64,
    pub height: f64,
    /// Ширина собственного текста бокса (не колонки).
    pub word_width: f64,
    pub stack_id: u32,
    /// 0 — перевод, 1 — подстрочник, 2 — номер стиха.
    pub tier: u8,
    pub font_id: u32,
    pub size: f64,
    pub chapter: u32,
    pub verse: u32,
    pub strong: String,
    pub lemma: String,
    pub morph: String,
    pub rtl: bool,
}

pub struct ExpChapterLayout {
    pub width: f64,
    pub height: f64,
    pub boxes: Vec<ExpWordBox>,
    pub shaped_words: u32,
    pub cache_hits: u64,
    pub cache_misses: u64,
    /// Чистое время `layout_chapter` в Rust (микросекунды) — для отделения
    /// стоимости вёрстки от стоимости передачи через FRB-мост.
    pub rust_layout_us: u64,
}

/// Раскладка главы. `width` — в логических пикселях Flutter.
pub fn exp_layout_chapter(
    chapter: u32,
    width: f64,
    translation_font: u32,
    hebrew_font: u32,
    greek_font: u32,
    translation_size: f64,
    interlinear_size: f64,
) -> Option<ExpChapterLayout> {
    let book_guard = BOOK.lock().unwrap_or_else(|e| e.into_inner());
    let book = book_guard.as_ref()?;
    let fonts = FONTS.lock().unwrap_or_else(|e| e.into_inner());
    let mut shaper = SHAPER.lock().unwrap_or_else(|e| e.into_inner());
    // id наружу сдвинуты на +1
    let cfg = LayoutConfig {
        width: width as f32,
        translation_size: translation_size as f32,
        interlinear_size: interlinear_size as f32,
        verse_num_size: (translation_size * 0.65) as f32,
        space_width: translation_size as f32 * 0.3,
        tier_gap: 2.0,
        line_gap: 8.0,
        translation_font: translation_font.saturating_sub(1),
        hebrew_font: hebrew_font.saturating_sub(1),
        greek_font: greek_font.saturating_sub(1),
    };
    let t0 = std::time::Instant::now();
    let layout = layout_chapter(book, chapter, &fonts, &mut shaper, &cfg)?;
    let rust_layout_us = t0.elapsed().as_micros() as u64;
    Some(ExpChapterLayout {
        width: f64::from(layout.width),
        height: f64::from(layout.height),
        shaped_words: layout.shaped_words,
        cache_hits: layout.cache_hits,
        cache_misses: layout.cache_misses,
        rust_layout_us,
        boxes: layout
            .boxes
            .into_iter()
            .map(|b| ExpWordBox {
                token_ids: b.token_ids,
                text: b.text,
                x: f64::from(b.x),
                y: f64::from(b.y),
                width: f64::from(b.width),
                height: f64::from(b.height),
                word_width: f64::from(b.word_width),
                stack_id: b.stack_id,
                tier: match b.tier {
                    studybible_text::Tier::Translation => 0,
                    studybible_text::Tier::Interlinear => 1,
                    studybible_text::Tier::VerseNum => 2,
                },
                // обратный сдвиг id шрифта наружу
                font_id: b.font_id + 1,
                size: f64::from(b.size),
                chapter: b.chapter,
                verse: b.verse,
                strong: b.strong,
                lemma: b.lemma,
                morph: b.morph,
                rtl: b.rtl,
            })
            .collect(),
    })
}

/// Номера глав в загруженной книге.
pub fn exp_book_chapters() -> Vec<u32> {
    let book_guard = BOOK.lock().unwrap_or_else(|e| e.into_inner());
    book_guard
        .as_ref()
        .map(|b| b.chapters.iter().map(|(c, _)| *c).collect())
        .unwrap_or_default()
}

/// Контроль хитов кэша шейпинга между вызовами раскладки.
pub fn exp_shaper_stats() -> (u64, u64) {
    let shaper = SHAPER.lock().unwrap_or_else(|e| e.into_inner());
    (shaper.hits, shaper.misses)
}
