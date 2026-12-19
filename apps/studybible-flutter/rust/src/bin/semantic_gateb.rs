//! semantic_gateb: Гейт B настоящим Rust-рантаймом semantic-vec.
//!
//! Python step08_gateb.py — реплика; этот runner вызывает сам
//! api::semantic::search_ranked и потому является контрольной точкой
//! переноса разбора запросов. RU-запросы идут с переводом russyn (как у
//! живого русскоязычного пользователя), EN — с engbsb. Вывод — JSON в stdout:
//! strict hit@5 (точный стих rel=2) и pericope hit@5 (±3 стиха той же главы).
//!
//! Запуск из корня репозитория:
//!   STUDYBIBLE_DATA=/home/ged300/StudyBible-data \
//!     cargo run --release -p studybible_flutter_bridge --bin semantic_gateb \
//!       > report-rust-gateb.json
//! Для A/B индекса без подмены production-файла путь переопределяется
//! `GATEB_MODULE=/path/to/semantic-vec.sb`.

use std::collections::HashMap;
use std::path::{Path, PathBuf};

use anyhow::{Context, Result, bail};
use serde::{Deserialize, Serialize};
use studybible_flutter_bridge::api::semantic::search_ranked;
use studybible_store::Module;

#[derive(Deserialize)]
struct GateFile {
    queries: Vec<GateQuery>,
}

#[derive(Deserialize)]
struct GateQuery {
    id: String,
    language: String,
    query: String,
    expected_passages: Vec<ExpectedPassage>,
}

#[derive(Deserialize)]
struct ExpectedPassage {
    osis: String,
    relevance: i64,
}

#[derive(Clone, Copy, PartialEq, Eq, Hash)]
struct Key {
    book: i64,
    chapter: i64,
    verse: i64,
}

#[derive(Serialize)]
struct QueryReport {
    id: String,
    lang: String,
    query: String,
    strict_hit5: bool,
    pericope_hit5: bool,
    empty: bool,
    top10: Vec<String>,
}

#[derive(Serialize)]
struct Report {
    queries: usize,
    strict_hit5: f64,
    pericope_hit5: f64,
    empty: usize,
    per_query: Vec<QueryReport>,
}

fn parse_osis(s: &str, books: &HashMap<String, i64>) -> Option<Key> {
    let mut parts = s.split('.');
    let book = parts.next()?;
    let chapter = parts.next()?.parse().ok()?;
    let verse = parts.next()?.parse().ok()?;
    if parts.next().is_some() {
        return None;
    }
    Some(Key {
        book: *books.get(&book.to_ascii_lowercase())?,
        chapter,
        verse,
    })
}

fn load_books(path: &Path) -> Result<HashMap<String, i64>> {
    let text = std::fs::read_to_string(path).with_context(|| format!("read {}", path.display()))?;
    let mut out = HashMap::new();
    for line in text.lines().skip(1) {
        let cols: Vec<&str> = line.split('\t').collect();
        if cols.len() < 4 {
            continue;
        }
        if let Ok(order) = cols[3].parse::<i64>() {
            out.insert(cols[0].to_ascii_lowercase(), order);
        }
    }
    Ok(out)
}

fn main() -> Result<()> {
    let root = std::env::current_dir()?;
    let data = std::env::var_os("STUDYBIBLE_DATA")
        .map(PathBuf::from)
        .unwrap_or_else(|| PathBuf::from("/home/ged300/StudyBible-data"));
    let gold_path = std::env::var_os("GATEB_GOLD")
        .map(PathBuf::from)
        .unwrap_or_else(|| root.join("tools/strongs/semantic/eval_user_queries_gateb.json"));
    let books_path = std::env::var_os("GATEB_BOOKS")
        .map(PathBuf::from)
        .unwrap_or_else(|| root.join("data/profiles/books.tsv"));

    let gold_text = std::fs::read_to_string(&gold_path)
        .with_context(|| format!("read {}", gold_path.display()))?;
    let gate: GateFile = serde_json::from_str(&gold_text).context("parse gate gold")?;
    let books = load_books(&books_path)?;

    let idx_path = std::env::var_os("GATEB_MODULE")
        .map(PathBuf::from)
        .unwrap_or_else(|| data.join("work/strongs/semantic/semantic-vec.sb"));
    let ru_path = data.join("modules/russyn.sb");
    let en_path = data.join("modules/engbsb.sb");
    for p in [&idx_path, &ru_path, &en_path] {
        if !p.exists() {
            bail!("нет модуля {}", p.display());
        }
    }
    let idx = Module::open(&idx_path).with_context(|| format!("open {}", idx_path.display()))?;
    let ru = Module::open(&ru_path).with_context(|| format!("open {}", ru_path.display()))?;
    let en = Module::open(&en_path).with_context(|| format!("open {}", en_path.display()))?;

    let mut rows = Vec::new();
    let mut strict_n = 0usize;
    let mut pericope_n = 0usize;
    let mut empty = 0usize;
    for q in &gate.queries {
        let gold: Vec<(Key, i64)> = q
            .expected_passages
            .iter()
            .filter_map(|p| parse_osis(&p.osis, &books).map(|k| (k, p.relevance)))
            .collect();
        let tm = if q.language == "ru" { &ru } else { &en };
        let hits = search_ranked(&idx, Some(tm), &q.query)?;
        let top5: Vec<Key> = hits
            .iter()
            .take(5)
            .map(|(_, _, book, chapter, verse)| Key {
                book: *book,
                chapter: *chapter,
                verse: *verse,
            })
            .collect();
        let strict = gold.iter().any(|(g, rel)| *rel >= 2 && top5.contains(g));
        let pericope = gold.iter().any(|(g, rel)| {
            *rel >= 2
                && top5.iter().any(|h| {
                    h.book == g.book && h.chapter == g.chapter && (h.verse - g.verse).abs() <= 3
                })
        });
        if strict {
            strict_n += 1;
        }
        if pericope {
            pericope_n += 1;
        }
        if hits.is_empty() {
            empty += 1;
        }
        rows.push(QueryReport {
            id: q.id.clone(),
            lang: q.language.clone(),
            query: q.query.clone(),
            strict_hit5: strict,
            pericope_hit5: pericope,
            empty: hits.is_empty(),
            top10: hits
                .iter()
                .take(10)
                .map(|(score, _, book, chapter, verse)| {
                    format!("{score:.6}:{book}:{chapter}:{verse}")
                })
                .collect(),
        });
    }
    let n = gate.queries.len().max(1) as f64;
    let report = Report {
        queries: gate.queries.len(),
        strict_hit5: strict_n as f64 / n,
        pericope_hit5: pericope_n as f64 / n,
        empty,
        per_query: rows,
    };
    println!("{}", serde_json::to_string_pretty(&report)?);
    eprintln!(
        "semantic_gateb: strict_hit5={:.4} pericope_hit5={:.4} empty={}",
        strict_n as f64 / n,
        pericope_n as f64 / n,
        empty
    );
    Ok(())
}
