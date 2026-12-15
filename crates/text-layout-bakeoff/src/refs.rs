//! Эталонный шейпинг голым harfrust 0.16.2 — то же, что делает
//! studybible-text (паритет-проба ADR 0021). Позиции в фонтовых
//! единицах; пересчёт в px — scale = size / upem.

use harfrust::{Buffer, Direction, Font, Script, ShapeOptions, ShaperFont};

pub struct RefGlyph {
    pub id: u32,
    pub cluster: u32,
    pub x_advance: i32,
    pub x_offset: i32,
    pub y_offset: i32,
}

/// Шейпинг строки целиком (как ран внутри абзаца), upem-единицы.
pub fn shape_ref(
    font_bytes: &[u8],
    text: &str,
    script: Script,
    dir: Direction,
) -> (u32, Vec<RefGlyph>) {
    let font = Font::new(font_bytes.to_vec(), 0).expect("font parses");
    let upem = font.units_per_em();
    let mut buffer = Buffer::new();
    buffer.push_str(text);
    buffer.set_direction(dir);
    buffer.set_script(Some(script));
    let shaper_font = ShaperFont::new(&font);
    harfrust::shape(&shaper_font, &mut buffer, ShapeOptions::new()).expect("shape ok");
    let infos = buffer.glyph_infos().to_vec();
    let positions = buffer.glyph_positions().to_vec();
    let glyphs = infos
        .iter()
        .zip(positions.iter())
        .map(|(i, p)| RefGlyph {
            id: i.glyph_id,
            cluster: i.cluster,
            x_advance: p.x_advance,
            x_offset: p.x_offset,
            y_offset: p.y_offset,
        })
        .collect();
    (upem as u32, glyphs)
}
