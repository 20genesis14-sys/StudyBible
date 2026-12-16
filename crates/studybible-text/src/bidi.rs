//! BiDi-подготовка строки: разбивка на раны по (script, level) поверх
//! полного UBA (crate `unicode-bidi`, не самодельная эвристика).
//!
//! Закалка против известных ловушек (TEXT-ENGINE-REFERENCES-2026-12-16):
//!
//! 1. Разноскриптные раны НИКОГДА не склеиваются в один hb-буфер, даже если
//!    их покрывает один мультискриптовый шрифт (баг Avalonia #22651, наш кейс
//!    — Gentium с латиницей+греческим+кириллицей). Скрипт — часть ключа
//!    сравнения ранов, наравне с уровнем/направлением.
//! 2. Уровни чисел и слабых типов резолвит полный UBA (`unicode-bidi`),
//!    включая W-паттерны — число «200» внутри ивритской строки не становится
//!    «002» (Avalonia #6961) и образует собственный level-run.
//! 3. Combining-знаки (никуд, теамим, греческие диакритики U+0300–036F)
//!    не разрывают ран и не инициируют новый — наследуют скрипт базовой
//!    буквы (правило Minikin, кластерная целостность).
//! 4. Хвостовые пробелы строки резолвятся на уровень параграфа по правилу
//!    L1 — это делает сама библиотека в `reordered_levels`; здесь —
//!    явный хелпер обрезки их advance при переносе (go-text #297/#316,
//!    Minikin trimTrailingLineEndSpaces).

use unicode_bidi::{BidiInfo, Level};

/// Скриптовый класс рана — часть ключа склейки наряду с BiDi-уровнем.
/// `Common` — слабые/нейтральные символы, ран ещё не получил сильный скрипт
/// (числа/пунктуация/пробелы в начале строки).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum ScriptClass {
    Hebrew,
    Greek,
    Cyrillic,
    Latin,
    Arabic,
    Common,
}

/// Сильный скрипт символа по основным блокам Unicode нашего корпуса.
/// Combining-знаки и слабые типы возвращают `None` умышленно: они не имеют
/// мнения о скрипте рана и обязаны наследовать базу (никуд U+0591–05C7
/// лежит внутри еврейского блока и потому разрешается в `Hebrew` само).
pub fn strong_script(c: char) -> Option<ScriptClass> {
    let u = c as u32;
    if is_combining(c) {
        return None;
    }
    match u {
        0x0590..=0x05FF | 0xFB1D..=0xFB4F => Some(ScriptClass::Hebrew),
        0x0370..=0x03FF | 0x1F00..=0x1FFF => Some(ScriptClass::Greek),
        0x0400..=0x052F | 0x2DE0..=0x2DFF | 0xA640..=0xA69F => Some(ScriptClass::Cyrillic),
        0x0600..=0x06FF | 0x0750..=0x077F | 0xFB50..=0xFDFF | 0xFE70..=0xFEFF => {
            Some(ScriptClass::Arabic)
        }
        0x0041..=0x005A | 0x0061..=0x007A | 0x00C0..=0x024F | 0x1E00..=0x1EFF => {
            Some(ScriptClass::Latin)
        }
        _ => None,
    }
}

/// true, если символ — combining-знак, который обязан продолжать ран базовой
/// буквы независимо от всего (правило Minikin: U_GC_M продолжает ран).
pub fn is_combining(c: char) -> bool {
    let u = c as u32;
    matches!(
        u,
        0x0300..=0x036F
            | 0x0591..=0x05C7
            | 0x1AB0..=0x1AFF
            | 0x1DC0..=0x1DFF
            | 0x20D0..=0x20FF
            | 0xFE20..=0xFE2F
    )
}

/// Ран однородного (script, level) — неделимая единица шейпинга:
/// один hb-буфер никогда не покрывает два разных сильных скрипта
/// и никогда не смешивает два BiDi-уровня.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct Run {
    /// Байтовые границы в исходной строке (логический порядок).
    pub start: usize,
    pub end: usize,
    pub script: ScriptClass,
    /// Направление из чётности BiDi-уровня (полный UBA), не эвристика
    /// «по первому сильному».
    pub rtl: bool,
    pub level: u8,
}

/// Разбивка строки на раны (script, level).
///
/// Инварианты (тестовый контракт `tests/hardening.rs`):
/// - ни один ран не содержит символов двух разных сильных скриптов;
/// - combining-знак никогда не разрывает ран и не открывает новый;
/// - ран одноуровневый: смена BiDi-уровня — всегда граница рана, поэтому
///   числа в RTL-контексте (собственный чётный уровень) образуют свой ран
///   и шейпятся LTR внутри RTL-строки;
/// - слабые символы не инициируют смену скрипта — их уровень уже резолвлен
///   полным UBA и виден в `level` для layout'а.
pub fn split_runs(text: &str, para_level: Option<Level>) -> Vec<Run> {
    if text.is_empty() {
        return Vec::new();
    }
    let info = BidiInfo::new(text, para_level);
    // потребитель режет параграфы сам — здесь работаем внутри первого
    let para = match info.paragraphs.first() {
        Some(p) => p,
        None => return Vec::new(),
    };
    let base = para.range.start;
    let end_limit = para.range.end.min(text.len());

    let mut runs: Vec<Run> = Vec::new();
    let mut cur_start = 0usize;
    let mut cur_script: Option<ScriptClass> = None;
    let mut cur_level: Option<Level> = None;
    let mut started = false;

    for (off, c) in text.char_indices() {
        if off >= end_limit {
            break;
        }
        let level = info.levels[base + off];
        let strong = strong_script(c);

        if !started {
            started = true;
            cur_start = off;
            cur_script = strong;
            cur_level = Some(level);
            continue;
        }

        if is_combining(c) {
            // combining продолжает ран базы всегда — точка никогда не
            // открывает новый ран и не разрывает текущий
            continue;
        }

        let level_breaks = Some(level) != cur_level;
        let script_breaks = match (cur_script, strong) {
            (Some(cur), Some(new)) => cur != new,
            // слабый символ не инициирует смену скрипта; сильный после
            // слабого начала «догружает» скрипт рана, не разрывая его
            _ => false,
        };

        if level_breaks || script_breaks {
            let lv = cur_level.unwrap_or(level);
            runs.push(Run {
                start: cur_start,
                end: off,
                script: cur_script.unwrap_or(ScriptClass::Common),
                rtl: lv.is_rtl(),
                level: lv.number(),
            });
            cur_start = off;
            cur_script = strong;
            cur_level = Some(level);
        } else if cur_script.is_none() && strong.is_some() {
            cur_script = strong;
        }
    }
    if started {
        let lv = cur_level.unwrap_or(Level::ltr());
        runs.push(Run {
            start: cur_start,
            end: end_limit,
            script: cur_script.unwrap_or(ScriptClass::Common),
            rtl: lv.is_rtl(),
            level: lv.number(),
        });
    }
    runs
}

/// Правило UBA L1 для хвоста строки: trailing-whitespace (и управляющие)
/// получают уровень параграфа. `unicode-bidi` делает это внутри
/// `reordered_levels` — хелпер фиксирует контракт явно и возвращает
/// уровни по одному на байт в пределах параграфа.
///
/// Контракт краевых случаев единый с `split_runs`/`visual_order`:
/// пустой вход — пустой результат без паники.
///
/// Многопараграфный текст (`\n` внутри): параграф выбирается по
/// принадлежности `line.start` — L1 применяется к СВОЕМУ параграфу
/// с его собственным параграфным уровнем, а не к первому в тексте.
/// Строка, пересекающая `\n`, обрезается по конец своего параграфа:
/// trailing-whitespace чужого параграфа этой строкой не резолвится.
/// Диапазон за концом текста поджимается (layout может подать хвост,
/// выступающий за конец).
pub fn reordered_levels_l1(
    text: &str,
    para_level: Option<Level>,
    line: std::ops::Range<usize>,
) -> Vec<Level> {
    if text.is_empty() {
        return Vec::new();
    }
    let info = BidiInfo::new(text, para_level);
    // параграф, которому принадлежит начало строки; start за концом
    // текста — последний параграф (строка-хвост)
    let probe = line.start.min(text.len().saturating_sub(1));
    let para = match info
        .paragraphs
        .iter()
        .find(|p| p.range.contains(&probe))
        .or_else(|| info.paragraphs.last())
    {
        Some(p) => p,
        None => return Vec::new(),
    };
    let start = line.start.min(para.range.end);
    let end = line.end.min(para.range.end).max(start);
    info.reordered_levels(para, start..end)
}

/// Байтовая длина строки без хвостовых пробельных символов — сколько
/// текста реально несёт advance при переносе. Advance хвостовых пробелов
/// на конце строки не участвует ни в ширине строки, ни в выравнивании
/// (Minikin trimTrailingLineEndSpaces, go-text #297/#316).
pub fn trim_trailing_ws_end(text: &str) -> usize {
    text.trim_end_matches(|c: char| c.is_whitespace()).len()
}

/// Визуальный порядок строки целиком (правила L1+L2 библиотеки) —
/// для golden-тестов и будущего layout'а RTL-строк.
pub fn visual_order(text: &str, para_level: Option<Level>) -> String {
    let info = BidiInfo::new(text, para_level);
    let para = match info.paragraphs.first() {
        Some(p) => p,
        None => return String::new(),
    };
    info.reorder_line(para, para.range.clone()).into_owned()
}
