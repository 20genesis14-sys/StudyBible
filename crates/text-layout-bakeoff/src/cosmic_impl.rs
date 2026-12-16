//! Проба cosmic-text 0.19: вёрстка абзаца в нормализованную модель.

use cosmic_text::{Attrs, Buffer, Family, FontSystem, Metrics, Shaping, Wrap};

use crate::model::{GlyphRec, LineRec, RunRec};

/// FontSystem ТОЛЬКО с забандленными шрифтами: пустая fontdb,
/// никаких платформенных шрифтов — полная воспроизводимость.
pub fn font_system_with(font_files: &[&str]) -> FontSystem {
    let mut db = cosmic_text::fontdb::Database::new();
    for file in font_files {
        db.load_font_data(crate::font_bytes(file));
    }
    FontSystem::new_with_locale_and_db("ru-RU".to_string(), db)
}

pub struct CosmicWorld {
    pub fs: FontSystem,
}

impl CosmicWorld {
    pub fn new(font_files: &[&str]) -> Self {
        Self {
            fs: font_system_with(font_files),
        }
    }
}

fn font_key(fs: &FontSystem, id: cosmic_text::fontdb::ID) -> String {
    if let Some(face) = fs.db().face(id) {
        for (file, key, fams) in [
            (crate::LITERATA, "literata", "Literata"),
            (crate::NOTO_HEBREW, "noto-hebrew", "Noto Serif Hebrew"),
            (crate::GENTIUM, "gentium", "Gentium Book Plus"),
        ] {
            let _ = file;
            if face.families.iter().any(|(f, _)| f == fams) {
                return key.to_string();
            }
        }
        return format!("unknown({})", face.post_script_name);
    }
    "unknown(no-face)".to_string()
}

/// Прямая проба шейпинга cosmic без враппинга: возвращает
/// (glyph ids визуального порядка, advances px) для строки целиком.
/// Использует ShapeLine — внутренний, но публичный слой cosmic.
pub fn shape_line_probe(
    world: &mut CosmicWorld,
    text: &str,
    family: &str,
    font_size: f32,
) -> (Vec<u32>, Vec<f32>) {
    use cosmic_text::{AttrsList, ShapeLine};
    let attrs = Attrs::new().family(Family::Name(family));
    let attrs_list = AttrsList::new(&attrs);
    let line = ShapeLine::new(&mut world.fs, text, &attrs_list, Shaping::Advanced, 8);
    let mut ids = Vec::new();
    let mut advs = Vec::new();
    for span in &line.spans {
        for word in &span.words {
            for g in &word.glyphs {
                ids.push(g.glyph_id as u32);
                advs.push(g.x_advance * font_size);
            }
        }
    }
    // NB: x_advance у ShapeGlyph нормализован к em (делён на upem) — px = x_advance * font_size
    (ids, advs)
}

/// Вёрстка абзаца и извлечение в нормализованную модель.
/// Глифы cosmic отдаются уже в визуальном порядке внутри строки.
pub fn layout_extract(
    world: &mut CosmicWorld,
    text: &str,
    family: &str,
    font_size: f32,
    width: Option<f32>,
) -> Vec<LineRec> {
    let metrics = Metrics::new(font_size, font_size * 1.3);
    let mut buffer = Buffer::new(&mut world.fs, metrics);
    {
        let mut buf = buffer.borrow_with(&mut world.fs);
        buf.set_size(width, None);
        buf.set_wrap(Wrap::Word);
        let attrs = Attrs::new().family(Family::Name(family));
        buf.set_text(text, &attrs, Shaping::Advanced, None);
        buf.shape_until_scroll(true);
    }
    let mut lines = Vec::new();
    // оффсеты глифов cosmic — байтовые, относительно ИСХОДНОЙ строки (line),
    // не абзаца: пересчитываем в абзацные через старт строки.
    let mut line_starts = vec![0usize];
    for (i, ch) in text.char_indices() {
        if ch == '\n' {
            line_starts.push(i + 1);
        }
    }
    let mut line_runs: Vec<LineRec> = Vec::new();
    for run in buffer.layout_runs() {
        let line_base = line_starts.get(run.line_i).copied().unwrap_or(0);
        // cosmic сливает весь визуальный порядок строки в один список глифов;
        // разбиваем на раны по смене шрифта/направления кластеров.
        let mut runs: Vec<RunRec> = Vec::new();
        for g in run.glyphs {
            let fkey = font_key(&world.fs, g.font_id);
            let glyph = GlyphRec {
                id: g.glyph_id as u32,
                advance: g.w,
                x_offset: 0.0,
                y_offset: 0.0,
                cluster: Some(g.start + line_base),
                font: fkey.clone(),
            };
            // сливаемся, если тот же шрифт и диапазоны касаются или перекрываются:
            // несколько глифов одного кластера делят диапазон, у RTL порядок обратный.
            let gs = g.start + line_base;
            let ge = g.end + line_base;
            let merged = matches!(runs.last(), Some(last) if last.font == fkey
                && gs <= last.text_end && ge >= last.text_start
                || (last.font == fkey && (last.text_end == gs || last.text_start == ge)));
            if merged {
                let last = runs.last_mut().unwrap();
                last.text_start = last.text_start.min(g.start + line_base);
                last.text_end = last.text_end.max(g.end + line_base);
                last.glyphs.push(glyph);
            } else {
                runs.push(RunRec {
                    text_start: g.start + line_base,
                    text_end: g.end + line_base,
                    rtl: run.rtl,
                    font: fkey,
                    glyphs: vec![glyph],
                });
            }
        }
        // LayoutRun.rtl — направление АБЗАЦА, не рана. Выводим направление
        // рана из монотонности кластеров: в визуальном порядке у RTL-рана
        // байтовые офсеты кластеров убывают.
        for r in &mut runs {
            // первый strong-символ диапазона: иврит/арабский → rtl
            let seg = &text[r.text_start..r.text_end.min(text.len())];
            let strong_rtl = seg
                .chars()
                .find(|c| c.is_alphabetic())
                .is_some_and(|c| ('\u{0590}'..='\u{07FF}').contains(&c));
            if r.glyphs.len() > 1 {
                let first = r.glyphs.first().unwrap().cluster.unwrap_or(0);
                let last = r.glyphs.last().unwrap().cluster.unwrap_or(0);
                r.rtl = last < first || (strong_rtl && last == first);
            } else {
                r.rtl = strong_rtl;
            }
        }
        line_runs.push(LineRec {
            text_start: run.glyphs.first().map(|g| g.start + line_base).unwrap_or(0),
            text_end: run.glyphs.last().map(|g| g.end + line_base).unwrap_or(0),
            runs,
        });
    }
    lines.append(&mut line_runs);
    lines
}
