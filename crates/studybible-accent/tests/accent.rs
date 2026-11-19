//! Тесты акцентора на реальной модели RUAccent — она же ассет
//! приложения `assets/voice/ru/` (fs только в тестах).

use std::path::PathBuf;
use std::sync::OnceLock;

use studybible_accent::Accentor;

fn assets() -> PathBuf {
    // tests/ → crates/studybible-accent → корень → assets приложения.
    PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("../../apps/studybible-flutter/assets/voice/ru")
}

fn accentor() -> &'static Accentor {
    static A: OnceLock<Accentor> = OnceLock::new();
    A.get_or_init(|| {
        let dir = assets();
        let model = std::fs::read(dir.join("accent.onnx")).unwrap();
        let vocab = std::fs::read_to_string(dir.join("vocab.txt")).unwrap();
        let yo = std::fs::read_to_string(dir.join("yo_words.tsv")).unwrap();
        let lexicon = std::fs::read_to_string(dir.join("lexicon.tsv")).unwrap();
        Accentor::new(&model, &vocab, Some(&yo), Some(&lexicon)).unwrap()
    })
}

#[test]
fn known_words() {
    let a = accentor();
    assert_eq!(a.accent_word("сотворил"), "сотвори́л");
    assert_eq!(a.accent_word("небо"), "не́бо");
}

#[test]
fn text_keeps_structure() {
    let a = accentor();
    let out = a.accent_text("В начале сотворил Бог небо и землю.");
    // Односложные без ударения в лексиконе («В», «и») и
    // пунктуация не тронуты.
    assert!(out.starts_with('В'));
    assert!(out.contains("Бог")); // односложное — без ударения
    assert!(out.contains(" и "));
    assert!(out.ends_with('.'));
    assert!(out.contains("сотвори́л"));
    assert!(out.contains("не́бо"));
    assert!(out.contains("зе́млю"));
    // Ни одного «+» — ударение только через U+0301.
    assert!(!out.contains('+'));
}
