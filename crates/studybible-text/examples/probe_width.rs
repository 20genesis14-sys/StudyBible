// слова корпуса несут U+2060 WORD JOINER из исходного текста МТ — это данные, не опечатка
#![allow(clippy::invisible_characters)]
use harfrust::{Direction, Script};
use studybible_text::shape::{FontSet, Shaper};

fn main() {
    let bytes =
        std::fs::read("../../apps/studybible-flutter/assets/fonts/NotoSerifHebrew.ttf").unwrap();
    let mut fonts = FontSet::new();
    let fid = fonts.add(bytes).unwrap();
    let font = fonts.get(fid).unwrap().clone();
    println!("upem={}", font.units_per_em());
    let mut shaper = Shaper::new();
    for w in ["אִישׁ", "מוֹדַע", "בִּ⁠ימֵי֙", "חַיִל"] {
        let s = shaper.shape(&font, fid, w, Script::HEBREW, Direction::RightToLeft);
        println!("{w}: advance={} glyphs={}", s.advance, s.glyphs.len());
        for g in &s.glyphs {
            println!("  gid={} xa={} xo={}", g.glyph_id, g.x_advance, g.x_offset);
        }
    }
}
