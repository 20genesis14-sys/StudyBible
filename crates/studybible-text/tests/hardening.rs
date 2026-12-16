//! Тестовый контракт закалки studybible-text против топ-5 ловушек
//! текстовых движков (docs/experiments/TEXT-ENGINE-REFERENCES-2026-12-16.md,
//! раздел «Дорожная карта»). Каждый тест привязан к номеру риска.
//! Обновление голденов: `UPDATE_GOLDEN=1 cargo test -p studybible-text`.

use std::path::PathBuf;
use std::time::Instant;

use harfrust::{Direction, Script};
use studybible_text::bidi::{
    is_combining, reordered_levels_l1, split_runs, strong_script, trim_trailing_ws_end,
    visual_order, ScriptClass,
};
use studybible_text::parse_usfm;
use studybible_text::shape::{FontSet, Shaper};
use unicode_bidi::Level;

fn font_path(name: &str) -> PathBuf {
    PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("../../apps/studybible-flutter/assets/fonts")
        .join(name)
}

fn hebrew_font() -> (FontSet, u32) {
    let mut fonts = FontSet::new();
    let fid = fonts
        .add(std::fs::read(font_path("NotoSerifHebrew.ttf")).unwrap())
        .unwrap();
    (fonts, fid)
}

fn check_golden(name: &str, actual: &str) {
    let path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
        .join("tests/golden")
        .join(name);
    if std::env::var("UPDATE_GOLDEN").is_ok() {
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, actual).unwrap();
    }
    let expected = std::fs::read_to_string(&path)
        .unwrap_or_else(|_| panic!("нет голдена {} — прогони UPDATE_GOLDEN=1", path.display()));
    assert_eq!(actual, expected, "голден разъехался: {}", path.display());
}

// ---------- риск 1: кластерная целостность (буква+никуд неделимы) ----------

/// Ни одна операция движка не разрывает combining-последовательность:
/// для каждого combining-символа корпуса его байтовый offset не является
/// началом hb-кластера — он обязан попасть в кластер базовой буквы.
#[test]
fn cluster_integrity_hebrew_corpus() {
    let (fonts, fid) = hebrew_font();
    let font = fonts.get(fid).unwrap().clone();
    let mut shaper = Shaper::new();
    let mut checked = 0usize;
    let mut violations: Vec<String> = Vec::new();

    for data in [
        include_str!("../data/08-RUT.usfm") as &str,
        include_str!("../data/32-JON.usfm"),
    ] {
        let book = parse_usfm(data);
        for t in book.tokens.iter().filter(|t| t.is_original) {
            let text = t.text.as_str();
            if !text.chars().any(is_combining) {
                continue;
            }
            checked += 1;
            let shaped = shaper.shape(&font, fid, text, Script::HEBREW, Direction::RightToLeft);
            assert!(!shaped.glyphs.is_empty(), "пустой шейпинг: {text:?}");
            let clusters: Vec<u32> = shaped.glyphs.iter().map(|g| g.cluster).collect();
            for (off, c) in text.char_indices() {
                if is_combining(c) && clusters.contains(&(off as u32)) {
                    violations.push(format!(
                        "{text:?}: combining U+{:04X} на байте {off} открыл собственный кластер",
                        c as u32
                    ));
                }
            }
            // кластеры не пусты и не выходят за пределы текста
            for &cl in &clusters {
                assert!(
                    (cl as usize) < text.len(),
                    "{text:?}: cluster {cl} вне текста"
                );
            }
        }
    }
    assert!(checked > 400, "мало слов с никудом проверено: {checked}");
    assert!(violations.is_empty(), "{}\n", violations.join("\n"));
}

/// Тот же инвариант для склеенных движком кластеров: layout соединяет
/// многословные оригиналы тонким пробелом U+2009 в один буфер — склейка
/// не должна рвать combining-последовательности на стыках.
#[test]
fn cluster_integrity_joined_originals() {
    let (fonts, fid) = hebrew_font();
    let font = fonts.get(fid).unwrap().clone();
    let mut shaper = Shaper::new();
    // реальные слова Быт 1:1 с никудом и теамим, склейка как в layout.rs
    let text = "בְּרֵאשִׁ֖ית בָּרָ֣א";
    let shaped = shaper.shape(&font, fid, text, Script::HEBREW, Direction::RightToLeft);
    assert!(!shaped.glyphs.is_empty());
    for (off, c) in text.char_indices() {
        if is_combining(c) {
            assert!(
                !shaped.glyphs.iter().any(|g| g.cluster == off as u32),
                "{text:?}: combining U+{:04X}@{off} открыл кластер на стыке",
                c as u32
            );
        }
    }
}

// ---------- риск 2: склейка разноскриптных ранов (Avalonia #22651) ----------

/// Латиница+греческий+иврит в одной строке обязаны дать минимум три рана,
/// даже если все они покрываются одним шрифтом (Gentium): script — часть
/// ключа склейки. Ни один ран не содержит двух сильных скриптов.
#[test]
fn cross_script_runs_never_merge() {
    let line = "abc αβγ שלום";
    let runs = split_runs(line, Some(Level::ltr()));
    assert!(runs.len() >= 3, "runs={runs:?}");
    for r in &runs {
        let slice = &line[r.start..r.end];
        let mut scripts: Vec<ScriptClass> = slice.chars().filter_map(strong_script).collect();
        scripts.dedup();
        assert!(
            scripts.len() <= 1,
            "ран {slice:?} содержит несколько сильных скриптов: {scripts:?}"
        );
    }
    // границы точные: латиница, греческий, иврит — в своих ранах
    let texts: Vec<&str> = runs.iter().map(|r| &line[r.start..r.end]).collect();
    assert!(texts.iter().any(|t| t.contains("abc")), "{texts:?}");
    assert!(texts.iter().any(|t| t.contains("αβγ")), "{texts:?}");
    assert!(texts.iter().any(|t| t.contains("שלום")), "{texts:?}");
    // и они не в одном ране
    assert!(
        !texts.iter().any(|t| t.contains("abc") && t.contains("αβγ")),
        "{texts:?}"
    );
    assert!(
        !texts
            .iter()
            .any(|t| t.contains("αβγ") && t.contains("שלום")),
        "{texts:?}"
    );
}

/// RTL/LTR направление — тоже часть ключа: «иврит + латиница + иврит»
/// не схлопывается в один ран даже при одинаковом скрипте краёв.
#[test]
fn direction_is_part_of_run_key() {
    let line = "שלום abc שלום";
    let runs = split_runs(line, Some(Level::rtl()));
    let heb: Vec<_> = runs
        .iter()
        .filter(|r| r.script == ScriptClass::Hebrew)
        .collect();
    assert!(heb.iter().all(|r| r.rtl), "{runs:?}");
    assert!(
        runs.iter()
            .any(|r| r.script == ScriptClass::Latin && !r.rtl),
        "{runs:?}"
    );
}

// ---------- риск 3: числа внутри RTL (002 vs 200), полный UBA ----------

/// «иврит + число + иврит»: цифры получают собственный level-run (чётный,
/// LTR) — число не разворачивается и не растворяется в RTL-ране.
#[test]
fn numbers_in_rtl_get_own_level_run() {
    let line = "שלום 200 שלום";
    let runs = split_runs(line, Some(Level::rtl()));
    let num = runs.iter().find(|r| line[r.start..r.end].contains("200"));
    assert!(num.is_some(), "число не выделилось в ран: {runs:?}");
    let num = num.unwrap();
    assert!(!num.rtl, "числовой ран не должен быть RTL: {num:?}");
    assert_eq!(&line[num.start..num.end], "200");
}

/// Golden визуального порядка: «200» остаётся «200», а не «002».
#[test]
fn golden_numbers_in_rtl_visual_order() {
    let mut out = String::new();
    for line in ["שלום 200 שלום", "בראשית 12345 ברא", "abc 42 שלום xyz"] {
        let vis = visual_order(line, Some(Level::rtl()));
        out.push_str(&format!("{line} => {vis}\n"));
    }
    // ключевой инвариант до голдена: цифры подряд и в логическом порядке
    let vis = visual_order("שלום 200 שלום", Some(Level::rtl()));
    assert!(vis.contains("200"), "{vis:?}");
    assert!(!vis.contains("002"), "{vis:?}");
    check_golden("bidi-numbers-visual.txt", &out);
}

/// W5-подобные правила не должны быть квадратичными (go-text #307):
/// длинная серия цифр/пунктуации в RTL-контексте масштабируется линейно.
#[test]
fn bidi_perf_long_digit_series_is_not_quadratic() {
    let mk = |n: usize| -> String {
        let mut s = String::from("שלום ");
        for i in 0..n {
            s.push_str(if i % 7 == 0 { "1234," } else { "567" });
        }
        s.push_str(" שלום");
        s
    };
    let small = mk(250);
    let large = mk(2000); // 8x
    let bench = |text: &str| -> u128 {
        // прогрев + лучший из трёх — меньше шума debug-сборки
        split_runs(text, Some(Level::rtl()));
        let mut best = u128::MAX;
        for _ in 0..3 {
            let t = Instant::now();
            split_runs(text, Some(Level::rtl()));
            best = best.min(t.elapsed().as_nanos());
        }
        best
    };
    let t1 = bench(&small);
    let t2 = bench(&large);
    let ratio = t2 as f64 / t1.max(1) as f64;
    eprintln!("bidi perf: small={t1}ns large={t2}ns ratio={ratio:.1} (size x8)");
    assert!(
        ratio < 20.0,
        "квадратичный рост: ratio={ratio:.1} при x8 размера"
    );
}

// ---------- риск 4: хвостовые пробелы в BiDi-строках ----------

/// L1 при переносе строки ВНУТРИ параграфа: пробел на конце строки,
/// уровень которого в «сырых» уровнях отличается от параграфного,
/// обязан быть сброшен на уровень параграфа. Дискриминирующий тест:
/// без правила L1 (сырые уровни) он красный — доказано эмпирически.
#[test]
fn trailing_ws_inside_paragraph_resets_by_l1() {
    // RTL-параграф с LTR-вставкой в середине; перенос строки режет
    // параграф сразу после пробела за "abc" — конец строки ≠ конец параграфа
    let text = "שלום abc xyz";
    let ws = text.find("abc").unwrap() + 3; // байт пробела после "abc"
    assert_eq!(&text[ws..ws + 1], " ");
    let line = 0..ws + 1;
    assert!(
        line.end < text.len(),
        "строка обязана быть внутри параграфа"
    );

    // сырой уровень пробела (без L1) — LTR-контекст, level 2 ≠ para level 1:
    // именно это делает тест дискриминирующим
    let raw = unicode_bidi::BidiInfo::new(text, Some(Level::rtl()));
    assert_ne!(
        raw.levels[ws],
        Level::rtl(),
        "кейс перестал дискриминировать: сырой уровень уже параграфный"
    );

    // с L1 — хвостовой пробел строки на уровне параграфа
    let levels = reordered_levels_l1(text, Some(Level::rtl()), line);
    assert_eq!(
        levels[ws],
        Level::rtl(),
        "L1 не сбросил хвостовой пробел на уровень параграфа: {:?}",
        levels[ws]
    );
}

/// Многопараграфный текст: L1 применяется к СВОЕМУ параграфу с его
/// собственным параграфным уровнем. Два параграфа через \n с разными
/// направлениями (None — уровень из первого сильного каждого): первый
/// RTL, второй LTR. В обоих строка заканчивается пробелом в «чужом»
/// контексте, так что сырой уровень ≠ параграфному — кейс дискриминирует
/// и правило L1, и выбор параграфа (ревью раунд 2).
#[test]
fn reordered_levels_l1_multiparagraph() {
    let text = "שלום abc xyz\nabc שלום שלום xyz";
    let info = unicode_bidi::BidiInfo::new(text, None);
    assert_eq!(info.paragraphs.len(), 2, "ожидалось два параграфа");
    let nl = text.find('\n').unwrap();
    let base2 = nl + 1;
    assert_eq!(info.paragraphs[1].range.start, base2);

    // --- строка в ПЕРВОМ (RTL) параграфе: кончается пробелом после "abc" ---
    let ws1 = text.find("abc").unwrap() + 3;
    assert_eq!(&text[ws1..ws1 + 1], " ");
    // сырой уровень 2 (LTR-контекст) ≠ параграфной 1
    assert_ne!(info.levels[ws1], Level::rtl());
    let levels1 = reordered_levels_l1(text, None, 0..ws1 + 1);
    assert_eq!(
        levels1[ws1],
        Level::rtl(),
        "хвост строки в первом (RTL) параграфе не на его уровне"
    );

    // --- строка во ВТОРОМ (LTR) параграфе: кончается пробелом после
    // первого ивритского слова — пробел в RTL-окружении, сырой уровень 1
    // ≠ параграфной 0 ---
    let para2 = &text[base2..];
    let ws2 = base2 + para2.find("שלום").unwrap() + "שלום".len();
    assert_eq!(&text[ws2..ws2 + 1], " ");
    assert!(ws2 > ws1, "строка обязана лежать не в первом параграфе");
    assert_ne!(
        info.levels[ws2],
        Level::ltr(),
        "кейс перестал дискриминировать: сырой уровень уже LTR"
    );
    let levels2 = reordered_levels_l1(text, None, base2..ws2 + 1);
    assert_eq!(
        levels2[ws2],
        Level::ltr(),
        "хвост строки во втором (LTR) параграфе получил не его уровень: {:?} — \
         выбран чужой параграф или L1 не применено",
        levels2[ws2]
    );
}

/// Контракт краевых случаев: пустой вход — пустой результат без паники,
/// единообразно с split_runs/visual_order.
#[test]
fn reordered_levels_l1_edge_cases() {
    assert!(reordered_levels_l1("", None, 0..0).is_empty());
    // строка из одних пробелов — не пустой текст, но нет сильных символов
    let ws_only = reordered_levels_l1("   ", Some(Level::ltr()), 0..3);
    assert_eq!(ws_only.len(), 3);
    // диапазон, выступающий за конец текста, поджимается без паники
    let clamped = reordered_levels_l1("abc", Some(Level::ltr()), 0..usize::MAX);
    assert_eq!(clamped.len(), 3);
    // пустой диапазон внутри текста
    let empty_range = reordered_levels_l1("abc", Some(Level::ltr()), 1..1);
    assert_eq!(empty_range.len(), 3);
}

/// Хвостовые пробелы цельного параграфа и обрезка advance при переносе
/// (trim_trailing_ws_end). NB: уровень хвоста цельного RTL-параграфа
/// резолвится в направление параграфа уже по N1/N2 без всякого L1 —
/// дискриминирующая проверка правила L1 выше, здесь только trim-контракт.
#[test]
fn trailing_ws_resolves_to_paragraph_level_and_trims() {
    let rtl_line = "שלום עלייה  ";
    let levels = reordered_levels_l1(rtl_line, Some(Level::rtl()), 0..rtl_line.len());
    // уровни побайтовые: последний байт строки — пробел
    let last = levels[rtl_line.len() - 1];
    assert_eq!(
        last,
        Level::rtl(),
        "хвостовой пробел не на уровне параграфа: {last:?}"
    );
    // обрезка advance: конец строки без пробелов — конец последнего слова
    let trimmed = trim_trailing_ws_end(rtl_line);
    assert_eq!(&rtl_line[..trimmed], "שלום עלייה");
    assert!(trimmed < rtl_line.len());

    // боевой случай подстрочника: стык «ивритское слово — пробел — русская колонка»
    let mixed = "עלייה слово";
    let runs = split_runs(mixed, Some(Level::ltr()));
    assert!(runs.len() >= 2, "{runs:?}");
    assert!(runs
        .iter()
        .any(|r| r.script == ScriptClass::Hebrew && r.rtl));
    assert!(runs
        .iter()
        .any(|r| r.script == ScriptClass::Cyrillic && !r.rtl));
}

// ---------- риск 5: инвалидация кэша шейпинга ----------

/// Контракт инвалидации: единственная точка входа; полная при смене
/// темы/шрифтов, хвостовая по font_id. После инвалидации шейпинг работает
/// и пересчитывает слова (misses растут, hits не замирают навсегда).
#[test]
fn cache_invalidation_contract() {
    let mut fonts = FontSet::new();
    let f1 = fonts
        .add(std::fs::read(font_path("NotoSerifHebrew.ttf")).unwrap())
        .unwrap();
    let f2 = fonts
        .add(std::fs::read(font_path("GentiumBookPlus-Regular.ttf")).unwrap())
        .unwrap();
    let font1 = fonts.get(f1).unwrap().clone();
    let font2 = fonts.get(f2).unwrap().clone();
    let mut shaper = Shaper::new();

    shaper.shape(&font1, f1, "שלום", Script::HEBREW, Direction::RightToLeft);
    shaper.shape(&font2, f2, "λόγος", Script::GREEK, Direction::LeftToRight);
    assert_eq!(shaper.cache_len(), 2);

    // хвостовая: только записи f1
    let dropped = shaper.invalidate_font(f1);
    assert_eq!(dropped, 1);
    assert_eq!(shaper.cache_len(), 1);

    // перешейпинг после инвалидации — miss, не молчаливый отравленный hit
    let misses_before = shaper.misses;
    shaper.shape(&font1, f1, "שלום", Script::HEBREW, Direction::RightToLeft);
    assert_eq!(shaper.misses, misses_before + 1);

    // полная инвалидация — смена темы/шрифта
    shaper.invalidate();
    assert_eq!(shaper.cache_len(), 0);
    shaper.shape(&font2, f2, "λόγος", Script::GREEK, Direction::LeftToRight);
    assert_eq!(shaper.cache_len(), 1);
}
