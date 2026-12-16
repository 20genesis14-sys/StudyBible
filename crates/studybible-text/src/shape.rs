//! Шейпинг целых слов harfrust'ом + кэш (ADR 0021, этап 1).
//!
//! Слово шейпится целиком, никогда не режется перед шейпингом. Ключ кэша:
//! (текст, шрифт, features) — позиции ведутся в фонтовых единицах и
//! масштабируются при раскладке, поэтому кегль в ключ не входит
//! (отклонение-упрощение прототипа: хинтинг/округление под кегль не
//! учитываем — субпиксельные позиции всё равно точнее).

use std::collections::HashMap;

use harfrust::{Buffer, Direction, Font, Script, ShapeOptions, ShaperFont};

/// Зарегистрированный шрифт (байты переданы один раз).
pub struct FontSet {
    fonts: Vec<Font>,
}

impl FontSet {
    pub fn new() -> Self {
        Self { fonts: Vec::new() }
    }

    /// Возвращает id шрифта или None, если данные не распарсились.
    pub fn add(&mut self, bytes: Vec<u8>) -> Option<u32> {
        let font = Font::new(bytes, 0)?;
        let id = self.fonts.len() as u32;
        self.fonts.push(font);
        Some(id)
    }

    pub fn get(&self, id: u32) -> Option<&Font> {
        self.fonts.get(id as usize)
    }
}

impl Default for FontSet {
    fn default() -> Self {
        Self::new()
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Hash)]
pub struct ShapeKey {
    pub text: String,
    pub font_id: u32,
    /// Нормализованная строка features (пусто = дефолтные).
    pub features: String,
}

#[derive(Debug, Clone, Copy, serde::Serialize)]
pub struct GlyphOut {
    pub glyph_id: u32,
    pub cluster: u32,
    /// Все величины — фонтовые единицы (upem).
    pub x_advance: i32,
    pub y_advance: i32,
    pub x_offset: i32,
    pub y_offset: i32,
}

#[derive(Debug, Clone, serde::Serialize)]
pub struct ShapedWord {
    /// Суммарная ширина в фонтовых единицах.
    pub advance: i32,
    pub glyphs: Vec<GlyphOut>,
}

/// Шейпер с кэшем. Не потокобезопасен — держим за Mutex на границе FFI.
pub struct Shaper {
    cache: HashMap<ShapeKey, ShapedWord>,
    pub hits: u64,
    pub misses: u64,
}

impl Shaper {
    pub fn new() -> Self {
        Self {
            cache: HashMap::new(),
            hits: 0,
            misses: 0,
        }
    }

    /// Шейпинг слова целиком. `script`/`direction` задаёт вызывающий
    /// (для еврейского RTL, остальное LTR). Возвращает фонтовые единицы.
    pub fn shape(
        &mut self,
        font: &Font,
        font_id: u32,
        text: &str,
        script: Script,
        direction: Direction,
    ) -> ShapedWord {
        let key = ShapeKey {
            text: text.to_string(),
            font_id,
            features: String::new(),
        };
        if let Some(hit) = self.cache.get(&key) {
            self.hits += 1;
            return hit.clone();
        }
        self.misses += 1;
        let mut buffer = Buffer::new();
        buffer.push_str(text);
        buffer.set_direction(direction);
        buffer.set_script(Some(script));
        let shaper_font = ShaperFont::new(font);
        // встроенный OT-шейпер; features по умолчанию (mark/mkmk/kerning — внутри)
        let options = ShapeOptions::new();
        if let Err(e) = harfrust::shape(&shaper_font, &mut buffer, options) {
            // слово не шейпится этим шрифтом — возвращаем пустой, не падаем
            tracing_warn(font_id, text, e);
            let empty = ShapedWord {
                advance: 0,
                glyphs: Vec::new(),
            };
            self.cache.insert(key, empty.clone());
            return empty;
        }
        let infos = buffer.glyph_infos().to_vec();
        let positions = buffer.glyph_positions().to_vec();
        let mut glyphs = Vec::with_capacity(infos.len());
        let mut advance = 0i32;
        for (info, pos) in infos.iter().zip(positions.iter()) {
            glyphs.push(GlyphOut {
                glyph_id: info.glyph_id,
                cluster: info.cluster,
                x_advance: pos.x_advance,
                y_advance: pos.y_advance,
                x_offset: pos.x_offset,
                y_offset: pos.y_offset,
            });
            advance += pos.x_advance;
        }
        let shaped = ShapedWord { advance, glyphs };
        self.cache.insert(key, shaped.clone());
        shaped
    }

    pub fn cache_len(&self) -> usize {
        self.cache.len()
    }

    /// Единственная точка входа полной инвалидации: смена шрифта/темы
    /// в читалке обязана ронять кэш явно здесь, а не ждать LRU-вытеснения
    /// (ловушка Gio) и не размазывать сброс по вызывающим (Avalonia #21902 —
    /// отравленный кэш живёт вечно, если его нельзя инвалидировать).
    pub fn invalidate(&mut self) {
        self.cache.clear();
    }

    /// Хвостовая инвалидация по ключу шрифта (Avalonia InvalidateFrom):
    /// вытесняет только записи данного шрифта, чужие слова survive.
    /// Возвращает число удалённых записей.
    pub fn invalidate_font(&mut self, font_id: u32) -> usize {
        let before = self.cache.len();
        self.cache.retain(|k, _| k.font_id != font_id);
        before - self.cache.len()
    }
}

impl Default for Shaper {
    fn default() -> Self {
        Self::new()
    }
}

fn tracing_warn(font_id: u32, text: &str, e: harfrust::ShapeError) {
    eprintln!("studybible-text: shape failed font={font_id} text={text:?}: {e}");
}
