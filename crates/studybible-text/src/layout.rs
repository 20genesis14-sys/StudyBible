//! Двухъярусный tier composer (ADR 0021, этап 2, прототип).
//!
//! Ярус 0 — перевод (поток чтения LTR), ярус 1 — подстрочник оригинала
//! под словом-якорем. Пары внутри AlignUnit распределяются по индексу;
//! лишние оригиналы присоединяются к последней паре кластером, лишние
//! слова перевода остаются без подстрочника. Оригиналы без перевода
//! (вставки переводчика наоборот) выводятся кластером-«сиротой».
//! Перенос строк — по целым словам, каждый стих с новой строки,
//! номер стиха — отдельный маленький бокс.

use harfrust::{Direction, Script};

use crate::model::{Book, Lang, TokenId};
use crate::shape::{FontSet, Shaper};

#[derive(Debug, Clone, Copy)]
pub struct LayoutConfig {
    /// Ширина колонки в логических пикселях.
    pub width: f32,
    /// Кегль перевода / подстрочника / номера стиха.
    pub translation_size: f32,
    pub interlinear_size: f32,
    pub verse_num_size: f32,
    pub space_width: f32,
    pub tier_gap: f32,
    pub line_gap: f32,
    /// Шрифты: перевод, еврейский, греческий.
    pub translation_font: u32,
    pub hebrew_font: u32,
    pub greek_font: u32,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, serde::Serialize)]
pub enum Tier {
    Translation,
    Interlinear,
    VerseNum,
}

#[derive(Debug, Clone, serde::Serialize)]
pub struct WordBox {
    /// Токены, покрываемые боксом (для hit-test «точка → token ID»).
    pub token_ids: Vec<TokenId>,
    pub text: String,
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
    /// Ширина собственного текста бокса (не колонки) — для проверки
    /// паритета шейпинга Rust/harfrust vs Flutter/Skia.
    pub word_width: f32,
    /// Индекс парной колонки в главе (`u32::MAX` для номера стиха) —
    /// связывает ярус перевода и подстрочник без сравнения координат.
    pub stack_id: u32,
    pub tier: Tier,
    pub font_id: u32,
    pub size: f32,
    pub chapter: u32,
    pub verse: u32,
    /// Исходные метаданные первого токена — для карточки Стронга.
    pub strong: String,
    pub lemma: String,
    pub morph: String,
    /// RTL-текст (еврейский) — Flutter выравнивает бокс вправо.
    pub rtl: bool,
}

#[derive(Debug, Clone, serde::Serialize)]
pub struct ChapterLayout {
    pub width: f32,
    pub height: f32,
    pub boxes: Vec<WordBox>,
    pub shaped_words: u32,
    pub cache_hits: u64,
    pub cache_misses: u64,
}

struct Stack {
    /// (token_ids, text) яруса перевода; None — сирота-оригинал.
    translation: Option<(Vec<TokenId>, String)>,
    original: Option<(Vec<TokenId>, String)>,
    chapter: u32,
    verse: u32,
}

/// Раскладка одной главы. `font_of` выбирает шрифт оригинала по языку.
pub fn layout_chapter(
    book: &Book,
    chapter: u32,
    fonts: &FontSet,
    shaper: &mut Shaper,
    cfg: &LayoutConfig,
) -> Option<ChapterLayout> {
    let (_, verses) = book.chapters.iter().find(|(c, _)| *c == chapter)?;

    // собираем стеки стиха
    let mut stacks: Vec<Stack> = Vec::new();
    for verse in verses {
        for unit in &verse.units {
            let n_t = unit.translations.len();
            let n_o = unit.originals.len();
            let pairs = n_t.min(n_o);
            for idx in 0..pairs {
                let t = &book.tokens[unit.translations[idx] as usize];
                let o = &book.tokens[unit.originals[idx] as usize];
                // лишние оригиналы — кластером к последней паре
                let mut o_ids = vec![o.id];
                let mut o_text = o.text.clone();
                if idx == pairs - 1 && n_o > n_t {
                    for &extra in unit.originals.iter().skip(pairs) {
                        let e = &book.tokens[extra as usize];
                        o_ids.push(e.id);
                        // порядок кластера — потоковый (RTL внутри строки)
                        o_text.push('\u{2009}');
                        o_text.push_str(&e.text);
                    }
                }
                stacks.push(Stack {
                    translation: Some((vec![t.id], t.text.clone())),
                    original: Some((o_ids, o_text)),
                    chapter: verse.chapter,
                    verse: verse.verse,
                });
            }
            for &tid in unit.translations.iter().skip(pairs) {
                let t = &book.tokens[tid as usize];
                stacks.push(Stack {
                    translation: Some((vec![t.id], t.text.clone())),
                    original: None,
                    chapter: verse.chapter,
                    verse: verse.verse,
                });
            }
            if n_t == 0 && n_o > 0 {
                // сирота-оригинал: кластер без перевода
                let ids: Vec<TokenId> = unit.originals.clone();
                let text = unit
                    .originals
                    .iter()
                    .map(|&i| book.tokens[i as usize].text.as_str())
                    .collect::<Vec<_>>()
                    .join("\u{2009}");
                stacks.push(Stack {
                    translation: None,
                    original: Some((ids, text)),
                    chapter: verse.chapter,
                    verse: verse.verse,
                });
            }
        }
    }

    let shape_word =
        |shaper: &mut Shaper, text: &str, font_id: u32, lang: Lang, size: f32| -> Option<f32> {
            let font = fonts.get(font_id)?;
            let (script, dir) = match lang {
                Lang::Heb => (Script::HEBREW, Direction::RightToLeft),
                Lang::Grk => (Script::GREEK, Direction::LeftToRight),
                _ => (Script::CYRILLIC, Direction::LeftToRight),
            };
            let shaped = shaper.shape(font, font_id, text, script, dir);
            let upem = font.units_per_em().max(1) as f32;
            Some(shaped.advance as f32 / upem * size)
        };

    let orig_font_of = |lang: Lang, cfg: &LayoutConfig| -> u32 {
        match lang {
            Lang::Heb => cfg.hebrew_font,
            Lang::Grk => cfg.greek_font,
            _ => cfg.hebrew_font,
        }
    };

    // раскладка строк
    let mut boxes: Vec<WordBox> = Vec::new();
    let line_height = cfg.translation_size * 1.25 + cfg.tier_gap + cfg.interlinear_size * 1.2;
    let mut y = cfg.line_gap;
    let mut x = 0.0f32;
    let mut cur_verse = 0u32;
    let mut cur_ch = 0u32;
    let newline = |x: &mut f32, y: &mut f32| {
        *x = 0.0;
        *y += line_height + cfg.line_gap;
    };

    let mut shaped_count = 0u32;
    for (stack_idx, stack) in stacks.iter().enumerate() {
        let stack_id = stack_idx as u32;
        // номер стиха перед первым стеком стиха
        if stack.verse != cur_verse || stack.chapter != cur_ch {
            if cur_verse != 0 {
                newline(&mut x, &mut y);
            }
            cur_verse = stack.verse;
            cur_ch = stack.chapter;
            let label = cur_verse.to_string();
            // оценка ширины номера стиха по числу цифр (полужирные
            // цифры ~0.55–0.62 кегля) — точность тут не нужна
            let w = cfg.verse_num_size * 0.62 * label.len() as f32;
            boxes.push(WordBox {
                token_ids: Vec::new(),
                text: label,
                x,
                y,
                width: w,
                height: cfg.verse_num_size * 1.25,
                word_width: w,
                stack_id: u32::MAX,
                tier: Tier::VerseNum,
                font_id: cfg.translation_font,
                size: cfg.verse_num_size,
                chapter: cur_ch,
                verse: cur_verse,
                strong: String::new(),
                lemma: String::new(),
                morph: String::new(),
                rtl: false,
            });
            x += w + cfg.space_width;
        }

        // ширины ярусов
        let (t_w, t_font, t_size) = if let Some((_, text)) = &stack.translation {
            let w = shape_word(
                shaper,
                text,
                cfg.translation_font,
                Lang::Ru,
                cfg.translation_size,
            )?;
            shaped_count += 1;
            (w, cfg.translation_font, cfg.translation_size)
        } else {
            (0.0, cfg.translation_font, cfg.translation_size)
        };
        let first_orig = stack
            .original
            .as_ref()
            .and_then(|(ids, _)| ids.first())
            .map(|&id| &book.tokens[id as usize]);
        let (o_w, o_font, is_heb) = if let Some((_, text)) = &stack.original {
            let lang = first_orig.map(|t| t.lang).unwrap_or(Lang::Heb);
            let font_id = orig_font_of(lang, cfg);
            let heb = lang == Lang::Heb;
            let w = shape_word(shaper, text, font_id, lang, cfg.interlinear_size)?;
            shaped_count += 1;
            (w, font_id, heb)
        } else {
            (0.0, cfg.hebrew_font, false)
        };
        let width = t_w.max(o_w);
        if x + width > cfg.width && x > 0.0 {
            newline(&mut x, &mut y);
        }

        if let Some((ids, text)) = &stack.translation {
            boxes.push(WordBox {
                token_ids: ids.clone(),
                text: text.clone(),
                x,
                y,
                width,
                height: cfg.translation_size * 1.25,
                word_width: t_w,
                stack_id,
                tier: Tier::Translation,
                font_id: t_font,
                size: t_size,
                chapter: stack.chapter,
                verse: stack.verse,
                strong: String::new(),
                lemma: String::new(),
                morph: String::new(),
                rtl: false,
            });
        }
        if let Some((ids, text)) = &stack.original {
            let meta = first_orig;
            boxes.push(WordBox {
                token_ids: ids.clone(),
                text: text.clone(),
                x,
                y: y + cfg.translation_size * 1.25 + cfg.tier_gap,
                width,
                height: cfg.interlinear_size * 1.2,
                word_width: o_w,
                stack_id,
                tier: Tier::Interlinear,
                font_id: o_font,
                size: cfg.interlinear_size,
                chapter: stack.chapter,
                verse: stack.verse,
                strong: meta.map(|t| t.strong.clone()).unwrap_or_default(),
                lemma: meta.map(|t| t.lemma.clone()).unwrap_or_default(),
                morph: meta.map(|t| t.morph.clone()).unwrap_or_default(),
                rtl: is_heb,
            });
        }
        x += width + cfg.space_width;
    }

    Some(ChapterLayout {
        width: cfg.width,
        height: y + line_height + cfg.line_gap,
        boxes,
        shaped_words: shaped_count,
        cache_hits: shaper.hits,
        cache_misses: shaper.misses,
    })
}

/// Поиск бокса (не номера стиха) под точкой `(x, y)`.
/// Сначала проверяет точное попадание в прямоугольник бокса, при промахе —
/// ближайший бокс в пределах `slop` логических пикселей.
pub fn hit_test(layout: &ChapterLayout, x: f32, y: f32, slop: f32) -> Option<usize> {
    let mut best: Option<(usize, f32)> = None;
    for (idx, b) in layout.boxes.iter().enumerate() {
        if b.tier == Tier::VerseNum {
            continue;
        }
        let dx = if x < b.x {
            b.x - x
        } else if x > b.x + b.width {
            x - (b.x + b.width)
        } else {
            0.0
        };
        let dy = if y < b.y {
            b.y - y
        } else if y > b.y + b.height {
            y - (b.y + b.height)
        } else {
            0.0
        };
        if dx == 0.0 && dy == 0.0 {
            return Some(idx);
        }
        if slop > 0.0 && dx <= slop && dy <= slop {
            let d2 = dx * dx + dy * dy;
            if best.is_none_or(|(_, prev)| d2 < prev) {
                best = Some((idx, d2));
            }
        }
    }
    best.map(|(idx, _)| idx)
}
