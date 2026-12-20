//! Экспериментальный bakeoff-харнес: parley против cosmic-text
//! на реальном корпусе StudyBible. Не продакшен-код; результаты —
//! архив: experiments/TEXT-LAYOUT-BAKEOFF-2026-12-15.md.

pub mod corpus;
pub mod cosmic_impl;
pub mod model;
pub mod parley_impl;
pub mod refs;

use std::path::PathBuf;

pub fn fonts_dir() -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../apps/studybible-flutter/assets/fonts")
}

pub fn font_bytes(name: &str) -> Vec<u8> {
    std::fs::read(fonts_dir().join(name)).unwrap_or_else(|e| panic!("font {name}: {e}"))
}

pub const LITERATA: &str = "Literata-Regular.ttf";
pub const NOTO_HEBREW: &str = "NotoSerifHebrew.ttf";
pub const GENTIUM: &str = "GentiumBookPlus-Regular.ttf";
