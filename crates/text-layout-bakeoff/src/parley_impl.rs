//! Проба parley 0.14: вёрстка абзаца в нормализованную модель.

use std::sync::Arc;

use parley::fontique::{Blob, CollectionOptions};
use parley::{
    BaseDirection, FontContext, FontFamily, FontFamilyName, Layout, LayoutContext,
    PositionedLayoutItem, StyleProperty,
};

use crate::model::{GlyphRec, LineRec, RunRec};

/// FontContext ТОЛЬКО с забандленными шрифтами (feature system выключен —
/// платформенные шрифты в выборку не попадают, воспроизводимость полная).
pub fn font_context_with(font_files: &[&str]) -> FontContext {
    let mut fcx = FontContext {
        collection: parley::fontique::Collection::new(CollectionOptions {
            system_fonts: false,
            ..Default::default()
        }),
        source_cache: Default::default(),
    };
    for file in font_files {
        let bytes = crate::font_bytes(file);
        let blob = Blob::new(Arc::new(bytes));
        let registered = fcx.collection.register_fonts(blob, None);
        assert!(!registered.is_empty(), "font {file} not registered");
    }
    fcx
}

/// Имена семейств всех зарегистрированных шрифтов.
pub fn family_names(fcx: &mut FontContext) -> Vec<String> {
    fcx.collection
        .family_names()
        .map(|s| s.to_string())
        .collect()
}

pub struct ParleyWorld {
    pub fcx: FontContext,
    pub lcx: LayoutContext<()>,
}

impl ParleyWorld {
    pub fn new(font_files: &[&str]) -> Self {
        Self {
            fcx: font_context_with(font_files),
            lcx: LayoutContext::new(),
        }
    }

    /// Вёрстка одного абзаца. Возвращает Layout, из которого затем
    /// извлекаются строки/раны (отдельно, т.к. layout заимствует text).
    pub fn layout<'t>(
        &mut self,
        text: &'t str,
        families: &[&str],
        font_size: f32,
        width: Option<f32>,
    ) -> Layout<()> {
        let mut builder = self.lcx.ranged_builder(&mut self.fcx, text, 1.0, false);
        builder.push_default(StyleProperty::FontSize(font_size));
        let fam_list: Vec<FontFamilyName> =
            families.iter().map(|f| FontFamilyName::named(f)).collect();
        builder.push_default(StyleProperty::FontFamily(FontFamily::List(
            std::borrow::Cow::Owned(fam_list),
        )));
        builder.set_base_direction(BaseDirection::Auto);
        let mut layout: Layout<()> = builder.build(text);
        layout.break_all_lines(width);
        layout
    }
}

/// Извлечение строк/ранов/глифов в нормализованную модель.
/// Runs приводятся в визуальном порядке — parley отдаёт items строки
/// уже в визуальном порядке.
pub fn extract(layout: &Layout<()>, text: &str) -> Vec<LineRec> {
    let mut lines = Vec::new();
    for line in layout.lines() {
        let range = line.text_range();
        let mut runs = Vec::new();
        for item in line.items() {
            if let PositionedLayoutItem::GlyphRun(gr) = item {
                let run = gr.run();
                let frange = run.text_range();
                let font_size = run.font_size();
                let font_key = font_key_of(run.font(), text);
                let mut glyphs = Vec::new();
                let mut x = 0.0f32;
                for g in gr.glyphs() {
                    glyphs.push(GlyphRec {
                        id: g.id,
                        advance: g.advance,
                        x_offset: g.x - x,
                        y_offset: g.y,
                        cluster: None,
                        font: font_key.clone(),
                    });
                    x += g.advance;
                }
                let _ = font_size;
                runs.push(RunRec {
                    text_start: frange.start,
                    text_end: frange.end,
                    rtl: run.is_rtl(),
                    font: font_key,
                    glyphs,
                });
            }
        }
        lines.push(LineRec {
            text_start: range.start,
            text_end: range.end,
            runs,
        });
    }
    lines
}

/// Идентификация шрифта рана: FontData — байты шрифта; сопоставляем
/// по длине с известными файлами (в наборе эксперимента длины различны).
fn font_key_of(font: &parley::FontData, _text: &str) -> String {
    let len = font.data.as_ref().len();
    for (file, key) in [
        (crate::LITERATA, "literata"),
        (crate::NOTO_HEBREW, "noto-hebrew"),
        (crate::GENTIUM, "gentium"),
    ] {
        if crate::font_bytes(file).len() == len {
            return key.to_string();
        }
    }
    format!("unknown(len={len})")
}
