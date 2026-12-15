//! Загрузка фикстур корпуса (data/*.txt, строки с '#' — комментарии).

use std::path::PathBuf;

fn load(name: &str) -> String {
    let path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("data")
        .join(name);
    let raw = std::fs::read_to_string(&path).unwrap_or_else(|e| panic!("{path:?}: {e}"));
    raw.lines()
        .filter(|l| !l.starts_with('#'))
        .collect::<Vec<_>>()
        .join("\n")
        .trim()
        .to_string()
}

/// Иврит с никудом и теамим: Руфь 1:16-17 (x-content ru_rob).
pub fn hebrew_ruth() -> String {
    load("hebrew-ruth-1-16-17.txt")
}

/// Политонический греческий: Еф 1:3-5 (SBLGNT).
pub fn greek_eph() -> String {
    load("greek-eph-1-3-5.txt")
}

/// Синодальный русский: Пс 119 (в нумерации модуля — глава 118), 177 стихов.
pub fn russian_psalm119() -> String {
    load("russian-psalm-119.txt")
}

/// Синодальный русский: Руфь 1:16-17.
pub fn russian_ruth() -> String {
    load("russian-ruth-1-16-17.txt")
}

/// Смешанный BiDi-абзац: русский + иврит + греческий.
pub fn mixed_bidi() -> String {
    load("mixed-bidi-study.txt")
}
