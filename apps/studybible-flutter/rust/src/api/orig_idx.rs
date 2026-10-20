//! Тонкий функциональный индекс `step-orig-idx` (ADR 0032).
//!
//! Заменяет рантайм-чтение `step-orig` (188 МБ в памяти) для карточки
//! Стронга, «всех вхождений» и eid-резолва графа знаний. Формат:
//! `idx_fwd` — постиховые varint-строки `[wnum, lemma, strong, morph,
//! gloss, eid, sns]` (словарные id, 0 = пусто), `idx_post` —
//! дельта-varint постинг-листы, `idx_dict` — словари, `idx_off` —
//! карта токен→стих. Координаты — eng-версификация step-orig;
//! сниппеты снимаются с открытого перевода после конверсии стиха.

use std::path::Path;

use anyhow::{Result, anyhow, bail};
use serde_json::json;
use studybible_core::{BookCode, VerseKey, Versification};
use studybible_store::Module;

use super::module::{
    SearchHitInfo, find_aux_module, find_strongs_layer, lock_module, open_cached,
    strongs_layer_fits,
};

const IDX_NAME: &str = "step-orig-idx";
const IDX_SUBDIR: &str = "orig";
const POST_FIELDS: [&str; 5] = ["strong", "morph", "lemma", "sns", "eid"];

/// LEB128-беззнаковый (как `rvarint` в store/src/pack.rs).
fn rvarint(data: &[u8], pos: &mut usize) -> u64 {
    let mut shift = 0u32;
    let mut val = 0u64;
    loop {
        let b = data[*pos];
        *pos += 1;
        val |= u64::from(b & 0x7F) << shift;
        if b & 0x80 == 0 {
            return val;
        }
        shift += 7;
    }
}

/// Одна морфема wid'а — поля, которые карточка берёт из step-orig.
pub(crate) struct OrigToken {
    pub strong: String,
    pub morph: String,
    pub lemma: String,
    pub gloss: String,
    pub eid: String,
    pub sns: String,
}

/// wid `Gen.1.1#03` → (book_id каталога, глава, стих, номер слова).
fn parse_wid(wid: &str) -> Option<(u16, i64, i64, String)> {
    let (ref_part, wnum) = wid.split_once('#')?;
    let mut it = ref_part.split('.');
    let bk = it.next()?;
    let ch = it.next()?.parse::<i64>().ok()?;
    let vs = it.next()?.parse::<i64>().ok()?;
    let code = BookCode::new(&bk.to_ascii_uppercase())?;
    let bid = studybible_core::BookCatalog::builtin()
        .by_code(code)?
        .order_list?;
    Some((bid, ch, vs, wnum.to_string()))
}

fn dict_text(m: &Module, field: &str, vid: u64) -> Option<String> {
    m.conn()
        .query_row(
            "SELECT text FROM idx_dict WHERE field=? AND vid=?",
            [field.to_string(), vid.to_string()],
            |r| r.get::<_, String>(0),
        )
        .ok()
}

/// Морфемы одного wid из тонкого индекса. Пусто — стих/wid не найден.
pub(crate) fn orig_tokens(m: &Module, wid: &str) -> Result<Vec<OrigToken>> {
    let (bid, ch, vs, wnum) = parse_wid(wid).ok_or_else(|| anyhow!("wid `{wid}`"))?;
    let conn = m.conn();
    let blob: Option<Vec<u8>> = conn
        .query_row(
            "SELECT blob FROM idx_fwd WHERE book_id=? AND chapter=? AND verse=?",
            [bid.to_string(), ch.to_string(), vs.to_string()],
            |r| r.get::<_, Vec<u8>>(0),
        )
        .ok();
    let Some(blob) = blob else {
        return Ok(vec![]);
    };
    let mut pos = 0usize;
    let n = rvarint(&blob, &mut pos);
    let mut out = Vec::new();
    for _ in 0..n {
        let mut row = [0u64; 7];
        for v in &mut row {
            *v = rvarint(&blob, &mut pos);
        }
        // row = [wnum, lemma, strong, morph, gloss, eid, sns]
        if row[0] == 0 {
            continue;
        }
        let Some(wn) = dict_text(m, "wnum", row[0]) else {
            continue;
        };
        if wn != wnum {
            continue;
        }
        let text = |field: &str, vid: u64| {
            if vid == 0 {
                String::new()
            } else {
                dict_text(m, field, vid).unwrap_or_default()
            }
        };
        out.push(OrigToken {
            lemma: text("lemma", row[1]),
            strong: text("strong", row[2]),
            morph: text("morph", row[3]),
            gloss: text("gloss", row[4]),
            eid: text("eid", row[5]),
            sns: text("sns", row[6]),
        });
    }
    Ok(out)
}

/// Декодировать дельта-varint постинг-лист в ordиналы токенов.
fn decode_post(blob: &[u8]) -> Vec<u64> {
    let mut out = Vec::new();
    let mut prev = 0u64;
    let mut pos = 0usize;
    while pos < blob.len() {
        prev += rvarint(blob, &mut pos);
        out.push(prev);
    }
    out
}

/// Строка `idx_off`: диапазон ordиналов токенов одного стиха.
struct VerseOff {
    bid: u16,
    ch: i64,
    vs: i64,
    first: i64,
    n: i64,
}

/// Строки `idx_off`, упорядоченные по `first` (читаются одним запросом —
/// ~31 тыс. коротких строк; повторное чтение дешевле кэша на вариант).
fn verse_offsets(m: &Module) -> Result<Vec<VerseOff>> {
    let mut st = m
        .conn()
        .prepare("SELECT book_id, chapter, verse, first, n FROM idx_off ORDER BY first")?;
    let rows = st.query_map([], |r| {
        Ok(VerseOff {
            bid: r.get::<_, i64>(0)? as u16,
            ch: r.get::<_, i64>(1)?,
            vs: r.get::<_, i64>(2)?,
            first: r.get::<_, i64>(3)?,
            n: r.get::<_, i64>(4)?,
        })
    })?;
    Ok(rows.collect::<std::result::Result<Vec<_>, _>>()?)
}

/// Стих (book_id, глава, стих в eng-координатах) для ordинала токена.
fn verse_of_token(offs: &[VerseOff], t: u64) -> Option<(u16, i64, i64)> {
    let t = t as i64;
    let idx = offs.partition_point(|o| o.first <= t);
    if idx == 0 {
        return None;
    }
    let o = &offs[idx - 1];
    (t < o.first + o.n).then_some((o.bid, o.ch, o.vs))
}

/// Стихи-вхождения по полю индекса, со сниппетами открытого перевода
/// (координаты конвертируются eng → версификация модуля; стих 0 —
/// надписания — не отдаётся: навигации он не открывает).
fn occurrences_from_idx(
    im: &Module,
    field: &str,
    value: &str,
    off: usize,
    lim: usize,
    snippets: Option<&Module>,
) -> Result<Vec<SearchHitInfo>> {
    if !POST_FIELDS.contains(&field) {
        bail!("поле `{field}` не индексируется");
    }
    let conn = im.conn();
    let Some(vid): Option<i64> = conn
        .query_row(
            "SELECT vid FROM idx_dict WHERE field=? AND text=?",
            [field.to_string(), value.to_string()],
            |r| r.get(0),
        )
        .ok()
    else {
        return Ok(vec![]);
    };
    let Some(blob): Option<Vec<u8>> = conn
        .query_row(
            "SELECT blob FROM idx_post WHERE field=? AND vid=?",
            [field.to_string(), vid.to_string()],
            |r| r.get::<_, Vec<u8>>(0),
        )
        .ok()
    else {
        return Ok(vec![]);
    };
    let offs = verse_offsets(im)?;
    let codes: std::collections::HashMap<i64, String> = conn
        .prepare("SELECT book_id, code FROM books")?
        .query_map([], |r| Ok((r.get::<_, i64>(0)?, r.get::<_, String>(1)?)))?
        .collect::<std::result::Result<Vec<_>, _>>()?
        .into_iter()
        .collect();

    // окно стихов (дедуп соседних токенов одного стиха)
    let mut verses: Vec<(u16, i64, i64)> = Vec::new();
    for t in decode_post(&blob) {
        let Some(v) = verse_of_token(&offs, t) else {
            continue;
        };
        if v.2 == 0 {
            continue; // надписания — вне навигации
        }
        if verses.last() != Some(&v) {
            verses.push(v);
        }
    }
    let win: Vec<(u16, i64, i64)> = verses.into_iter().skip(off).take(lim).collect();

    // версификация перевода и текст стихов
    let (target_vrs, tconn): (String, Option<&Module>) = match snippets {
        Some(t) => (t.meta().versification.clone(), Some(t)),
        None => ("eng".to_string(), None),
    };
    let eng = Versification::builtin("eng");
    let target = if target_vrs == "eng" {
        None
    } else {
        Versification::builtin(&target_vrs)
    };

    let mut out = Vec::with_capacity(win.len());
    for (bid, ch, vs) in win {
        let code = codes.get(&(bid as i64)).cloned().unwrap_or_default();
        let bcode = BookCode::new(&code);
        let mut snippet = String::new();
        let (mut tch, mut tvs) = (ch, vs);
        if let (Some(bcode), Some(tm)) = (bcode, tconn) {
            let key = VerseKey::new(
                bcode,
                u16::try_from(ch).unwrap_or(0),
                u16::try_from(vs).unwrap_or(0),
            );
            let keys = match (&eng, &target) {
                (Some(e), Some(t)) => e.convert(t, key),
                _ => vec![key],
            };
            for k in keys {
                let text: Option<String> = tm
                    .conn()
                    .query_row(
                        "SELECT text FROM verses WHERE book_id=? AND chapter=? AND verse=?",
                        [
                            i64::from(
                                studybible_core::BookCatalog::builtin()
                                    .by_code(k.book)
                                    .and_then(|b| b.order_list)
                                    .unwrap_or(bid),
                            ),
                            i64::from(k.chapter),
                            i64::from(k.verse),
                        ],
                        |r| r.get::<_, String>(0),
                    )
                    .ok();
                if let Some(text) = text {
                    (tch, tvs) = (i64::from(k.chapter), i64::from(k.verse));
                    snippet = text;
                    break;
                }
            }
        }
        out.push(SearchHitInfo {
            book: code,
            chapter: tch,
            verse: tvs,
            snippet,
        });
    }
    Ok(out)
}

/// Стих открытого перевода для eng-координат: конверсия версификации
/// eng → модуль, текст; None — стиха в переводе нет.
pub(crate) fn translated_verse(
    tm: &Module,
    target_vrs: &str,
    bcode: BookCode,
    ch: i64,
    vs: i64,
) -> Option<(i64, i64, String)> {
    let eng = Versification::builtin("eng")?;
    let key = VerseKey::new(bcode, u16::try_from(ch).ok()?, u16::try_from(vs).ok()?);
    let keys = if target_vrs == "eng" {
        vec![key]
    } else {
        eng.convert(Versification::builtin(target_vrs)?, key)
    };
    let bid = studybible_core::BookCatalog::builtin()
        .by_code(bcode)
        .and_then(|b| b.order_list)?;
    for k in keys {
        let text: Option<String> = tm
            .conn()
            .query_row(
                "SELECT text FROM verses WHERE book_id=? AND chapter=? AND verse=?",
                [
                    i64::from(
                        studybible_core::BookCatalog::builtin()
                            .by_code(k.book)
                            .and_then(|b| b.order_list)
                            .unwrap_or(bid),
                    ),
                    i64::from(k.chapter),
                    i64::from(k.verse),
                ],
                |r| r.get::<_, String>(0),
            )
            .ok();
        if let Some(text) = text {
            return Some((i64::from(k.chapter), i64::from(k.verse), text));
        }
    }
    None
}

fn open_idx(module_path: &Path) -> Option<std::sync::Arc<std::sync::Mutex<Module>>> {
    let ip = find_aux_module(module_path, IDX_SUBDIR, IDX_NAME)?;
    let m = open_cached(&ip).ok()?;
    if lock_module(&m).is_err() {
        return None;
    }
    Some(m)
}

/// Морфемы оригинала для wid (`Gen.1.1#03`) — JSON-массив:
/// `[{strong, morph, lemma, gloss, eid, sns}]`.
pub async fn orig_token(module_path: String, wid: String) -> Result<String> {
    let m = open_idx(Path::new(&module_path)).ok_or_else(|| anyhow!("{IDX_NAME} не найден"))?;
    let m = lock_module(&m)?;
    let toks = orig_tokens(&m, &wid)?;
    Ok(json!(
        toks.iter()
            .map(|t| json!({
                "strong": t.strong,
                "morph": t.morph,
                "lemma": t.lemma,
                "gloss": t.gloss,
                "eid": t.eid,
                "sns": t.sns,
            }))
            .collect::<Vec<_>>()
    )
    .to_string())
}

/// «Все вхождения» по полю тонкого индекса (`strong`/`morph`/`lemma`/
/// `sns`/`eid`). Если индекс-модуля нет — прежнее поведение strong-
/// поиска по слою/разметке перевода (только `field == "strong"`).
pub async fn orig_occurrences(
    module_path: String,
    field: String,
    value: String,
    offset: i64,
    limit: i64,
) -> Result<Vec<SearchHitInfo>> {
    let mp = Path::new(&module_path);
    let off = usize::try_from(offset.max(0)).unwrap_or(0);
    let lim = usize::try_from(limit.max(0)).unwrap_or(0);
    if let Some(m) = open_idx(mp) {
        let im = lock_module(&m)?;
        let t_arc = open_cached(mp).ok();
        let tm = t_arc.as_ref().and_then(|t| lock_module(t).ok());
        return occurrences_from_idx(&im, &field, &value, off, lim, tm.as_deref());
    }
    // Фолбэк: слой `{id}-strongs` или собственная разметка перевода.
    if field != "strong" {
        return Ok(vec![]);
    }
    let m = open_cached(mp)?;
    let m = lock_module(&m)?;
    let idx = studybible_store::SearchIndex::without_cache(&m);
    let hits = if let Some(lp) = find_strongs_layer(mp, &m.meta().id)
        && let Ok(la) = open_cached(&lp)
        && let Ok(l) = lock_module(&la)
        && strongs_layer_fits(&l, &m)
    {
        idx.search_strong_window(&value, off, lim, Some(&l), &m)?
    } else {
        idx.search_strong_window(&value, off, lim, None, &m)?
    };
    Ok(hits
        .iter()
        .map(|h| SearchHitInfo {
            book: h.book.to_string(),
            chapter: h.chapter.into(),
            verse: h.verse.into(),
            snippet: h.snippet.clone(),
        })
        .collect())
}

/// Упоминания сущности графа знаний: `eid` (`Name@Range`) → стихи.
pub async fn entity_mentions(
    module_path: String,
    eid: String,
    offset: i64,
    limit: i64,
) -> Result<Vec<SearchHitInfo>> {
    orig_occurrences(module_path, "eid".to_string(), eid, offset, limit).await
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn rvarint_roundtrip() {
        for v in [0u64, 1, 127, 128, 300, 679_504, u64::from(u32::MAX)] {
            let mut buf = Vec::new();
            let mut n = v;
            loop {
                let b = (n & 0x7F) as u8;
                n >>= 7;
                if n != 0 {
                    buf.push(b | 0x80);
                } else {
                    buf.push(b);
                    break;
                }
            }
            let mut pos = 0usize;
            assert_eq!(rvarint(&buf, &mut pos), v);
            assert_eq!(pos, buf.len());
        }
    }

    #[test]
    fn parse_wid_forms() {
        assert_eq!(parse_wid("Gen.1.1#03"), Some((1, 1, 1, "03".into())));
        assert_eq!(parse_wid("Psa.3.1#01"), Some((19, 3, 1, "01".into())));
        assert_eq!(parse_wid("Jhn.1.1#17"), Some((43, 1, 1, "17".into())));
        assert_eq!(parse_wid("Gen.1.1"), None);
        assert_eq!(parse_wid("Xxz.1.1#01"), None);
    }

    #[test]
    fn decode_post_deltas() {
        assert_eq!(decode_post(&[5]), vec![5]);
        assert_eq!(decode_post(&[5, 0x85, 0x01]), vec![5, 138]);
        assert_eq!(decode_post(&[]), Vec::<u64>::new());
    }

    /// Гейт на реальных данных (STUDYBIBLE_DATA или ../StudyBible-data):
    /// тонкий индекс собирается build_orig_idx.py (фаза 1).
    #[test]
    fn real_idx_card_and_occurrences() {
        let data = std::env::var_os("STUDYBIBLE_DATA")
            .map(std::path::PathBuf::from)
            .unwrap_or_else(|| {
                Path::new(&std::env!("CARGO_MANIFEST_DIR"))
                    .ancestors()
                    .nth(4)
                    .map(|p| p.join("StudyBible-data"))
                    .unwrap()
            });
        let idx_p = data
            .join("work")
            .join("strongs")
            .join("orig")
            .join("step-orig-idx.sb");
        let Ok(m) = Module::open(&idx_p) else {
            eprintln!("SKIPPED: нет {idx_p:?} — собери build_orig_idx.py");
            return;
        };

        // Быт 1:1 — карточка: морфемы wid'а в порядке следования.
        let toks = orig_tokens(&m, "Gen.1.1#03").expect("idx fwd");
        assert_eq!(toks.len(), 1);
        assert_eq!(toks[0].strong, "H0430G");
        assert_eq!(toks[0].morph, "HNcmpa");
        assert_eq!(toks[0].lemma, "אֱלֹהִים");
        assert_eq!(toks[0].gloss, "God");
        assert_eq!(toks[0].eid, "LORD@Gen.1.1-Heb");

        // Постинг strong → стихи; первый — Быт 1:1.
        let hits = occurrences_from_idx(&m, "strong", "H0430G", 0, 10, None).expect("post");
        assert!(!hits.is_empty());
        assert_eq!(
            (hits[0].book.as_str(), hits[0].chapter, hits[0].verse),
            ("GEN", 1, 1)
        );

        // Окно с оффсетом сдвигается.
        let hits_full =
            occurrences_from_idx(&m, "strong", "H0430G", 0, 100_000, None).expect("post full");
        let hits_off =
            occurrences_from_idx(&m, "strong", "H0430G", 3, 100_000, None).expect("post off");
        assert!(hits_full.len() > hits_off.len());
        assert_eq!(hits_off[0].book, hits_full[3].book);

        // Неизвестное значение — пусто, а не ошибка.
        assert!(
            occurrences_from_idx(&m, "strong", "H0000X", 0, 10, None)
                .expect("empty")
                .is_empty()
        );

        // eid-упоминания (граф знаний): LORD@Gen.1.1-Heb начинается в Быт 1:1.
        let eid_hits =
            occurrences_from_idx(&m, "eid", "LORD@Gen.1.1-Heb", 0, 10, None).expect("eid");
        assert_eq!(
            (
                eid_hits[0].book.as_str(),
                eid_hits[0].chapter,
                eid_hits[0].verse
            ),
            ("GEN", 1, 1)
        );
    }
}
