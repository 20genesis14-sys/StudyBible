//! stem_dump: слово → стем по `rust-stemmers` для vocab.tsv semantic-vec.
//!
//! Зачем: сборщик `term_stem` (step03) обязан использовать ТОТ ЖЕ стеммер,
//! что и рантайм (`semantic.rs::match_terms`). Python `snowballstemmer`
//! и `rust-stemmers` расходятся на ~40 словах из словаря (список исключений
//! Porter2 реализован по-разному), поэтому таблица стемов генерируется
//! этой утилитой:
//!   cargo run --bin stem_dump < vocab.tsv > stems_rust.tsv
//! Формат вывода: `norm_слово \t стем` (уникальные слова длиной ≥3).

use rust_stemmers::{Algorithm, Stemmer};
use std::collections::BTreeSet;
use std::io::{BufRead, Write};

/// norm() из semantic.rs (for_search + пунктуация в пробел) — локальная
/// копия: bin не может тянуть api::semantic (crate-private).
fn norm(s: &str) -> String {
    let s = studybible_core::normalize::for_search(s);
    let mut out = String::with_capacity(s.len());
    let mut sp = true;
    for c in s.chars() {
        if c.is_alphanumeric() {
            out.push(c);
            sp = false;
        } else if !sp {
            out.push(' ');
            sp = true;
        }
    }
    out.trim().to_string()
}

fn main() {
    let st_en = Stemmer::create(Algorithm::English);
    let st_ru = Stemmer::create(Algorithm::Russian);
    let stdin = std::io::stdin();
    let stdout = std::io::stdout();
    let mut out = stdout.lock();
    let mut words: BTreeSet<String> = BTreeSet::new();
    for line in stdin.lock().lines() {
        let line = line.unwrap_or_default();
        // vocab.tsv: vid \t term \t lang \t src \t freq — берём поле term
        let term = line.split('\t').nth(1).unwrap_or("");
        for w in norm(term).split_whitespace() {
            if w.chars().count() >= 3 {
                words.insert(w.to_string());
            }
        }
    }
    let mut n = 0usize;
    for w in &words {
        let cyr = w.chars().any(|c| ('а'..='я').contains(&c) || c == 'ё');
        let stem = (if cyr { &st_ru } else { &st_en }).stem(w);
        writeln!(out, "{w}\t{stem}").expect("stdout");
        n += 1;
    }
    eprintln!("stem_dump: {n} слов");
}
