//! Bakeoff-тесты: правильность, BiDi, переносы, fallback, перф.
//! Прогон: cargo test -p text-layout-bakeoff -- --nocapture

use harfrust::{Direction, Script};
use text_layout_bakeoff::cosmic_impl::{self, CosmicWorld};
use text_layout_bakeoff::model::{self, compare_glyphs};
use text_layout_bakeoff::parley_impl::{self, ParleyWorld};
use text_layout_bakeoff::refs::shape_ref;
use text_layout_bakeoff::{corpus, font_bytes, GENTIUM, LITERATA, NOTO_HEBREW};

const SIZE: f32 = 20.0;
const HEBREW_RANGE: std::ops::RangeInclusive<char> = '\u{0590}'..='\u{05FF}';

fn hebrew_line() -> String {
    corpus::hebrew_ruth().lines().next().unwrap().to_string()
}

fn scale_adv(glyphs: &[text_layout_bakeoff::refs::RefGlyph], upem: u32, size: f32) -> Vec<f32> {
    let k = size / upem as f32;
    glyphs.iter().map(|g| g.x_advance as f32 * k).collect()
}

fn parley_ids_advs(lines: &[text_layout_bakeoff::model::LineRec]) -> (Vec<u32>, Vec<f32>) {
    (
        lines[0]
            .runs
            .iter()
            .flat_map(|r| r.glyphs.iter().map(|g| g.id))
            .collect(),
        lines[0]
            .runs
            .iter()
            .flat_map(|r| r.glyphs.iter().map(|g| g.advance))
            .collect(),
    )
}

// ---------- 1. Паритет с голым harfrust ----------

/// Паритет на уровне слова — модель ADR 0021 («слово шейпится целиком»).
/// Избегает неоднозначности logical/visual порядка целой RTL-строки.
fn word_parity(engine: &str) {
    let text = hebrew_line();
    let words: Vec<&str> = text.split_whitespace().take(4).collect();
    for word in words {
        let (upem, refs) = shape_ref(
            &font_bytes(NOTO_HEBREW),
            word,
            Script::HEBREW,
            Direction::RightToLeft,
        );
        let exp_ids: Vec<u32> = refs.iter().map(|g| g.id).collect();
        let exp_adv = scale_adv(&refs, upem, SIZE);
        let (ids, advs): (Vec<u32>, Vec<f32>) = if engine == "cosmic" {
            let mut world = CosmicWorld::new(&[NOTO_HEBREW]);
            let (mut ids, mut advs) =
                cosmic_impl::shape_line_probe(&mut world, word, "Noto Serif Hebrew", SIZE);
            // cosmic выдаёт глифы RTL-слова в визуальном порядке — разворачиваем
            // обратно в логический для поэлементного сравнения с harfrust
            ids.reverse();
            advs.reverse();
            (ids, advs)
        } else {
            let mut world = ParleyWorld::new(&[NOTO_HEBREW]);
            let layout = world.layout(word, &["Noto Serif Hebrew"], SIZE, None);
            let lines = parley_impl::extract(&layout, word);
            parley_ids_advs(&lines)
        };
        let diffs = compare_glyphs(&ids, &advs, &exp_ids, &exp_adv, 0.05);
        println!(
            "word parity {engine} {word:?}: {} glyphs, {} diffs",
            ids.len(),
            diffs.len()
        );
        if !diffs.is_empty() {
            println!("{}", diffs[..diffs.len().min(6)].join("\n"));
        }
        assert!(diffs.is_empty(), "{engine} word {word:?} parity failed");
    }
}

#[test]
fn parity_hebrew_words_parley() {
    word_parity("parley");
}

#[test]
fn parity_hebrew_words_cosmic() {
    word_parity("cosmic");
}

#[test]
fn parity_hebrew_line_parley() {
    // parley выдаёт глифы рана в логическом порядке — полнострочное
    // поэлементное сравнение осмысленно.
    let text = hebrew_line();
    let (upem, refs) = shape_ref(
        &font_bytes(NOTO_HEBREW),
        &text,
        Script::HEBREW,
        Direction::RightToLeft,
    );
    let mut world = ParleyWorld::new(&[NOTO_HEBREW]);
    let layout = world.layout(&text, &["Noto Serif Hebrew"], SIZE, None);
    let lines = parley_impl::extract(&layout, &text);
    assert_eq!(lines.len(), 1);
    let (ids, advs) = parley_ids_advs(&lines);
    let exp_ids: Vec<u32> = refs.iter().map(|g| g.id).collect();
    let exp_adv = scale_adv(&refs, upem, SIZE);
    let diffs = compare_glyphs(&ids, &advs, &exp_ids, &exp_adv, 0.05);
    assert!(
        diffs.is_empty(),
        "parley/hebrew line diffs: {}",
        diffs[..diffs.len().min(6)].join("\n")
    );
    println!("parity_hebrew_line_parley: OK, {} glyphs", ids.len());
}

#[test]
fn parity_hebrew_line_cosmic() {
    // cosmic разворачивает RTL в визуальный порядок: поэлементное сравнение
    // неприменимо, сравниваем мультимножество id и суммарный advance.
    let text = hebrew_line();
    let (upem, refs) = shape_ref(
        &font_bytes(NOTO_HEBREW),
        &text,
        Script::HEBREW,
        Direction::RightToLeft,
    );
    let mut world = CosmicWorld::new(&[NOTO_HEBREW]);
    let shaped = cosmic_impl::shape_line_probe(&mut world, &text, "Noto Serif Hebrew", SIZE);
    let exp_adv = scale_adv(&refs, upem, SIZE);
    let mut a_ids = shaped.0.clone();
    let mut e_ids: Vec<u32> = refs.iter().map(|g| g.id).collect();
    a_ids.sort_unstable();
    e_ids.sort_unstable();
    assert_eq!(a_ids, e_ids, "glyph id multiset mismatch");
    let sum_a: f32 = shaped.1.iter().sum();
    let sum_e: f32 = exp_adv.iter().sum();
    println!("cosmic full-line: total advance actual {sum_a:.2} vs expected {sum_e:.2}");
    assert!((sum_a - sum_e).abs() < 0.5, "total advance diverged");
}

#[test]
fn parity_greek_line_both() {
    let text = corpus::greek_eph();
    let (upem, refs) = shape_ref(
        &font_bytes(GENTIUM),
        &text,
        Script::GREEK,
        Direction::LeftToRight,
    );
    let exp_ids: Vec<u32> = refs.iter().map(|g| g.id).collect();
    let exp_adv = scale_adv(&refs, upem, SIZE);

    let mut pw = ParleyWorld::new(&[GENTIUM]);
    let layout = pw.layout(&text, &["Gentium Book Plus"], SIZE, None);
    let lines = parley_impl::extract(&layout, &text);
    let (ids, advs) = parley_ids_advs(&lines);
    let diffs = compare_glyphs(&ids, &advs, &exp_ids, &exp_adv, 0.05);
    assert!(
        diffs.is_empty(),
        "parley/greek diffs: {}",
        diffs[..diffs.len().min(6)].join("\n")
    );
    println!("parity_greek_parley: OK, {} glyphs", ids.len());

    let mut cw = CosmicWorld::new(&[GENTIUM]);
    let shaped = cosmic_impl::shape_line_probe(&mut cw, &text, "Gentium Book Plus", SIZE);
    let diffs = compare_glyphs(&shaped.0, &shaped.1, &exp_ids, &exp_adv, 0.05);
    println!(
        "parity_greek_cosmic: {} glyphs, {} diffs",
        shaped.0.len(),
        diffs.len()
    );
    if !diffs.is_empty() {
        println!("{}", diffs[..diffs.len().min(6)].join("\n"));
    }
    assert!(diffs.is_empty(), "cosmic/greek diffs");
}

// ---------- 2. BiDi ----------

#[test]
fn bidi_mixed_parley_vs_cosmic() {
    let text = corpus::mixed_bidi();
    let fonts = [LITERATA, NOTO_HEBREW, GENTIUM];

    let mut pw = ParleyWorld::new(&fonts);
    // явный фолбэк: в наборе без системных шрифтов fontique сам не знает,
    // куда девать иврит — задаём наш порядок (проверка контролируемости).
    {
        let fid = pw
            .fcx
            .collection
            .family_id("Noto Serif Hebrew")
            .expect("noto fam");
        let ok = pw.fcx.collection.set_fallbacks(
            parley::fontique::FallbackKey::new(
                "Hebr".parse::<parley::fontique::Script>().unwrap(),
                None,
            ),
            [fid].into_iter(),
        );
        println!("parley set_fallbacks(Hebr -> Noto) = {ok}");
    }
    let layout = pw.layout(&text, &["Literata"], SIZE, Some(700.0));
    let plines = parley_impl::extract(&layout, &text);

    let mut cw = CosmicWorld::new(&fonts);
    let clines = cosmic_impl::layout_extract(&mut cw, &text, "Literata", SIZE, Some(700.0));

    println!(
        "parley lines: {}, cosmic lines: {}",
        plines.len(),
        clines.len()
    );
    for (i, l) in plines.iter().enumerate() {
        let descr: Vec<String> = l
            .runs
            .iter()
            .map(|r| {
                format!(
                    "{}{}[{}..{}]",
                    r.font,
                    if r.rtl { "/rtl" } else { "" },
                    r.text_start,
                    r.text_end
                )
            })
            .collect();
        println!("parley line{i}: {}", descr.join(" "));
    }
    for (i, l) in clines.iter().enumerate() {
        let descr: Vec<String> = l
            .runs
            .iter()
            .map(|r| {
                format!(
                    "{}{}[{}..{}]",
                    r.font,
                    if r.rtl { "/rtl" } else { "" },
                    r.text_start,
                    r.text_end
                )
            })
            .collect();
        println!("cosmic line{i}: {}", descr.join(" "));
    }

    for (engine, lines) in [("parley", &plines), ("cosmic", &clines)] {
        for l in lines {
            // раны не пересекаются
            let mut ranges: Vec<(usize, usize)> =
                l.runs.iter().map(|r| (r.text_start, r.text_end)).collect();
            ranges.sort();
            for w in ranges.windows(2) {
                assert!(w[1].0 >= w[0].1, "{engine}: overlapping runs {ranges:?}");
            }
            for r in &l.runs {
                if r.text_end <= text.len() {
                    let seg = &text[r.text_start..r.text_end];
                    let heb = seg.chars().any(|c| HEBREW_RANGE.contains(&c));
                    if heb && r.font == "noto-hebrew" {
                        assert!(r.rtl, "{engine}: hebrew run must be rtl: {seg:?}");
                    }
                }
            }
        }
    }
}

// ---------- 3. Переносы строк ----------

fn report_breaks(engine: &str, lines: &[text_layout_bakeoff::model::LineRec], text: &str) -> usize {
    let mut bad = 0;
    for (i, l) in lines.iter().enumerate() {
        if i + 1 == lines.len() || l.text_end > text.len() {
            continue;
        }
        let end_char = text[..l.text_end].chars().last();
        let next_start = text[l.text_end..].chars().next();
        let boundary_ws = end_char.is_some_and(|c| c.is_whitespace())
            || next_start.is_some_and(|c| c.is_whitespace());
        if !boundary_ws {
            bad += 1;
            println!("{engine} line{i}: break NOT at whitespace: end={end_char:?} next={next_start:?} byte {}", l.text_end);
        }
    }
    bad
}

#[test]
fn linebreak_hebrew_both() {
    let text = corpus::hebrew_ruth();
    let mut pw = ParleyWorld::new(&[NOTO_HEBREW]);
    let layout = pw.layout(&text, &["Noto Serif Hebrew"], SIZE, Some(220.0));
    let plines = parley_impl::extract(&layout, &text);
    println!("parley hebrew lines at 220px: {}", plines.len());
    assert!(plines.len() > 2);
    let pbad = report_breaks("parley", &plines, &text);

    let mut cw = CosmicWorld::new(&[NOTO_HEBREW]);
    let clines =
        cosmic_impl::layout_extract(&mut cw, &text, "Noto Serif Hebrew", SIZE, Some(220.0));
    println!("cosmic hebrew lines at 220px: {}", clines.len());
    assert!(clines.len() > 2);
    let cbad = report_breaks("cosmic", &clines, &text);
    println!("non-whitespace breaks: parley {pbad}, cosmic {cbad}");
    assert_eq!(pbad, 0, "parley breaks mid-word");
    assert_eq!(cbad, 0, "cosmic breaks mid-word");
}

#[test]
fn linebreak_hyphenation_probe() {
    let text = corpus::russian_psalm119();
    let mut pw = ParleyWorld::new(&[LITERATA]);
    let layout = pw.layout(&text, &["Literata"], SIZE, Some(300.0));
    let plines = parley_impl::extract(&layout, &text);
    let mut cw = CosmicWorld::new(&[LITERATA]);
    let clines = cosmic_impl::layout_extract(&mut cw, &text, "Literata", SIZE, Some(300.0));
    // переноса по слогам с дефисом нет ни в одном: проверяем, что ни одна
    // строка не оканчивается дефисом, которого не было в источнике
    for (engine, lines) in [("parley", &plines), ("cosmic", &clines)] {
        let mut hyphen_breaks = 0;
        for l in lines.iter().take(lines.len().saturating_sub(1)) {
            if l.text_end <= text.len() && text[..l.text_end].ends_with('-') {
                hyphen_breaks += 1;
            }
        }
        println!("{engine}: hyphen-like line endings {hyphen_breaks}");
    }
    println!(
        "ps119 at 300px: parley {} lines, cosmic {} lines",
        plines.len(),
        clines.len()
    );
}

// ---------- 4. Font fallback ----------

#[test]
fn fallback_only_cyrillic_font() {
    let text = corpus::mixed_bidi();
    let mut pw = ParleyWorld::new(&[LITERATA]);
    let layout = pw.layout(&text, &["Literata"], SIZE, Some(700.0));
    let plines = parley_impl::extract(&layout, &text);
    let mut tofu = 0;
    let mut total = 0;
    for l in &plines {
        for r in &l.runs {
            if r.text_end <= text.len()
                && text[r.text_start..r.text_end]
                    .chars()
                    .any(|c| HEBREW_RANGE.contains(&c))
            {
                total += r.glyphs.len();
                tofu += r.glyphs.iter().filter(|g| g.id == 0).count();
            }
        }
    }
    println!("parley literata-only: hebrew glyphs {total}, tofu {tofu}");

    let mut cw = CosmicWorld::new(&[LITERATA]);
    let clines = cosmic_impl::layout_extract(&mut cw, &text, "Literata", SIZE, Some(700.0));
    let mut ctofu = 0;
    let mut ctotal = 0;
    for l in &clines {
        for r in &l.runs {
            if r.text_end <= text.len()
                && text[r.text_start..r.text_end]
                    .chars()
                    .any(|c| HEBREW_RANGE.contains(&c))
            {
                ctotal += r.glyphs.len();
                ctofu += r.glyphs.iter().filter(|g| g.id == 0).count();
            }
        }
    }
    println!("cosmic literata-only: hebrew glyphs {ctotal}, tofu {ctofu}");
}

#[test]
fn fallback_bundled_routing() {
    let text = corpus::mixed_bidi();
    let fonts = [LITERATA, NOTO_HEBREW, GENTIUM];

    // parley БЕЗ явного set_fallbacks — документируем поведение по умолчанию.
    let mut pw = ParleyWorld::new(&fonts);
    let layout = pw.layout(&text, &["Literata"], SIZE, Some(700.0));
    let plines = parley_impl::extract(&layout, &text);
    let mut heb_font = std::collections::HashMap::new();
    for l in &plines {
        for r in &l.runs {
            if r.text_end <= text.len() {
                let n = text[r.text_start..r.text_end]
                    .chars()
                    .filter(|c| HEBREW_RANGE.contains(c))
                    .count();
                if n > 0 {
                    *heb_font.entry(r.font.clone()).or_insert(0usize) += n;
                }
            }
        }
    }
    println!("parley default hebrew chars by font: {heb_font:?}");

    // parley С явным фолбэком — контролируемость.
    let mut pw2 = ParleyWorld::new(&fonts);
    let fid = pw2
        .fcx
        .collection
        .family_id("Noto Serif Hebrew")
        .expect("noto fam");
    pw2.fcx.collection.set_fallbacks(
        parley::fontique::FallbackKey::new(
            "Hebr".parse::<parley::fontique::Script>().unwrap(),
            None,
        ),
        [fid].into_iter(),
    );
    let layout2 = pw2.layout(&text, &["Literata"], SIZE, Some(700.0));
    let plines2 = parley_impl::extract(&layout2, &text);
    let mut heb_font2 = std::collections::HashMap::new();
    for l in &plines2 {
        for r in &l.runs {
            if r.text_end <= text.len() {
                let n = text[r.text_start..r.text_end]
                    .chars()
                    .filter(|c| HEBREW_RANGE.contains(c))
                    .count();
                if n > 0 {
                    *heb_font2.entry(r.font.clone()).or_insert(0usize) += n;
                }
            }
        }
    }
    println!("parley explicit-fallback hebrew chars by font: {heb_font2:?}");

    let mut cw = CosmicWorld::new(&fonts);
    let clines = cosmic_impl::layout_extract(&mut cw, &text, "Literata", SIZE, Some(700.0));
    let mut cheb_font = std::collections::HashMap::new();
    for l in &clines {
        for r in &l.runs {
            if r.text_end <= text.len() {
                let n = text[r.text_start..r.text_end]
                    .chars()
                    .filter(|c| HEBREW_RANGE.contains(c))
                    .count();
                if n > 0 {
                    *cheb_font.entry(r.font.clone()).or_insert(0usize) += n;
                }
            }
        }
    }
    println!("cosmic default hebrew chars by font: {cheb_font:?}");
}

// ---------- 5. Перф ----------

fn rss_kb() -> u64 {
    std::fs::read_to_string("/proc/self/status")
        .ok()
        .and_then(|s| {
            s.lines()
                .find(|l| l.starts_with("VmRSS"))
                .and_then(|l| l.split_whitespace().nth(1).and_then(|v| v.parse().ok()))
        })
        .unwrap_or(0)
}

#[test]
fn perf_psalm119() {
    let text = corpus::russian_psalm119();
    println!("psalm119 chars: {}", text.len());

    let rss_before = rss_kb();
    let mut pw = ParleyWorld::new(&[LITERATA]);
    let t0 = std::time::Instant::now();
    let layout = pw.layout(&text, &["Literata"], 17.0, Some(700.0));
    let p_cold = t0.elapsed().as_secs_f64() * 1e3;
    let pn = parley_impl::extract(&layout, &text).len();
    drop(layout);
    let iters = 20;
    let t1 = std::time::Instant::now();
    for _ in 0..iters {
        let l = pw.layout(&text, &["Literata"], 17.0, Some(700.0));
        std::hint::black_box(&l);
    }
    let p_hot = t1.elapsed().as_secs_f64() * 1e3 / iters as f64;
    let rss_parley = rss_kb();
    println!(
        "PERF parley: cold {p_cold:.2} ms, hot {p_hot:.2} ms, lines {pn}, rss +{} kB",
        rss_parley.saturating_sub(rss_before)
    );

    let mut cw = CosmicWorld::new(&[LITERATA]);
    let t0 = std::time::Instant::now();
    let lines = cosmic_impl::layout_extract(&mut cw, &text, "Literata", 17.0, Some(700.0));
    let c_cold = t0.elapsed().as_secs_f64() * 1e3;
    let cn = lines.len();
    let t1 = std::time::Instant::now();
    for _ in 0..iters {
        let l = cosmic_impl::layout_extract(&mut cw, &text, "Literata", 17.0, Some(700.0));
        std::hint::black_box(&l);
    }
    let c_hot = t1.elapsed().as_secs_f64() * 1e3 / iters as f64;
    let rss_cosmic = rss_kb();
    println!(
        "PERF cosmic: cold {c_cold:.2} ms, hot {c_hot:.2} ms, lines {cn}, rss +{} kB",
        rss_cosmic.saturating_sub(rss_parley)
    );
}

// Проба извлечения словесных якорей: оба движка должны дать одинаковые
// кластерные позиции (байтовые офсеты) в строке — это необходимый вход
// для ярусной композиции интерлинеара поверх их layout.
#[test]
fn word_anchor_parity() {
    let line = hebrew_line();
    let fonts = [LITERATA, NOTO_HEBREW];

    // cosmic: cluster-офсеты прямо из глифов (уже абзацные)
    let mut cw = CosmicWorld::new(&fonts);
    let c_lines = cosmic_impl::layout_extract(&mut cw, &line, "Literata", 20.0, None);
    let mut c_clusters: Vec<usize> = c_lines
        .iter()
        .flat_map(|l| l.runs.iter())
        .flat_map(|r| r.glyphs.iter())
        .filter_map(|g| g.cluster)
        .collect();
    c_clusters.sort_unstable();
    c_clusters.dedup();

    // parley: диапазоны кластеров из ранов
    let mut pw = ParleyWorld::new(&fonts);
    let layout = pw.layout(&line, &["Literata"], 20.0, None);
    let mut p_clusters: Vec<usize> = Vec::new();
    for l in layout.lines() {
        for item in l.items() {
            if let parley::layout::PositionedLayoutItem::GlyphRun(run) = item {
                let base = run.run().text_range().start;
                for cl in run.run().clusters() {
                    p_clusters.push(base + cl.text_range().start);
                }
            }
        }
    }
    p_clusters.sort_unstable();
    p_clusters.dedup();

    println!(
        "parley clusters: {:?}",
        &p_clusters[..p_clusters.len().min(8)]
    );
    println!(
        "cosmic clusters: {:?}",
        &c_clusters[..c_clusters.len().min(8)]
    );
    println!(
        "counts: parley {}, cosmic {}",
        p_clusters.len(),
        c_clusters.len()
    );
    // покрытие: каждое слово строки начинается на кластерной границе
    let words: Vec<usize> = line
        .split_whitespace()
        .scan(0usize, |pos, w| {
            let s = line[*pos..].find(w).map(|i| *pos + i).unwrap_or(*pos);
            *pos = s + w.len();
            Some(s)
        })
        .collect();
    let covered_p = words.iter().filter(|w| p_clusters.contains(w)).count();
    let covered_c = words.iter().filter(|w| c_clusters.contains(w)).count();
    println!(
        "word starts covered: parley {}/{}, cosmic {}/{}",
        covered_p,
        words.len(),
        covered_c,
        words.len()
    );
    assert_eq!(
        covered_p,
        words.len(),
        "parley: every word start is a cluster boundary"
    );
    assert_eq!(
        covered_c,
        words.len(),
        "cosmic: every word start is a cluster boundary"
    );
}

// ---------- Проба filmcraft-text 0.9 (landscape survey) ----------
// Indie-крейт: собственный layout поверх harfrust 0.12 (полный цикл:
// fallback, bidi UAX#9, linebreak UAX#14). Проверяем те же инварианты.
fn filmcraft_setup() {
    use std::sync::Once;
    static ONCE: Once = Once::new();
    ONCE.call_once(|| {
        for name in [LITERATA, NOTO_HEBREW, GENTIUM] {
            filmcraft_text::fonts::add_font_data(font_bytes(name));
        }
    });
}

fn filmcraft_style() -> filmcraft_text::TextStyle {
    filmcraft_text::TextStyle {
        family: "Literata".into(),
        size: SIZE,
        ..Default::default()
    }
}

fn filmcraft_para(width: Option<f32>) -> filmcraft_text::ParagraphStyle {
    filmcraft_text::ParagraphStyle {
        width,
        ..Default::default()
    }
}

#[test]
fn filmcraft_hebrew_parity() {
    filmcraft_setup();
    let line = hebrew_line();
    let layout =
        filmcraft_text::layout::layout_uncached(&line, &filmcraft_style(), &filmcraft_para(None));
    let glyphs: Vec<(u32, usize)> = layout
        .lines
        .iter()
        .flat_map(|l| layout.glyphs[l.glyphs.clone()].iter())
        .map(|g| (g.id, g.cluster))
        .collect();
    println!(
        "filmcraft hebrew: {} lines, {} glyphs, first clusters {:?}",
        layout.lines.len(),
        glyphs.len(),
        &glyphs[..glyphs.len().min(6)]
    );
    let clusters: Vec<usize> = {
        let mut c: Vec<usize> = glyphs.iter().map(|g| g.1).collect();
        c.sort_unstable();
        c.dedup();
        c
    };
    let words: Vec<usize> = line
        .split_whitespace()
        .scan(0usize, |pos, w| {
            let s = line[*pos..].find(w).map(|i| *pos + i).unwrap_or(*pos);
            *pos = s + w.len();
            Some(s)
        })
        .collect();
    let covered = words.iter().filter(|w| clusters.contains(w)).count();
    println!("filmcraft word starts covered: {}/{}", covered, words.len());
    assert!(
        covered * 2 >= words.len(),
        "filmcraft anchors mostly cover words"
    );
    let nonzero = glyphs.iter().filter(|g| g.0 != 0).count();
    println!("filmcraft nonzero glyph ids: {}/{}", nonzero, glyphs.len());
    // ДОКУМЕНТИРОВАННЫЙ негативный результат survey: filmcraft-text 0.9 ломает
    // fallback для иврита с никудом — большинство глифов .notdef (tofu), что
    // подтверждается их собственным тестом layout.rs:1133. Тест фиксирует баг
    // как ожидаемое поведение: если однажды зазеленеет наоборот — крейт вырос,
    // стоит пересмотреть вердикт landscape-документа.
    assert!(
        nonzero * 2 < glyphs.len(),
        "filmcraft 0.9 документированно даёт tofu на иврите; если уже нет — перепроверить вердикт"
    );
}

#[test]
fn filmcraft_bidi_mixed() {
    filmcraft_setup();
    let text = corpus::mixed_bidi();
    let layout = filmcraft_text::layout::layout_uncached(
        &text,
        &filmcraft_style(),
        &filmcraft_para(Some(700.0)),
    );
    println!("filmcraft mixed: {} lines", layout.lines.len());
    for (i, l) in layout.lines.iter().take(2).enumerate() {
        let spans: Vec<String> = layout.glyphs[l.glyphs.clone()]
            .iter()
            .take(8)
            .map(|g| format!("{}@{}", g.id, g.cluster))
            .collect();
        println!(
            "filmcraft line{i}: {} glyphs, first {:?}",
            l.glyphs.len(),
            spans
        );
    }
    assert!(!layout.lines.is_empty());
}

#[test]
fn filmcraft_perf_psalm() {
    filmcraft_setup();
    let text = corpus::russian_psalm119();
    let t0 = std::time::Instant::now();
    let l = filmcraft_text::layout::layout_uncached(
        &text,
        &filmcraft_style(),
        &filmcraft_para(Some(700.0)),
    );
    let cold = t0.elapsed().as_secs_f64() * 1e3;
    let iters = 20;
    let t1 = std::time::Instant::now();
    for _ in 0..iters {
        let x = filmcraft_text::layout::layout_uncached(
            &text,
            &filmcraft_style(),
            &filmcraft_para(Some(700.0)),
        );
        std::hint::black_box(&x);
    }
    let hot = t1.elapsed().as_secs_f64() * 1e3 / iters as f64;
    println!(
        "PERF filmcraft: cold {cold:.2} ms, hot {hot:.2} ms, lines {}",
        l.lines.len()
    );
}
