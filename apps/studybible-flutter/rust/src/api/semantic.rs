//! Рантайм семантического поиска `semantic-vec` (ADR 0032, состав
//! A+C+D+SIF): нормализация запроса → словарь (фразы, слова точное +
//! префиксное, шаблоны вопросов со слотом) → кандидаты: постинг-листы
//! A терминов + постинги соседей C + лексическая база FTS по исходному
//! запросу → реранк D → топ-K. Legacy-индексы используют SIF-среднее
//! int8-векторов терминов; harrier-индексы (dim=640 + внешние файлы
//! model_quantized.onnx/tokenizer.json рядом с модулем) — полнозапросный
//! ONNX-вектор и dense-скан корпуса. Сети на пути поиска нет: модель
//! локальная, а при её отсутствии рантайм откатывается на legacy D-канал.

use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::sync::{LazyLock, Mutex};
use std::time::{Duration, Instant};

use anyhow::{Result, anyhow};
use ndarray::Array2;
use ort::session::Session;
use ort::value::Tensor;
use rust_stemmers::{Algorithm, Stemmer};
use studybible_core::normalize::for_search;
use studybible_core::{BookCatalog, BookCode};
use studybible_store::{Module, SearchIndex};
use tokenizers::{Tokenizer, TruncationParams};

use super::module::{SearchHitInfo, find_aux_module, lock_module, open_cached};
use super::orig_idx::translated_verse;

const IDX_NAME: &str = "semantic-vec";
const IDX_SUBDIR: &str = "semantic";
const MAX_TERMS: usize = 12;
const MAX_CANDIDATES: usize = 800;

/// LEB128 (те же блобы, что в сборщике: Δid varint + байт веса).
fn rvarint(data: &[u8], pos: &mut usize) -> i64 {
    let mut shift = 0u32;
    let mut val = 0i64;
    loop {
        let b = data[*pos];
        *pos += 1;
        val |= i64::from(b & 0x7F) << shift;
        if b & 0x80 == 0 {
            return val;
        }
        shift += 7;
    }
}

/// Пары (id с накопленным дельта-сдвигом, вес int8 0..255).
fn decode_pairs(blob: &[u8]) -> Vec<(i64, i64)> {
    let mut out = Vec::new();
    let mut prev = 0i64;
    let mut pos = 0usize;
    while pos < blob.len() {
        prev += rvarint(blob, &mut pos);
        let w = blob[pos];
        pos += 1;
        out.push((prev, i64::from(w)));
    }
    out
}
/// Нормализованный ключ термина (верх `for_search`: NFD, регистр,
/// `ё`→`е`; пунктуация в пробел, схлопывание) — как norm() в сборщике.
fn norm(s: &str) -> String {
    let s = for_search(s);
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

/// int8-вектор с per-vector scale (scale f32le + int8[dim]) → f32.
fn dequant(blob: &[u8], dim: usize) -> Option<Vec<f32>> {
    if blob.len() < 4 + dim {
        return None;
    }
    let scale = f32::from_le_bytes(blob[..4].try_into().ok()?) / 127.0;
    Some(
        blob[4..4 + dim]
            .iter()
            .map(|&b| (b as i8) as f32 * scale)
            .collect(),
    )
}

fn cosine(a: &[f32], b: &[f32]) -> f32 {
    // оба вектора L2-нормированы до квантования: косинус ≈ скалярное
    a.iter().zip(b.iter()).map(|(x, y)| x * y).sum()
}

/// Скалярное произведение запроса с int8-строкой без материализации
/// вектора стиха. Формат тот же, что в dequant(): scale f32le + int8[dim].
fn dot_quant(q: &[f32], blob: &[u8]) -> Option<f32> {
    let dim = q.len();
    if blob.len() < 4 + dim {
        return None;
    }
    let scale = f32::from_le_bytes(blob[..4].try_into().ok()?) / 127.0;
    let mut acc = 0.0f32;
    for (x, &b) in q.iter().zip(blob[4..4 + dim].iter()) {
        acc += x * f32::from(b as i8);
    }
    Some(acc * scale)
}

const HARRIER_QUERY_PREFIX: &str =
    "Instruct: Given a web search query, retrieve relevant passages that answer the query\nQuery: ";
const HARRIER_ONNX: &str = "model_quantized.onnx";
const HARRIER_TOKENIZER: &str = "tokenizer.json";
const HARRIER_MAX_LEN: usize = 128;
const HARRIER_DIM: usize = 640;
const DENSE_UNION: usize = 200;

struct HarrierEncoder {
    tokenizer: Tokenizer,
    session: Session,
}

/// Слот кеша энкодера: готовая сессия или отметка о сбое загрузки с
/// моментом последней попытки (для отложенного retry — ревью harrier-int8,
/// находка 2: разовый IO-сбой не должен навсегда выключать harrier).
enum HarrierSlot {
    Ready(HarrierEncoder),
    Failed(Instant),
}

static HARRIER_ENCODERS: LazyLock<Mutex<HashMap<PathBuf, HarrierSlot>>> =
    LazyLock::new(|| Mutex::new(HashMap::new()));

/// Пауза перед повторной попыткой загрузки после сбоя: файл 328 МБ, поэтому
/// retry не на каждый запрос, но и не «никогда до перезапуска процесса».
const HARRIER_RETRY_AFTER: Duration = Duration::from_secs(60);

/// Предупреждения о fallback печатаются один раз за процесс НА ПРИЧИНУ
/// (ревью harrier-int8 раунд 2: единый флаг гасил разные причины друг за
/// друга). Ключ — короткая статическая строка причины; повторы той же
/// причины (например, retry с тем же сбоем) не спамят лог на каждый запрос.
static HARRIER_WARNED: LazyLock<Mutex<HashSet<&'static str>>> =
    LazyLock::new(|| Mutex::new(HashSet::new()));

fn harrier_warn(reason: &'static str, msg: &str) {
    if let Ok(mut seen) = HARRIER_WARNED.lock() {
        if seen.insert(reason) {
            eprintln!("semantic: {msg}");
        }
    }
}

fn harrier_load(dir: &Path) -> Result<HarrierEncoder> {
    let tok_path = dir.join(HARRIER_TOKENIZER);
    let onnx_path = dir.join(HARRIER_ONNX);
    let mut tokenizer = Tokenizer::from_file(&tok_path)
        .map_err(|e| anyhow!("harrier tokenizer {}: {e}", tok_path.display()))?;
    tokenizer
        .with_truncation(Some(TruncationParams {
            max_length: HARRIER_MAX_LEN,
            ..Default::default()
        }))
        .map_err(|e| anyhow!("harrier truncation: {e}"))?;
    let env = ort::init()
        .build()
        .map_err(|e| anyhow!("onnxruntime init: {e}"))?;
    let builder = Session::builder(&env).map_err(|e| anyhow!("onnxruntime builder: {e}"))?;
    let mut builder = builder
        .with_intra_threads(2)
        .map_err(|e| anyhow!("onnxruntime threads: {e}"))?;
    let session = builder
        .commit_from_file(&onnx_path)
        .map_err(|e| anyhow!("harrier onnx {}: {e}", onnx_path.display()))?;
    Ok(HarrierEncoder { tokenizer, session })
}

impl HarrierEncoder {
    fn encode_query(&mut self, query: &str) -> Result<Vec<f32>> {
        let prompt = format!("{HARRIER_QUERY_PREFIX}{query}");
        let enc = self
            .tokenizer
            .encode(prompt.as_str(), true)
            .map_err(|e| anyhow!("harrier encode: {e}"))?;
        let ids_vec: Vec<i64> = enc.get_ids().iter().map(|&x| i64::from(x)).collect();
        let mask_vec: Vec<i64> = enc
            .get_attention_mask()
            .iter()
            .map(|&x| i64::from(x))
            .collect();
        let n = ids_vec.len();
        let ids = Array2::from_shape_vec((1, n), ids_vec)?;
        let mask = Array2::from_shape_vec((1, n), mask_vec)?;
        let outputs = self
            .session
            .run(ort::inputs![
                "input_ids" => Tensor::from_array(ids)
                    .map_err(|e| anyhow!("harrier input_ids: {e}"))?,
                "attention_mask" => Tensor::from_array(mask)
                    .map_err(|e| anyhow!("harrier attention_mask: {e}"))?,
            ])
            .map_err(|e| anyhow!("harrier run: {e}"))?;
        let mut v = {
            let arr = outputs["sentence_embedding"]
                .try_extract_array::<f32>()
                .map_err(|e| anyhow!("harrier output: {e}"))?;
            arr.iter().copied().collect::<Vec<f32>>()
        };
        let norm = v.iter().map(|x| x * x).sum::<f32>().sqrt();
        if norm > 0.0 {
            for x in &mut v {
                *x /= norm;
            }
        }
        Ok(v)
    }
}

fn harrier_assets_in(dir: &Path) -> bool {
    dir.join(HARRIER_ONNX).exists() && dir.join(HARRIER_TOKENIZER).exists()
}

/// Каталог внешних harrier-артефактов. Боевой индекс обычно открывается как
/// `modules/semantic-vec.sbz`, а модель при этом лежит либо рядом с ним,
/// либо в developer-дереве `work/strongs/semantic/` корня данных.
fn harrier_asset_dir(idx: &Module) -> Option<PathBuf> {
    let mut cur = idx.path().parent();
    while let Some(p) = cur {
        if harrier_assets_in(p) {
            return Some(p.to_path_buf());
        }
        for cand in [p.join("work/strongs/semantic"), p.join("modules")] {
            if harrier_assets_in(&cand) {
                return Some(cand);
            }
        }
        cur = p.parent();
    }
    None
}

/// ONNX-вектор запроса harrier-270m int8. Модель — внешний данные-артефакт:
/// model_quantized.onnx(+_data) и tokenizer.json рядом с semantic-vec или
/// в work/strongs/semantic корня данных. Отсутствие файлов не является
/// ошибкой поиска: рантайм откатывается на legacy D-канал из vec_term, но
/// переход логируется (один раз за процесс) — иначе некалиброванный режим
/// включался бы незаметно (ревью harrier-int8, находка 1). Сбой загрузки
/// кэшируется с таймстампом и повторяется через HARRIER_RETRY_AFTER, а не
/// навсегда (находка 2).
fn harrier_query_vector(idx: &Module, query: &str, dim: usize) -> Option<Vec<f32>> {
    if dim != HARRIER_DIM {
        return None;
    }
    let dir = match harrier_asset_dir(idx) {
        Some(d) => d,
        None => {
            harrier_warn(
                "no-assets",
                "harrier dim=640, но model_quantized.onnx/tokenizer.json не найдены \
                 рядом с semantic-vec — активен legacy SIF-путь (не калиброван для harrier-индекса)",
            );
            return None;
        }
    };
    let mut cache = HARRIER_ENCODERS.lock().ok()?;
    if let Some(HarrierSlot::Ready(enc)) = cache.get_mut(&dir) {
        return harrier_encode_logged(enc, query, dim, &dir);
    }
    if let Some(HarrierSlot::Failed(at)) = cache.get(&dir) {
        if at.elapsed() < HARRIER_RETRY_AFTER {
            return None;
        }
    }
    match harrier_load(&dir) {
        Ok(mut enc) => {
            let out = harrier_encode_logged(&mut enc, query, dim, &dir);
            cache.insert(dir, HarrierSlot::Ready(enc));
            out
        }
        Err(e) => {
            harrier_warn(
                "load-failed",
                &format!(
                    "harrier load failed in {}: {e} — legacy SIF-путь активен, retry через {}s",
                    dir.display(),
                    HARRIER_RETRY_AFTER.as_secs(),
                ),
            );
            cache.insert(dir, HarrierSlot::Failed(Instant::now()));
            None
        }
    }
}

fn harrier_encode_logged(
    enc: &mut HarrierEncoder,
    query: &str,
    dim: usize,
    dir: &Path,
) -> Option<Vec<f32>> {
    match enc.encode_query(query) {
        Ok(v) if v.len() == dim => Some(v),
        Ok(v) => {
            harrier_warn(
                "dim-mismatch",
                &format!(
                    "harrier output dim {} != {dim} в {} — legacy SIF-путь активен",
                    v.len(),
                    dir.display(),
                ),
            );
            None
        }
        Err(e) => {
            harrier_warn(
                "encode-error",
                &format!(
                    "harrier encode failed in {}: {e} — legacy SIF-путь активен",
                    dir.display(),
                ),
            );
            None
        }
    }
}

/// Полный dense-скан vec_verse: 31 тыс. × 640 int8 — около 20 млн
/// умножений, допустимо для интерактивного запроса и не требует ANN-индекса.
fn dense_scan(idx: &Module, qv: &[f32]) -> Vec<(i64, f32)> {
    let mut out = Vec::new();
    let Ok(mut st) = idx.conn().prepare("SELECT vid, blob FROM vec_verse") else {
        return out;
    };
    let rows = match st.query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, Vec<u8>>(1)?))) {
        Ok(rows) => rows,
        Err(_) => return out,
    };
    for row in rows.flatten() {
        if let Some(d) = dot_quant(qv, &row.1) {
            out.push((row.0, d));
        }
    }
    out.sort_by(|a, b| b.1.total_cmp(&a.1));
    out
}

/// Занести термин с его SIF-весом (1..256; нет в sif_w — вес по умолчанию).
fn add_term(seen: &mut HashMap<i64, f32>, m: &Module, vid: i64) -> Result<()> {
    add_term_f(seen, m, vid, 1.0)
}

/// Раскодированный блоб постингов добавить в карту весов
/// (Δvarint verse_no + u8 вес; вклад = w8·sif/255).
fn add_postings(score: &mut HashMap<i64, f32>, blob: &[u8], sif: f32) {
    for (vno, w8) in decode_pairs(blob) {
        *score.entry(vno).or_insert(0.0) += f32::from(w8 as u8) * sif / 255.0;
    }
}

/// Термин с понижающим множителем веса (stem-совпадения — 0.6).
fn add_term_f(seen: &mut HashMap<i64, f32>, m: &Module, vid: i64, factor: f32) -> Result<()> {
    if seen.contains_key(&vid) || seen.len() >= MAX_TERMS {
        return Ok(());
    }
    let w: Option<i64> = m
        .conn()
        .query_row("SELECT w FROM sif_w WHERE term_vid=?1", [vid], |r| r.get(0))
        .ok();
    seen.insert(vid, (w.unwrap_or(200) as f32 + 1.0) * factor);
    Ok(())
}

struct Matches {
    /// Есть ли содержательный словарный якорь: точное/стем-совпадение,
    /// порождённое НЕ функциональным словом (is_fn). Ревью P2a круг 2:
    /// «you»/«he»/«the» — валидные записи term_norm с постингами, поэтому
    /// точный якорь по ним утекает так же, как FTS-свидетельство;
    /// функциональное слово не может быть ЕДИНСТВЕННЫМ основанием выдачи,
    /// хотя остаётся в извлечении терминов и векторе запроса.
    content_anchor: bool,
    /// (vid, вес SIF 1..256)
    terms: Vec<(i64, f32)>,
    /// vid vec_tmpl
    tmpl: Vec<i64>,
}

/// Стоп-слова разбора запроса — не термины и не содержательные лексемы.
/// Единственный список в движке: используется и при матчинге терминов
/// (match_terms), и при признании FTS-свидетельства содержательным
/// (порог пустой выдачи). Только английские: русские короткие слова
/// («не», «что», «о»…) — валидные термины term_norm карточек, резать
/// их нельзя.
const STOP: &[&str] = &[
    "a", "an", "and", "any", "as", "at", "be", "but", "by", "for", "from", "her", "his", "in",
    "into", "is", "it", "not", "of", "on", "or", "that", "the", "their", "this", "to", "unto",
    "upon", "who", "whom", "with",
];

/// Расширенный набор функциональных слов (ревью P2a, круг 2). STOP — только
/// для извлечения терминов в match_terms и расширять его нельзя: почти все
/// функциональные слова являются ВАЛИДНЫМИ записями term_norm («you» vid
/// 3736 с post_topic n=120, «he» 8861, «the» 13923 и т.д.), то есть утечка
/// идёт по ДВУМ каналам сразу — не только FTS-свидетельство, но и точный
/// словарный якорь («you qwfp zxcvbnm» проходил бы и при строгом FTS).
/// FN применяется только на стороне ДОКАЗАТЕЛЬСТВА (якорь + FTS-оговорка):
/// функциональное слово само по себе не является свидетельством осмысленной
/// темы, но продолжает участвовать в извлечении терминов и векторе запроса.
/// Модальные will/may сознательно НЕ входят: «will» — настоящая тема
/// картотеки («воля Божия»), а одиночный запрос «will» — легитимная тема,
/// а не шум (та же логика, что с «nonsensical»). Русские короткие слова
/// («не», «что», «о») — тоже валидные термины term_norm, но как
/// единственное основание выдачи топически пусты.
const FN_EXTRA: &[&str] = &[
    "he",
    "we",
    "you",
    "my",
    "me",
    "was",
    "are",
    "have",
    "do",
    "no",
    "so",
    "if",
    "all",
    "shall",
    "i",
    "they",
    "she",
    "your",
    "yours",
    "our",
    "ours",
    "him",
    "them",
    "us",
    "its",
    "were",
    "been",
    "being",
    "am",
    "has",
    "had",
    "does",
    "did",
    "would",
    "could",
    "should",
    "must",
    "can",
    "shalt",
    "wilt",
    "hath",
    "doth",
    "dost",
    "art",
    "ye",
    "thee",
    "thou",
    "thy",
    "thine",
    "mine",
    "might",
    "happen",
    "happens",
    "nor",
    "yet",
    "than",
    "then",
    "when",
    "where",
    "which",
    "what",
    "whose",
    "why",
    "how",
    "here",
    "there",
    "now",
    "ever",
    "never",
    "always",
    "often",
    "still",
    "even",
    "only",
    "just",
    "also",
    "very",
    "too",
    "some",
    "such",
    "same",
    "own",
    "other",
    "others",
    "another",
    "each",
    "either",
    "neither",
    "both",
    "few",
    "many",
    "more",
    "most",
    "much",
    "less",
    "least",
    "every",
    "everything",
    "everyone",
    "something",
    "someone",
    "anything",
    "anyone",
    "nothing",
    "none",
    "nobody",
    "everybody",
    "somebody",
    "anybody",
    "about",
    "above",
    "across",
    "after",
    "again",
    "against",
    "along",
    "among",
    "around",
    "before",
    "behind",
    "below",
    "beneath",
    "beside",
    "besides",
    "between",
    "beyond",
    "down",
    "during",
    "off",
    "out",
    "over",
    "through",
    "throughout",
    "till",
    "under",
    "until",
    "up",
    "within",
    "without",
    "therefore",
    "thus",
    "hence",
    "thence",
    "whence",
    "wherein",
    "whereby",
    "wherefore",
    "howbeit",
    "nevertheless",
    "nonetheless",
    "notwithstanding",
    "else",
    "rather",
    "whether",
    "while",
    "whilst",
    "though",
    "although",
    "because",
    "since",
    "unless",
    "except",
    "lest",
    "yea",
    "nay",
    "per",
    "via",
    "vs",
    "etc",
    "ie",
    "eg",
    "не",
    "что",
    "и",
    "в",
    "на",
    "с",
    "по",
    "за",
    "к",
    "у",
    "от",
    "до",
    "из",
    "для",
    "как",
    "но",
    "же",
    "ли",
    "или",
    "если",
    "то",
    "это",
    "этот",
    "эта",
    "эти",
    "все",
    "всё",
    "мы",
    "вы",
    "они",
    "он",
    "она",
    "оно",
    "я",
    "ты",
    "его",
    "её",
    "их",
    "мой",
    "твой",
    "свой",
    "кто",
    "чем",
    "где",
    "когда",
    "уже",
    "ещё",
    "только",
    "тоже",
    "также",
    "да",
    "нет",
    "при",
    "над",
    "под",
    "про",
    "без",
    "со",
    "во",
    "об",
    "обо",
    "ото",
    "бы",
    "ведь",
    "вот",
    "вон",
    "там",
    "здесь",
    "тут",
    "теперь",
    "всегда",
    "никогда",
    "иногда",
    "очень",
    "лишь",
    "хотя",
    "чтобы",
    "чтоб",
    "какой",
    "какая",
    "какие",
    "который",
    "которая",
    "которые",
    "которому",
    "сам",
    "сама",
    "сами",
    "много",
    "мало",
    "после",
    "могут",
    "можно",
    "нужно",
];

/// Метатекстовая обвязка вопросов (починки разбора запросов 2026-12-18):
/// слова, которыми спрашивают ПРО текст («где места, слова, сказано,
/// написано, scripture, passages…»), а не тему запроса. Список составлен
/// по грамматическому классу обвязки (повелительные глаголы «найди/
/// покажи/расскажи»; метатекстовые существительные «места/тексты/
/// стихи/библия/глава»; прямые EN-эквиваленты), а не по тематике
/// конкретного бенчмарка. Участвует только через is_fn — как FN_EXTRA:
/// когда рядом есть содержательный токен, слово не бывает термином,
/// FTS-подзапросом и якорем. Если содержательного токена нет, разбор
/// fallback'ом сохраняет исходные токены, но доказательством выдачи
/// становится только метатекстовое существительное («words»/«слова» как
/// тема речи); общие функциональные слова доказательством не становятся.
const BOILERPLATE: &[&str] = &[
    // метатекстовые существительные — «текст» как артефакт, не тема
    "scripture",
    "scriptures",
    "passage",
    "passages",
    "verse",
    "verses",
    "chapter",
    "chapters",
    "bible",
    "biblical",
    "testament",
    "text",
    "texts",
    "place",
    "places",
    // «word» единственного числа НЕ включено: «Слово» (Логос, слово Божье) —
    // тема, не обвязка. Множественное «words» вопросов вида «where are the
    // words about…» — метатекстовая рамка; если другого содержательного
    // токена нет, метатекстовое существительное само становится тематическим
    // fallback'ом («words»/«слова» как тема речи), а общие функциональные
    // слова («the», «you») тематически пусты и fallback'ом не становятся.
    "words",
    // повелительные/вспомогательные глаголы обращения к поиску
    "find",
    "show",
    "tell",
    "give",
    "list",
    "read",
    "search",
    "quote",
    "locate",
    "say",
    "says",
    "said",
    "advise",
    "advises",
    "advised",
    // русские метатекстовые существительные (ед./мн. и частые падежи —
    // фильтр точный, стема здесь нет)
    "библия",
    "библии",
    "библию",
    "библией",
    "библейские",
    "библейский",
    "библейская",
    "библейское",
    "библейских",
    "места",
    "место",
    "мест",
    "местах",
    "тексты",
    "текст",
    "текстов",
    "текстах",
    "слова",
    "слов",
    "стихи",
    "стих",
    "стихов",
    "стихе",
    "пассаж",
    "отрывок",
    "отрывки",
    "глава",
    "главы",
    "писание",
    "писании",
    "писания",
    // НЕ включены «завет/завета/завете» (завет Бога с Авраамом — тема
    // запроса, не обвязка) и единственное «слово» («слово Божье» — тема).
    // Множественные «слова/слов» — рамка «где найти слова о…»; без другого
    // содержания они допустимы как тематический fallback, в отличие от
    // топически пустых функциональных слов.
    // русские глаголы обращения + метаглаголы «говорить/писать/находить»
    "найди",
    "найти",
    "покажи",
    "показать",
    "расскажи",
    "назови",
    "перечисли",
    "говорится",
    "сказано",
    "написано",
    "описано",
    "рассказано",
    "упоминается",
    "перечислены",
    "описан",
    "описывает",
];

fn is_fn(w: &str) -> bool {
    STOP.contains(&w) || FN_EXTRA.contains(&w) || BOILERPLATE.contains(&w)
}

/// Совпадения запроса со словарём: целая фраза, слова (точное, при
/// промахе — префикс для мягкой деградации опечаток), шаблон
/// «префикс{X}суффикс» со слотом в словаре.
fn match_terms(m: &Module, nq: &str) -> Result<Matches> {
    let conn = m.conn();
    let mut seen: HashMap<i64, f32> = HashMap::new();
    let mut st_phrase = conn.prepare("SELECT vid FROM term_norm WHERE norm=?1")?;
    let mut st_exact = conn.prepare("SELECT vid FROM term_norm WHERE norm=?1")?;
    let mut st_stem =
        conn.prepare("SELECT vid FROM term_stem WHERE stem=?1 ORDER BY prio ASC, vid ASC LIMIT 4")?;
    let mut st_pref = conn.prepare("SELECT vid FROM term_norm WHERE norm LIKE ?1 LIMIT 2")?;
    let st_en = Stemmer::create(Algorithm::English);
    let st_ru = Stemmer::create(Algorithm::Russian);
    // Содержательность якоря (ревью P2a круг 2): свидетельством считается
    // совпадение, порождённое НЕ функциональным словом. Исключение —
    // метатекстовая рамка: если настоящего контента нет, «слова»/«words»
    // сами считаются темой. Общие функциональные слова не считаются —
    // одиночное «you»/«the» остаётся шумом, хоть и валидной записью term_norm.
    let has_content_token = nq.split_whitespace().any(|t| !is_fn(t));
    let frame_fallback = |t: &str| !has_content_token && BOILERPLATE.contains(&t);
    let anchor_content = |t: &str| !is_fn(t) || frame_fallback(t);
    let phrase_anchor_content = nq.split_whitespace().any(|t| anchor_content(t));
    let mut content_anchor = false;
    // целая фраза (многословные термины/фразы)
    let rows = st_phrase.query_map([nq], |r| r.get::<_, i64>(0))?;
    for v in rows {
        let v = v?;
        if phrase_anchor_content {
            content_anchor = true;
        }
        add_term(&mut seen, m, v)?;
    }
    // слова: двухуровневый матчинг — точное → стем (вес ×0.6, кэп 4 по
    // prio) → префикс. Стем не вытесняет точное совпадение (ранний
    // continue). Декомпозиция составных заголовков (шаг 6.4):
    // «ABSTINENCE, TOTAL» / «ACCUSATION, FALSE» — первое слово
    // (headword) полный вес 1.0, модификаторы ×0.75.
    // Шаг 10.5: стоп-слова не термины — «AMUSEMENTS AND WORLDLY
    // PLEASURES» не должно подмешивать 120 стихов с союзом «and».
    // Список — модульный STOP, он же решает содержательность
    // FTS-свидетельства в пороге пустой выдачи.
    // Извлечение: функциональные слова пропускаются (is_fn — STOP ∪
    // FN_EXTRA, en+ru) — не тратят бюджет MAX_TERMS=12, первое служебное
    // слово не получает pos_w=1.0, его post_topic/vec_term не
    // подмешиваются в запрос («что», «не», «где», «you», «he» — валидные
    // записи term_norm с постингами n=120). Если в запросе нет ни одного
    // содержательного токена — fallback: обрабатываются исходные токены
    // целиком (пустого разбора быть не должно). pos_w=1.0 — у первого
    // оставшегося после фильтрации токена (индекс ci); это про вес разбора,
    // а не про доказательство выдачи — оно решается anchor_content выше.
    let raw: Vec<&str> = nq.split_whitespace().collect();
    let has_content = raw.iter().any(|t| !is_fn(t));
    let mut processed: HashSet<String> = HashSet::new();
    for (ci, tok) in raw
        .iter()
        .copied()
        .filter(|t| !has_content || !is_fn(t))
        .enumerate()
    {
        let nchar = tok.chars().count();
        // 2-буквенные существительные — валидные термины (ax, ox);
        // стем/префикс для них не имеет смысла.
        // Дедупликация norm-токенов (починки 2026-12-18): term_alias
        // дописывает канонические слова в поток, и повторы («тревога …
        // тревога») перепрогоняли матчинг — лишние SQL и шум позиций.
        if nchar < 2 || seen.len() >= MAX_TERMS || !processed.insert(tok.to_string()) {
            continue;
        }
        let pos_w = if ci == 0 { 1.0 } else { 0.75 };
        let mut hit = false;
        let rows = st_exact.query_map([tok], |r| r.get::<_, i64>(0))?;
        for v in rows {
            hit = true;
            let v = v?;
            // Функциональное слово (is_fn) не бывает единственным
            // основанием выдачи, хоть оно и валидный термин словаря
            if anchor_content(tok) {
                content_anchor = true;
            }
            add_term_f(&mut seen, m, v, pos_w)?;
        }
        if hit {
            // Шаг 10.4: точное совпадение во второстепенной словоформе
            // не блокирует живой однокоренной термин (afflicted →
            // affliction). term_stem отсортирован prio ASC — первыми
            // идут термины с постингами, «мёртвые» (prio+100) — в конце.
            if nchar >= 3 {
                let cyr = tok.chars().any(|c| ('а'..='я').contains(&c) || c == 'ё');
                let stem = (if cyr { &st_ru } else { &st_en }).stem(tok);
                let rows = st_stem.query_map([stem.as_ref()], |r| r.get::<_, i64>(0))?;
                for v in rows.take(2) {
                    add_term_f(&mut seen, m, v?, 0.5 * pos_w)?;
                }
            }
            continue;
        }
        if nchar >= 3 {
            let cyr = tok.chars().any(|c| ('а'..='я').contains(&c) || c == 'ё');
            let stem = (if cyr { &st_ru } else { &st_en }).stem(tok);
            let rows = st_stem.query_map([stem.as_ref()], |r| r.get::<_, i64>(0))?;
            for v in rows {
                hit = true;
                let v = v?;
                if anchor_content(tok) {
                    content_anchor = true;
                }
                add_term_f(&mut seen, m, v, 0.6 * pos_w)?;
            }
            if hit {
                continue;
            }
            let rows = st_pref.query_map([format!("{tok}%")], |r| r.get::<_, i64>(0))?;
            for v in rows {
                add_term_f(&mut seen, m, v?, pos_w)?;
            }
        }
    }
    // шаблоны: префикс/суффикс + слот
    let mut tm = Vec::new();
    let mut st_tmpl = conn.prepare("SELECT vid, prefix, suffix FROM tmpl_match")?;
    let rows = st_tmpl.query_map([], |r| {
        Ok((
            r.get::<_, i64>(0)?,
            r.get::<_, String>(1)?,
            r.get::<_, String>(2)?,
        ))
    })?;
    for row in rows {
        let (vid, prefix, suffix) = row?;
        if !prefix.is_empty() && !nq.starts_with(&prefix) {
            continue;
        }
        if !suffix.is_empty() && !nq.ends_with(&suffix) {
            continue;
        }
        let slot = nq
            .strip_prefix(&prefix)
            .unwrap_or("")
            .strip_suffix(&suffix)
            .unwrap_or("")
            .trim();
        if !slot.is_empty()
            && let Ok(v) = st_exact.query_row([slot], |r| r.get::<_, i64>(0))
        {
            add_term(&mut seen, m, v)?;
        }
        tm.push(vid);
    }
    Ok(Matches {
        content_anchor,
        terms: seen.into_iter().collect(),
        tmpl: tm,
    })
}

/// Вектор запроса: SIF-взвешенное среднее векторов терминов, шаблонный
/// вектор — с весом по умолчанию.
fn query_vector(m: &Module, dim: usize, matches: &Matches) -> Option<Vec<f32>> {
    let conn = m.conn();
    let mut acc = vec![0.0f32; dim];
    let mut total = 0.0f32;
    let mut st = conn
        .prepare("SELECT blob FROM vec_term WHERE vid=?1")
        .ok()?;
    for (vid, w) in &matches.terms {
        let blob: Option<Vec<u8>> = st.query_row([vid], |r| r.get(0)).ok();
        let Some(v) = blob.and_then(|b| dequant(&b, dim)) else {
            continue;
        };
        for (a, x) in acc.iter_mut().zip(v.iter()) {
            *a += w * x;
        }
        total += w;
    }
    let mut stt = conn
        .prepare("SELECT blob FROM vec_tmpl WHERE vid=?1")
        .ok()?;
    for vid in &matches.tmpl {
        let blob: Option<Vec<u8>> = stt.query_row([vid], |r| r.get(0)).ok();
        let Some(v) = blob.and_then(|b| dequant(&b, dim)) else {
            continue;
        };
        for (a, x) in acc.iter_mut().zip(v.iter()) {
            *a += 150.0 * x; // вес шаблона по умолчанию
        }
        total += 150.0;
    }
    if total <= 0.0 {
        return None;
    }
    for a in &mut acc {
        *a /= total;
    }
    // L2-норма: взвешенное среднее терминов не единичной длины —
    // на многословных запросах ‖qv‖≈0.35–0.5 сжимал косинус в 2–3 раза
    // (cosine() считает оба вектора нормированными).
    let n2: f32 = acc.iter().map(|x| x * x).sum::<f32>().sqrt();
    if n2 > 0.0 {
        for a in &mut acc {
            *a /= n2;
        }
    }
    Some(acc)
}

/// Кандидаты и слияние сигналов: постинги A (термины + соседи C),
/// лексическая база FTS по исходному запросу, картотека T/X, реранк
/// D-косинусом. В legacy-индексе D — SIF-среднее vec_term; в harrier —
/// полнозапросный ONNX-вектор, поэтому финальный вес смещён в dense
/// (точные веса и их калибровка — в search_ranked и архив: strongs/GATE-B.md).
/// Полная версия fused_candidates: кроме кандидатов возвращает
/// (maxA, maxT, maxX, fts_content_hit) — сырые максимумы каналов до
/// нормировки, по ним абсолютная сила канала восстанавливается
/// (норм × max), и флаг «FTS нашёл вхождение содержательной лексемы
/// запроса» — свидетельство для порога пустой выдачи.
fn fused_candidates_full(
    idx: &Module,
    tm: Option<&Module>,
    matches: &Matches,
    query: &str,
    vno_of_eng: &HashMap<(i64, i64, i64), i64>,
) -> Result<(Vec<CandHit>, f32, f32, f32, bool)> {
    let conn = idx.conn();
    let vids: Vec<i64> = matches.terms.iter().map(|(v, _)| *v).collect();
    // A: сырое срабатывание постингов (термины + соседи C)
    let mut a_score: HashMap<i64, f32> = HashMap::new();
    // соседи C: блоб expand_sem (хранится топ-12 на термин)
    let mut st_nb = conn.prepare("SELECT blob FROM expand_sem WHERE term_vid=?1")?;
    let mut neighbors: Vec<(i64, f32)> = Vec::new();
    let own: HashSet<i64> = vids.iter().copied().collect();
    for (vid, sif) in &matches.terms {
        let blob: Option<Vec<u8>> = st_nb.query_row([vid], |r| r.get(0)).ok();
        if let Some(b) = blob {
            for (nv, w8) in decode_pairs(&b) {
                if !own.contains(&nv) {
                    neighbors.push((nv, f32::from(w8 as u8) * sif / 255.0));
                }
            }
        }
    }
    // постинги A терминов и соседей: блоб post_sem (топ-20 на термин)
    let mut st_post = conn.prepare("SELECT blob FROM post_sem WHERE term_vid=?1")?;
    for (vid, sif) in matches
        .terms
        .iter()
        .map(|(v, w)| (*v, *w))
        .chain(neighbors.iter().copied())
    {
        let blob: Option<Vec<u8>> = st_post.query_row([vid], |r| r.get(0)).ok();
        if let Some(b) = blob {
            add_postings(&mut a_score, &b, sif);
        }
    }
    let a_max = a_score.values().copied().fold(0.0f32, f32::max);
    // картотека: post_topic (сущности/домены/глоссы) — главный канал;
    // post_xref (1-hop перекрёстные ссылки) — отдельный слабый канал с
    // собственной нормировкой: раньше оба сливались в один аккумулятор и
    // шумные 1-hop ссылки размывали прямые попадания (шаг 5.4).
    // Только свои термины, соседи C дают шум (каталог — фактология).
    let mut topic_score: HashMap<i64, f32> = HashMap::new();
    let mut xref_score: HashMap<i64, f32> = HashMap::new();
    let mut st_topic = conn.prepare("SELECT blob FROM post_topic WHERE term_vid=?1")?;
    let mut st_xref = conn
        .prepare("SELECT blob FROM post_xref WHERE term_vid=?1")
        .ok();
    for (vid, sif) in &matches.terms {
        let blob: Option<Vec<u8>> = st_topic.query_row([vid], |r| r.get(0)).ok();
        if let Some(b) = blob {
            add_postings(&mut topic_score, &b, *sif);
        }
        if let Some(st) = st_xref.as_mut() {
            let xb: Option<Vec<u8>> = st.query_row([vid], |r| r.get(0)).ok();
            if let Some(b) = xb {
                add_postings(&mut xref_score, &b, *sif);
            }
        }
    }
    // топ-3 семантических соседа (expand_sem) подтягивают post_topic
    // слабо (×0.3): «lamb» помогает «sheep», но не заливает каталог (6.4)
    neighbors.sort_by(|a, b| b.1.total_cmp(&a.1));
    for (nv, nw) in neighbors.iter().take(3) {
        let blob: Option<Vec<u8>> = st_topic.query_row([nv], |r| r.get(0)).ok();
        if let Some(b) = blob {
            add_postings(&mut topic_score, &b, *nw * 0.3);
        }
    }
    let t_max = topic_score.values().copied().fold(0.0f32, f32::max);
    let x_max = xref_score.values().copied().fold(0.0f32, f32::max);
    // FTS: лексический канал с OR-семантикой — полный запрос первым
    // (фразовая точность), затем каждый токен отдельно; слияние RRF.
    // AND по всем словам опустошает выдачу на многословных темах.
    let mut fts_rr: HashMap<i64, f32> = HashMap::new();
    let mut fts_content_hit = false;
    if let Some(t) = tm {
        // Внешний .idx-кэш (конвенция module_search: '<модуль>.idx') —
        // у переводов нет встроенного fts; без_cache даёт
        // «no such table: fts» и канал молча пустеет. Неоткрывшийся кэш —
        // пустой FTS-канал, а НЕ пустой ответ (раньше return убивал и A).
        let cache = t.path().with_extension("idx");
        if let Ok(sidx) = SearchIndex::open(&cache, t) {
            let target = t.meta().versification.clone();
            if let (Some(from), Some(eng)) = (
                studybible_core::Versification::builtin(&target),
                studybible_core::Versification::builtin("eng"),
            ) {
                let cat = BookCatalog::builtin();
                let nq_loc = norm(query);
                // FTS-подзапросы по функциональным словам («the», «не»,
                // «что») заливали выдачу союзным шумом — фильтруем is_fn
                // с тем же fallback, что в match_terms: запрос целиком из
                // функциональных слов использует исходные токены. Фраза
                // целиком (первый запрос) не фильтруется.
                let raw_words: Vec<String> =
                    nq_loc.split_whitespace().map(str::to_string).collect();
                let has_content_words = raw_words.iter().any(|w| !is_fn(w));
                let mut words: Vec<String> = raw_words
                    .into_iter()
                    .filter(|w| !has_content_words || !is_fn(w))
                    .collect();
                words.truncate(6);
                // Третий элемент — «содержательная лексема»: подзапрос
                // порождён НЕ функциональным словом (is_fn — расширенный
                // набор, ревью P2a круг 2: «you»/«we»/«he» не в STOP, но
                // так же пусты топически). Иначе «you qwfp zxcvbnm»
                // получает FTS-свидетельство по местоимению и проходит
                // порог пустой выдачи. Если содержательного слова нет,
                // свидетельством может стать только метатекстовая рамка
                // («слова»/«words» как тема), но не общее функциональное слово.
                let content_tok = |w: &str| {
                    (!is_fn(w) || (!has_content_words && BOILERPLATE.contains(&w)))
                        && w.chars().count() >= 2
                };
                let phrase_content = words.iter().any(|w| content_tok(w));
                let mut queries: Vec<(String, f32, bool)> =
                    vec![(query.to_string(), 1.0, phrase_content)];
                for w in &words {
                    let cw = content_tok(w);
                    queries.push((w.clone(), 0.8, cw));
                    // префиксный вариант слова — дешёвая морфология для OOV
                    // («aliens» → «alien*»); FTS5 умеет «w*» без надбавки веса.
                    if w.chars().count() >= 4 {
                        queries.push((format!("{w}*"), 0.5, cw));
                    }
                }
                for (fq, wq, content) in &queries {
                    let Ok(hits) = sidx.search(fq, 150) else {
                        continue;
                    };
                    if *content && !hits.is_empty() {
                        fts_content_hit = true;
                    }
                    for (rank, h) in hits.iter().enumerate() {
                        let Some(code) = BookCode::new(&h.book.to_string()) else {
                            continue;
                        };
                        let key = studybible_core::VerseKey::new(code, h.chapter, h.verse);
                        // перевод → org → eng
                        let mut vno = None;
                        for org in from.to_org(key) {
                            for k in eng.from_org(org) {
                                let b2 = cat.by_code(k.book).and_then(|b| b.order_list);
                                if let Some(b2) = b2
                                    && let Some(v) = vno_of_eng.get(&(
                                        i64::from(b2),
                                        i64::from(k.chapter),
                                        i64::from(k.verse),
                                    ))
                                {
                                    vno = Some(*v);
                                    break;
                                }
                            }
                            if vno.is_some() {
                                break;
                            }
                        }
                        if let Some(vno) = vno {
                            let rr = fts_rr.entry(vno).or_insert(0.0);
                            *rr += wq / (60.0 + rank as f32);
                        }
                    }
                }
            }
        }
    }
    // слияние: D + A_норм + FTS(=RRF·60) + картотека + xref → в ranked:
    // (vno, a, f, t, x); финальный вес — в search_ranked (калибруется).
    let mut pool: HashMap<i64, (f32, f32, f32, f32)> = HashMap::new();
    for (vno, a) in a_score {
        pool.entry(vno).or_insert((0.0, 0.0, 0.0, 0.0)).0 = a / a_max.max(1e-9);
    }
    for (vno, rr) in fts_rr {
        pool.entry(vno).or_insert((0.0, 0.0, 0.0, 0.0)).1 = (rr * 60.0).min(1.0);
    }
    for (vno, t) in topic_score {
        pool.entry(vno).or_insert((0.0, 0.0, 0.0, 0.0)).2 = t / t_max.max(1e-9);
    }
    for (vno, x) in xref_score {
        pool.entry(vno).or_insert((0.0, 0.0, 0.0, 0.0)).3 = x / x_max.max(1e-9);
    }
    let mut ranked: Vec<CandHit> = pool
        .into_iter()
        .map(|(v, (a, f, t, x))| (v, a, f, t, x))
        .collect();
    ranked.sort_by(|x, y| {
        (y.1 * 0.25 + y.2 * 0.25 + y.3 * 0.2 + y.4 * 0.05)
            .total_cmp(&(x.1 * 0.25 + x.2 * 0.25 + x.3 * 0.2 + x.4 * 0.05))
    });
    ranked.truncate(MAX_CANDIDATES);
    Ok((ranked, a_max, t_max, x_max, fts_content_hit))
}

/// Семантический поиск «стихи о X»: топ-K под открытый перевод.
/// Модуль semantic-vec не найден — пустой ответ (функция самодостаточна).
pub async fn semantic_search(
    module_path: String,
    query: String,
    limit: i64,
) -> Result<Vec<SearchHitInfo>> {
    let mp = Path::new(&module_path);
    let lim = usize::try_from(limit.clamp(1, 500)).unwrap_or(50);
    let Some(arc) = (|| {
        let p = find_aux_module(mp, IDX_SUBDIR, IDX_NAME)?;
        let m = open_cached(&p).ok()?;
        if lock_module(&m).is_err() {
            return None;
        }
        Some(m)
    })() else {
        return Ok(vec![]);
    };
    let idx = lock_module(&arc)?;
    let t_arc = open_cached(mp).ok();
    let tm = t_arc.as_ref().and_then(|t| lock_module(t).ok());
    let scored = search_ranked(&idx, tm.as_deref(), &query)?;
    // координаты перевода + сниппеты
    let conn = idx.conn();
    let codes: HashMap<i64, String> = conn
        .prepare("SELECT book_id, code FROM books")?
        .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))?
        .collect::<std::result::Result<Vec<_>, _>>()?
        .into_iter()
        .collect();
    let target_vrs = tm
        .as_ref()
        .map(|t| t.meta().versification.clone())
        .unwrap_or_else(|| "eng".to_string());
    let mut out = Vec::with_capacity(lim);
    for (_score, _vno, bid, ch, vs) in scored.into_iter().take(lim) {
        let code = codes.get(&bid).cloned().unwrap_or_default();
        let (tch, tvs, snippet) = match BookCode::new(&code) {
            Some(bc) => match tm.as_deref() {
                Some(t) => {
                    translated_verse(t, &target_vrs, bc, ch, vs).unwrap_or((ch, vs, String::new()))
                }
                None => (ch, vs, String::new()),
            },
            None => (ch, vs, String::new()),
        };
        out.push(SearchHitInfo {
            book: code,
            chapter: tch,
            verse: tvs,
            snippet,
        });
    }
    Ok(out)
}

/// `(score, verse_no, book_id, глава, стих)` — строка выдачи до
/// сниппетов.
pub(crate) type RankedHit = (f32, i64, i64, i64, i64);
/// Кандидат из fused_candidates: (vno, a_norm, fts, topic, xref).
type CandHit = (i64, f32, f32, f32, f32);

/// Полный путь до реранка без сниппетов: `RankedHit` по убыванию
/// score. Общий код API и eval-теста.
#[doc(hidden)]
pub fn search_ranked(idx: &Module, tm: Option<&Module>, query: &str) -> Result<Vec<RankedHit>> {
    let nq = norm(query);
    if nq.is_empty() {
        return Ok(vec![]);
    }
    // Шаг 12: топический тезаурус term_alias — слово запроса →
    // канонические слова словаря дописываются в конец потока. Термины
    // по ним идут через все каналы (A/T/X/F/D); FTS получает ту же
    // расширенную строку. В старых модулях таблицы нет — prepare
    // неуспешен, расширение пропускается.
    let nq = {
        // Починки 2026-12-18, дефект 1: точный lookup алиаса промахивался
        // на падежных формах («тревоге»↛«тревога», «деньгах»↛«деньги» —
        // 17/35 RU-запросов Гейта B). Fallback по стему токена: заранее
        // стеммы ключей term_alias тем же snowball-стеммером, что
        // term_stem; по стему запросного токена находим ключ(и) и
        // применяем их расширение. Только кириллические токены ≥4 букв:
        // в русском падежная вариативность — норма, а в английском
        // стем-fallback не нужен (ключи — канонические формы) и вредит
        // (сноуболл-обрезки вроде «anxieti» расширяли бы мусор).
        // Дедупликация: повторы токенов (в т.ч. после дописывания
        // канонических слов) вычёркиваются, бюджет MAX_TERMS не тратится.
        let mut toks: Vec<String> = Vec::new();
        if let Ok(mut st_alias) = idx.conn().prepare("SELECT norm, terms FROM term_alias") {
            let rows: Vec<(String, String)> = st_alias
                .query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?)))
                .map(|it| it.flatten().collect())
                .unwrap_or_default();
            let mut alias_exact: HashMap<&str, &str> = HashMap::new();
            let mut alias_stem: HashMap<String, Vec<&str>> = HashMap::new();
            let st_en_a = Stemmer::create(Algorithm::English);
            let st_ru_a = Stemmer::create(Algorithm::Russian);
            for (k, t) in &rows {
                alias_exact.insert(k.as_str(), t.as_str());
                let cyr = k.chars().any(|c| ('а'..='я').contains(&c) || c == 'ё');
                let stem = (if cyr { &st_ru_a } else { &st_en_a }).stem(k);
                let keys = alias_stem.entry(stem.to_string()).or_default();
                if !keys.contains(&k.as_str()) && keys.len() < 2 {
                    keys.push(k.as_str());
                }
            }
            let mut out_norms: HashSet<String> = HashSet::new();
            // Раунд 2 разбора запросов (контрфактический замер probe4–9,
            // ERROR-ANALYSIS-2026-12-18): функциональные и рамочные токены
            // не запускают alias-экспансию. Иначе «места» по стем-коллизии
            // находило «месть» и заполняло бюджет vengeance/revenge/avenge,
            // хотя само слово уже отфильтровано BOILERPLATE. Сам токен
            // остаётся в потоке — запрос из одного такого слова не пустеет.
            for tok in nq.split_whitespace() {
                if out_norms.insert(tok.to_string()) {
                    toks.push(tok.to_string());
                }
                if is_fn(tok) {
                    continue;
                }
                let mut keys: Vec<&str> = Vec::new();
                if alias_exact.contains_key(tok) {
                    keys.push(tok);
                } else {
                    let cyr = tok.chars().any(|c| ('а'..='я').contains(&c) || c == 'ё');
                    if cyr && tok.chars().count() >= 4 {
                        let stem = st_ru_a.stem(tok);
                        if let Some(ks) = alias_stem.get(stem.as_ref()) {
                            keys.extend(ks.iter().copied());
                        }
                    }
                }
                for k in keys {
                    if let Some(t) = alias_exact.get(k) {
                        for w in t.split_whitespace() {
                            if out_norms.insert(w.to_string()) {
                                toks.push(w.to_string());
                            }
                        }
                    }
                }
            }
        } else {
            toks.extend(nq.split_whitespace().map(str::to_string));
        }
        toks.join(" ")
    };
    let dim: usize = idx
        .conn()
        .query_row("SELECT value FROM meta WHERE key='semantic_dim'", [], |r| {
            r.get::<_, String>(0)
        })
        .ok()
        .and_then(|s| s.parse().ok())
        .unwrap_or(256);
    let matches = match_terms(idx, &nq)?;
    // harrier-270m ONNX — полнозапросный dense-вектор. Он заменяет
    // legacy SIF-среднее vec_term, когда индекс и внешняя модель уже
    // перешли на dim=640; без файлов модели поведение прежнее.
    let harrier_qv = harrier_query_vector(idx, query, dim);
    // OOV-запрос (ни одного термина) — НЕ выход: лексический канал
    // и картотека всё равно дают кандидатов; D-реранк просто выключается.
    let qv = harrier_qv
        .clone()
        .or_else(|| query_vector(idx, dim, &matches));
    let dense = harrier_qv
        .as_ref()
        .map(|qv| dense_scan(idx, qv))
        .unwrap_or_default();
    // off_verse → карта eng-координат в verse_no (31 тыс. коротких строк)
    let mut vno_of_eng: HashMap<(i64, i64, i64), i64> = HashMap::with_capacity(32_000);
    let mut st_off = idx
        .conn()
        .prepare("SELECT verse_no, book_id, chapter, verse FROM off_verse")?;
    let rows = st_off.query_map([], |r| {
        Ok((
            r.get::<_, i64>(0)?,
            r.get::<_, i64>(1)?,
            r.get::<_, i64>(2)?,
            r.get::<_, i64>(3)?,
        ))
    })?;
    for v in rows {
        let (vno, bid, ch, vs) = v?;
        vno_of_eng.insert((bid, ch, vs), vno);
    }
    let (mut cands, _, _, _, fts_content_hit) =
        fused_candidates_full(idx, tm, &matches, &nq, &vno_of_eng)?;
    if !dense.is_empty() {
        let mut have: HashSet<i64> = cands.iter().map(|c| c.0).collect();
        for (vno, _) in dense.iter().take(DENSE_UNION) {
            if have.insert(*vno) {
                cands.push((*vno, 0.0, 0.0, 0.0, 0.0));
            }
        }
    }
    // Порог пустой выдачи (дефект живого прогона 2026-12-11, «Найдено:
    // 50» на бессмыслице). Fused-скор порогом служить не может: каналы
    // A/T/X нормируются по максимуму САМОГО запроса (топ-1 мусорного
    // «zzzqqq nonsensical blargh» = 0.63 против 0.68 у «прощение грехов»),
    // а единственный абсолютный канал — D-косинус — у валидных запросов
    // уходит ниже нуля (eval «переход через Красное море»: −0.03).
    // Честный сигнал — СЛОВАРНЫЙ ЯКОРЬ: есть ли в запросе термин,
    // совпавший ТОЧНО по форме (не префикс-угадайка) или по СТЕМУ.
    // Замеры (cargo test score_threshold_probe): валидные запросы
    // имеют якорь в 100% случаев — 40/40 eval-запросов, все короткие
    // темы («завет», «wisdom», «мир», «sabbath» — однословные формы
    // записаны в term_norm); мусорные запросы якоря не имеют никогда.
    // Якорь двух уровней (ревью P1): точная форма (exact) ИЛИ стем
    // (stemmed) — без стем-уровня живые русские словоформы («молимся»,
    // «смиряться», «тревожусь» — 675/346/401 кандидатов на dev)
    // отсекались, когда активный перевод английский: FTS-оговорка
    // языко-зависима и русское слово в английском тексте не находится
    // НИКОГДА. Trade-off стем-уровня: мусорный токен, чей стем случайно
    // совпал со стемом термина, тоже пройдёт — цена принята, потому что
    // альтернатива (языко-зависимый порог) отсекает целый класс
    // валидных запросов; стем-стем коллизия требует совпадения корня,
    // что для шума маловероятно.
    // «nonsensical» — пограничный случай: это ТОЧНАЯ форма словаря
    // (term_norm vid 51526, «Nonsense» — реальная тема картотеки
    // Nave), поэтому «zzzqqq nonsensical blargh» выдачу даёт — и это
    // правильно: стихи про немудрость/глупость релевантны теме, а
    // мусорные токены просто не матчатся (как в веб-поиске). Честного
    // сигнала отличить такой мусор от валидного запроса нет — любой
    // порог по силе свидетельства скрыл бы и настоящую тему.
    // Консервативная FTS-оговорка: запрос без якоря всё равно проходит,
    // если FTS перевода нашёл вхождение СОДЕРЖАТЕЛЬНОЙ лексемы.
    // Ревью P2a круг 2: утечка шла по ДВУМ каналам — FTS по функциональному
    // слову И точный якорь по нему же («you»/«he»/«the» — валидные записи
    // term_norm с post_topic n=120: «you» vid 3736, «he» 8861, «the»
    // 13923). Поэтому оба канала засчитывают только содержательные лексемы
    // (is_fn), а извлечение терминов функциональные слова не теряет.
    if !matches.content_anchor && matches.tmpl.is_empty() && !fts_content_hit {
        return Ok(vec![]);
    }
    // D-косинус + слияние: 0.4·D + 0.2·A_норм + 0.4·FTS (лексика — сильнейший канал против золота Nave, семантика — против парафраз)
    let conn = idx.conn();
    let mut st =
        conn.prepare("SELECT book_id, chapter, verse, blob FROM vec_verse WHERE vid=?1")?;
    let mut scored: Vec<(f32, i64, i64, i64, i64)> = Vec::with_capacity(cands.len());
    for (vno, a, f, t, x) in cands {
        let row: Option<(i64, i64, i64, Vec<u8>)> = st
            .query_row([vno], |r| {
                Ok((
                    r.get::<_, i64>(0)?,
                    r.get::<_, i64>(1)?,
                    r.get::<_, i64>(2)?,
                    r.get::<_, Vec<u8>>(3)?,
                ))
            })
            .ok();
        let Some((bid, ch, vs, blob)) = row else {
            continue;
        };
        let Some(v) = dequant(&blob, dim) else {
            continue;
        };
        // qv=None (OOV): D-канал выключен, константное слагаемое порядок
        // не меняет — кандидаты ранжируются по A+FTS+T.
        let d = qv.as_ref().map(|q| cosine(q, &v)).unwrap_or(0.0);
        // 0.25·D + 0.15·A + 0.30·FTS + 0.25·T(картотека) + 0.05·X(1-hop xrefs);
        // веса — калибровка на 70%-сплите (шаг 9), финал проверяется на 30%.
        // 0.15·D + 0.10·A + 0.25·FTS + 0.45·T(картотека) + 0.05·X(1-hop xrefs);
        // калибровка на tune-сплите (шаг 10): картотека (темы/домены/
        // словари) покрывает больше золота, чем любой другой канал.
        // 0.20·D + 0.10·A + 0.20·FTS + 0.45·T + 0.05·X — кампания +0.01:
        // с alias/uc-покрытием T-канала эмбеддинговый D вытесняет часть
        // FTS-веса (torrey-hold +0.002 относительно 0.15/0.25).
        // Query routing по типу запроса (1–2 слова → T, ≥4 слов → D)
        // замерен на Гейте B 2026-12-18 как ОТРИЦАТЕЛЬНЫЙ результат
        // (nDCG@10 0.150→0.146, Nave r50 0.590→0.587) и откачан —
        // веса остаются фиксированными, см. архив: strongs/GATE-B.md.
        let fused = if harrier_qv.is_some() {
            // dense-first состав harrier: полнозапросный косинус — основной
            // сигнал, лексика/картотека остаются опорой для имён и тем.
            0.95 * (d * 0.5 + 0.5) + 0.01 * a + 0.015 * f + 0.02 * t + 0.005 * x
        } else {
            0.20 * (d * 0.5 + 0.5) + 0.10 * a + 0.20 * f + 0.45 * t + 0.05 * x
        };
        scored.push((fused, vno, bid, ch, vs));
    }
    // Кластерное сглаживание перикоп (шаг 9): золото идёт блоками —
    // 63% золотых стихов имеют золотого соседа в ±3. Если в окне ±3
    // той же главы уже есть ≥2 кандидата из топ-150, промежуточные
    // стихи получают +0.04. Одиночные хиты не сглаживаются.
    // Сортировка ДО взятия top150: eval (step05_eval.py) берёт топ-150 из
    // уже отсортированного пула, рантайм брал из произвольного порядка —
    // сглаживание промахивалось. Финальная пересортировка после бонуса
    // остаётся ниже.
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));
    {
        let top150: HashSet<i64> = scored.iter().take(150).map(|s| s.1).collect();
        let ch_of: HashMap<i64, (i64, i64)> = scored.iter().map(|s| (s.1, (s.2, s.3))).collect();
        for s in scored.iter_mut() {
            let (bid, ch) = ch_of[&s.1];
            let mut nbr = 0usize;
            for dv in 1..=3i64 {
                for cand in [s.1 - dv, s.1 + dv] {
                    if top150.contains(&cand) && ch_of.get(&cand) == Some(&(bid, ch)) {
                        nbr += 1;
                    }
                }
            }
            if nbr >= 2 && harrier_qv.is_none() {
                s.0 += 0.04;
            }
        }
    }
    scored.sort_by(|a, b| b.0.total_cmp(&a.0));
    Ok(scored)
}

/// Регрессионные фикстуры WP3: целостность артефакта и каналов.
/// ВНИМАНИЕ: без STUDYBIBLE_DATA каждый тест ЗЕЛЁНЫЙ ВХОЛОСТУЮ — он
/// печатает WARNING в stderr и возвращается, ничего не проверив. Полный
/// прогон (ревью 2026-12-15, круг 2): данные лежат в
/// /home/ged300/StudyBible-data (НЕ StudyBible/StudyBible-data — там
/// нет semantic-vec.sb), запуск:
///   STUDYBIBLE_DATA=/home/ged300/StudyBible-data cargo test --release semantic
#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;

    fn open_idx() -> Option<std::sync::Arc<std::sync::Mutex<Module>>> {
        let data = std::env::var_os("STUDYBIBLE_DATA")
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                Path::new(&std::env!("CARGO_MANIFEST_DIR"))
                    .ancestors()
                    .nth(4)
                    .unwrap()
                    .join("StudyBible-data")
            });
        let p = data
            .join("work")
            .join("strongs")
            .join("semantic")
            .join("semantic-vec.sb");
        let found = p.exists();
        if !found {
            eprintln!(
                "!!! WARNING: semantic-vec.sb НЕ НАЙДЕН ({}) — тест пройдёт ЗЕЛЁНЫМ ВХОЛОСТУЮ. \
                 Запускайте: STUDYBIBLE_DATA=/home/ged300/StudyBible-data cargo test ...",
                p.display()
            );
        }
        found.then(|| open_cached(&p).ok()).flatten()
    }

    /// 1-based vid: term_norm('aaron') → vec_term.term начинается с 'Aaron',
    /// а не со слова следующей карточки (вне-на-один баг v0.1).
    #[test]
    fn vid_alignment() {
        let Some(arc) = open_idx() else {
            eprintln!("SKIPPED (вхолостую!): нет модуля — см. WARNING выше");
            return;
        };
        let m = lock_module(&arc).expect("lock");
        let vid: i64 = m
            .conn()
            .query_row("SELECT vid FROM term_norm WHERE norm='aaron'", [], |r| {
                r.get(0)
            })
            .expect("aaron vid");
        let term: String = m
            .conn()
            .query_row("SELECT term FROM vec_term WHERE vid=?1", [vid], |r| {
                r.get(0)
            })
            .expect("aaron term");
        assert!(
            term.to_lowercase().starts_with("aaron"),
            "vid {vid} → '{term}' (ожидался Aaron*) — съехавшая нумерация"
        );
    }

    /// Дым-проверка тематических запросов против реального индекса:
    /// печатает топ-5 (score, книга, глава, стих) для каждого запроса
    /// и требует непустую выдачу на большинстве. Прогон:
    /// `cargo test -p studybible_flutter_bridge semantic_probe -- --nocapture`.
    #[test]
    fn semantic_probe() {
        let Some(arc) = open_idx() else {
            eprintln!("SKIPPED (вхолостую!): нет модуля — см. WARNING выше");
            return;
        };
        let idx = lock_module(&arc).expect("lock");
        let conn = idx.conn();
        let codes: HashMap<i64, String> = conn
            .prepare("SELECT book_id, code FROM books")
            .unwrap()
            .query_map([], |r| Ok((r.get(0)?, r.get(1)?)))
            .unwrap()
            .collect::<std::result::Result<Vec<_>, _>>()
            .unwrap()
            .into_iter()
            .collect();
        let queries = [
            "anxiety over tomorrow",
            "verses about forgiveness",
            "anger during a disagreement",
            "comfort after death in the family",
            "loyal friend",
            "wise man built his house on the rock",
            "гнев",
            "прощение",
        ];
        let mut nonempty = 0usize;
        for q in queries {
            let hits = search_ranked(&idx, None, q).expect("rank");
            println!("== {q} — {} hits", hits.len());
            for (score, _vno, bid, ch, vs) in hits.iter().take(5) {
                let code = codes.get(bid).cloned().unwrap_or_default();
                println!("   {score:.3}  {code} {ch}:{vs}");
            }
            if !hits.is_empty() {
                nonempty += 1;
            }
        }
        assert!(nonempty >= 6, "тематическая выдача пуста почти везде");
    }

    /// Проверка боевого пути приложения: модуль ищется от пути
    /// перевода в `modules/` (`find_aux_module`), открывается именно
    /// `.sbz` (сжатый), реранк идёт с переводной координатной
    /// привязкой engbsb. Прогон:
    /// `cargo test -p studybible_flutter_bridge semantic_runtime_path -- --nocapture`.
    #[test]
    fn semantic_runtime_path() {
        let data = std::env::var_os("STUDYBIBLE_DATA")
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                Path::new(&std::env!("CARGO_MANIFEST_DIR"))
                    .ancestors()
                    .nth(4)
                    .unwrap()
                    .join("StudyBible-data")
            });
        let translation = data.join("modules").join("engbsb.sbz");
        if !translation.exists() {
            eprintln!(
                "SKIPPED (вхолостую!): нет engbsb.sbz — задайте STUDYBIBLE_DATA=/home/ged300/StudyBible-data"
            );
            return;
        }
        let idx_path = find_aux_module(&translation, IDX_SUBDIR, IDX_NAME)
            .expect("semantic-vec не найден от пути перевода");
        println!("idx: {}", idx_path.display());
        assert!(
            idx_path.extension().is_some_and(|e| e == "sbz"),
            "боевой путь должен поднимать .sbz из modules/"
        );
        let arc = open_cached(&idx_path).expect("open idx sbz");
        let idx = lock_module(&arc).expect("lock idx");
        let t_arc = open_cached(&translation).expect("open translation");
        let tm = lock_module(&t_arc).expect("lock translation");
        for q in ["anxiety over tomorrow", "прощение", "loyal friend"] {
            let hits = search_ranked(&idx, Some(&tm), q).expect("rank");
            println!("== {q} — {} hits (с переводом)", hits.len());
            for (score, _vno, bid, ch, vs) in hits.iter().take(3) {
                println!("   {score:.3}  book#{bid} {ch}:{vs}");
            }
            assert!(!hits.is_empty(), "пустая выдача на '{q}'");
        }
    }
    /// Перевод для боевых прогонов (engbsb, как в semantic_runtime_path).
    fn open_translation() -> Option<std::sync::Arc<std::sync::Mutex<Module>>> {
        let data = std::env::var_os("STUDYBIBLE_DATA")
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                Path::new(&std::env!("CARGO_MANIFEST_DIR"))
                    .ancestors()
                    .nth(4)
                    .unwrap()
                    .join("StudyBible-data")
            });
        let p = data.join("modules").join("engbsb.sbz");
        p.exists().then(|| open_cached(&p).ok()).flatten()
    }

    /// Регрессия порога пустой выдачи (комментарий с числами — у самого
    /// порога в search_ranked). Кейсы подобраны так, чтобы ПАДАТЬ на
    /// dev и на первой версии порога: «the qwfp zxcvbnm» на dev непуст
    /// (150 кандидатов по FTS союза «the», замер ревью), на пороге v1
    /// проходил по той же FTS-оговорке без различения стоп-слов;
    /// «молимся»/«смиряться»/«тревожусь» на пороге v1 пустели при
    /// английском активном переводе (675/346/401 → 0, замер ревью P1).
    /// `cargo test -p studybible_flutter_bridge empty_state_anchor -- --nocapture`.
    #[test]
    fn empty_state_anchor() {
        let Some(arc) = open_idx() else {
            eprintln!("SKIPPED: нет модуля");
            return;
        };
        let idx = lock_module(&arc).expect("lock");
        let tm_arc = open_translation();
        let tm_guard = tm_arc.as_ref().map(|a| lock_module(a).expect("lock tm"));
        let tm = tm_guard.as_deref();
        // без якоря и без содержательного FTS — пусто. Прогон и с
        // переводом (боевой путь, FTS-канал живой), и без.
        for q in [
            "qwfp zxcvbnm",
            "фывапро лджэуыв олврп",
            "zzzqqq blargh",
            // стоп-слово + мусор: FTS-попадание «the» не свидетельство
            "the qwfp zxcvbnm",
            // функциональное слово вне STOP + мусор (ревью P2a круг 2):
            // «you»/«we» — валидные записи term_norm с постингами, утечка
            // шла и по FTS, и по точному якорю — закрыты оба канала
            "you qwfp zxcvbnm",
            "we zzzqqq",
            // одиночное общее функциональное слово fallback'ом не становится:
            // в отличие от метатекстового «words», артикль/местоимение не тема
            "the",
            "you",
        ] {
            let hits = search_ranked(&idx, tm, q).expect("rank");
            assert!(hits.is_empty(), "«{q}» не должно давать выдачу");
        }
        // с якорем — выдача есть: валидные короткие темы и живые
        // словоформы (стем-якорь, языко-независимый)
        for q in [
            "гнев",
            "молитва",
            "завет",
            "wisdom",
            "sabbath",
            "прощение грехов",
            "молимся",
            "смиряться",
            "тревожусь",
            // валидные eval-темы с функциональными словами в составе —
            // не должны пустеть после ужесточения свидетельства
            "anxiety over tomorrow",
            "comfort after death in the family",
            "о чём не стоит тревожиться",
            "loyal friend",
            "pride and humility",
            // раунд 2, краевой случай рамки: без другого контента
            // «слова»/«words» — тема речи; с контентом «вере» рамка
            // отсекается, но выдача сохраняется за счёт содержательного слова
            "слова",
            "words",
            "слова о вере",
        ] {
            let hits = search_ranked(&idx, tm, q).expect("rank");
            assert!(!hits.is_empty(), "«{q}» потеряло выдачу");
        }
    }

    /// A/B-замер словоформ для отчёта: печатает размер выдачи с
    /// переводом engbsb (боевой путь). Числа dev — у ревьюера
    /// (675/346/401 кандидатов), здесь фиксируются числа ветки.
    /// `cargo test -p studybible_flutter_bridge wordform_anchor_probe -- --nocapture`.
    #[test]
    fn wordform_anchor_probe() {
        let Some(arc) = open_idx() else {
            eprintln!("SKIPPED: нет модуля");
            return;
        };
        let idx = lock_module(&arc).expect("lock");
        let tm_arc = open_translation();
        let tm_guard = tm_arc.as_ref().map(|a| lock_module(a).expect("lock tm"));
        let tm = tm_guard.as_deref();
        for q in [
            "молимся",
            "смиряться",
            "тревожусь",
            "прощение грехов",
            "the qwfp zxcvbnm",
            "you qwfp zxcvbnm",
            "we zzzqqq",
            "zzzqqq blargh",
        ] {
            let hits = search_ranked(&idx, tm, q).expect("rank");
            let top = hits.first().map(|h| h.0).unwrap_or(0.0);
            println!("PROBE\t{q}\thits={}\ttop={top:.3}", hits.len());
        }
    }

    /// Ревью harrier-int8, находка 6: ONNX-путь harrier покрыт тестом,
    /// который реально выполняется там, где лежит harrier-индекс. Skip
    /// легитимен только для legacy-индекса (dim != 640); harrier-индекс
    /// без ассетов модели — это сломанное окружение и FAIL, а не skip.
    /// `cargo test -p studybible_flutter_bridge harrier_onnx_path -- --nocapture`.
    /// harrier-индекс для ONNX-теста: production semantic-vec.sb может быть
    /// ещё legacy (dim=256) до замены владельцем, поэтому сначала env-override
    /// SEMANTIC_VEC, затем пересобранный semantic-vec-harrier-full.sb.
    fn open_harrier_idx() -> Option<std::sync::Arc<std::sync::Mutex<Module>>> {
        if let Some(p) = std::env::var_os("SEMANTIC_VEC").map(PathBuf::from) {
            return p.exists().then(|| open_cached(&p).ok()).flatten();
        }
        let data = std::env::var_os("STUDYBIBLE_DATA")
            .map(PathBuf::from)
            .unwrap_or_else(|| {
                Path::new(&std::env!("CARGO_MANIFEST_DIR"))
                    .ancestors()
                    .nth(4)
                    .unwrap()
                    .join("StudyBible-data")
            });
        for name in ["semantic-vec-harrier-full.sb", "semantic-vec.sb"] {
            let p = data.join("work/strongs/semantic").join(name);
            if p.exists() {
                return open_cached(&p).ok();
            }
        }
        None
    }

    #[test]
    fn harrier_onnx_path() {
        let Some(arc) = open_harrier_idx() else {
            eprintln!("SKIPPED: нет модуля");
            return;
        };
        let idx = lock_module(&arc).expect("lock");
        let blob_len = idx
            .conn()
            .query_row("SELECT length(blob) FROM vec_verse LIMIT 1", [], |r| {
                r.get::<_, i64>(0)
            })
            .unwrap_or(0) as usize;
        let dim = blob_len.saturating_sub(4);
        if dim != HARRIER_DIM {
            eprintln!("SKIPPED: индекс не harrier (dim={dim})");
            return;
        }
        // fallback-ветка по dim: заведомо не-harrier размерность — тихий None
        assert!(harrier_query_vector(&idx, "faith", 256).is_none());
        let dir = harrier_asset_dir(&idx)
            .expect("harrier-индекс (dim=640) без ассетов model_quantized.onnx/tokenizer.json — окружение сломано, это FAIL, а не skip");
        println!("harrier assets: {}", dir.display());
        let qv = harrier_query_vector(&idx, "faith and doubt", dim)
            .expect("harrier_query_vector обязан вернуть вектор при живых ассетах");
        assert_eq!(qv.len(), HARRIER_DIM);
        let norm: f32 = qv.iter().map(|x| x * x).sum::<f32>().sqrt();
        assert!(
            (norm - 1.0).abs() < 1e-3,
            "вектор запроса должен быть L2-нормирован, norm={norm}"
        );
        // повторный запрос идёт по кешированной сессии и тоже обязан работать
        assert!(harrier_query_vector(&idx, "вера и сомнение", dim).is_some());
        let dense = dense_scan(&idx, &qv);
        assert!(!dense.is_empty(), "dense_scan пуст при живом harrier");
        assert!(
            dense[0].1 > dense[dense.len() - 1].1,
            "dense_scan должен быть отсортирован по убыванию"
        );
        let tm_arc = open_translation();
        let tm_guard = tm_arc.as_ref().map(|a| lock_module(a).expect("lock tm"));
        let hits = search_ranked(&idx, tm_guard.as_deref(), "faith and doubt").expect("rank");
        assert!(
            !hits.is_empty(),
            "search_ranked пуст на harrier-индексе при живом ONNX-пути"
        );
        println!(
            "harrier path OK: dense {} rows, top {:.3}, hits {}",
            dense.len(),
            dense[0].1,
            hits.len()
        );
    }
}
