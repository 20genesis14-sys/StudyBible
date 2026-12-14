//! Модель токенов и пословных связей оригинал↔перевод (ADR 0021, этап 0).
//!
//! Источник связей — USFM разметка unfoldingWord (`\zaln-s`/`\zaln-e` с
//! `x-content`/`x-strong`/`x-lemma`/`x-morph` оригинала и `\w` слова
//! перевода) в русской открытой Библии (ru_rob, CC BY-SA 4.0).
//! Токен — слово; ID стабилен в пределах книги (детерминированный разбор).

/// Стабильный идентификатор токена внутри книги: порядковый номер
/// в потоке разбора (детерминирован). Заметки/выделения ссылаются на него.
pub type TokenId = u32;

#[derive(Debug, Clone, Copy, PartialEq, Eq, serde::Serialize)]
pub enum Lang {
    Ru,
    Heb,
    Grk,
    Other,
}

#[derive(Debug, Clone, serde::Serialize)]
pub struct Token {
    pub id: TokenId,
    /// Поверхностное слово (для оригинала — из `x-content`, с никудом/теамим).
    pub text: String,
    pub lang: Lang,
    pub strong: String,
    pub lemma: String,
    pub morph: String,
    pub chapter: u32,
    pub verse: u32,
    /// true — слово оригинала (ярус подстрочника), false — перевода.
    pub is_original: bool,
}

/// Якорная единица выравнивания внутри стиха: слова перевода и
/// соответствующие им слова оригинала. Порядок в обоих списках — потоковый.
#[derive(Debug, Clone, serde::Serialize)]
pub struct AlignUnit {
    pub translations: Vec<TokenId>,
    pub originals: Vec<TokenId>,
}

#[derive(Debug, Clone, Default, serde::Serialize)]
pub struct Verse {
    pub chapter: u32,
    pub verse: u32,
    pub tokens: Vec<TokenId>,
    pub units: Vec<AlignUnit>,
}

#[derive(Debug, Clone, Default, serde::Serialize)]
pub struct Book {
    pub tokens: Vec<Token>,
    /// Главы: (номер главы, стихи в порядке следования).
    pub chapters: Vec<(u32, Vec<Verse>)>,
}

fn attr<'a>(attrs: &'a str, key: &str) -> Option<&'a str> {
    let pat = format!("{key}=\"");
    let i = attrs.find(&pat)? + pat.len();
    let rest = &attrs[i..];
    let end = rest.find('"')?;
    Some(&rest[..end])
}

fn lang_of_strong(strong: &str) -> Lang {
    if strong.contains('H') {
        Lang::Heb
    } else if strong.contains('G') {
        Lang::Grk
    } else {
        Lang::Other
    }
}

const PUNCT: &[char] = &[
    ',', '.', ';', ':', '?', '!', '—', '–', '»', '«', ')', '(', '…',
];

fn flush_verse(
    cur_vs: u32,
    cur_ch: u32,
    units: &mut Vec<AlignUnit>,
    verse_tokens: &mut Vec<TokenId>,
    verses: &mut Vec<Verse>,
) {
    if cur_vs == 0 {
        return;
    }
    verses.push(Verse {
        chapter: cur_ch,
        verse: cur_vs,
        tokens: std::mem::take(verse_tokens),
        units: std::mem::take(units),
    });
}

fn flush_chapter(cur_ch: u32, verses: &mut Vec<Verse>, chapters: &mut Vec<(u32, Vec<Verse>)>) {
    if cur_ch == 0 {
        return;
    }
    chapters.push((cur_ch, std::mem::take(verses)));
}

/// Разбор книги ru_rob с `\zaln`-выравниванием.
///
/// Вложенные `\zaln-s` сливаются в одну якорную единицу (самую внешнюю):
/// их x-content — части одного кластера оригинала, слова перевода общие.
/// Слова `\w` вне `\zaln` — самостоятельные единицы без подстрочника.
/// Одиночная пунктуация между маркерами приклеивается к предыдущему
/// токену перевода.
pub fn parse_usfm(src: &str) -> Book {
    let mut book = Book::default();
    let mut cur_ch: u32 = 0;
    let mut cur_vs: u32 = 0;
    let mut units: Vec<AlignUnit> = Vec::new();
    let mut verse_tokens: Vec<TokenId> = Vec::new();
    let mut verses: Vec<Verse> = Vec::new();
    let mut chapters: Vec<(u32, Vec<Verse>)> = Vec::new();
    // стек открытых \zaln: индексы единиц в `units` (внешняя — первая)
    let mut zaln_stack: Vec<usize> = Vec::new();

    macro_rules! push_token {
        ($text:expr, $lang:expr, $is_orig:expr, $strong:expr, $lemma:expr, $morph:expr) => {{
            let id = book.tokens.len() as TokenId;
            book.tokens.push(Token {
                id,
                text: $text,
                lang: $lang,
                strong: $strong,
                lemma: $lemma,
                morph: $morph,
                chapter: cur_ch,
                verse: cur_vs,
                is_original: $is_orig,
            });
            verse_tokens.push(id);
            id
        }};
    }

    let bytes = src.as_bytes();
    let mut i = 0usize;
    let n = bytes.len();
    while i < n {
        if bytes[i] != b'\\' {
            // межмаркерный текст: одиночная пунктуация приклеивается к
            // последнему токену перевода стиха
            let start = i;
            while i < n && bytes[i] != b'\\' {
                i += 1;
            }
            let frag = src[start..i].trim();
            if !frag.is_empty()
                && frag.chars().all(|c| PUNCT.contains(&c))
                && let Some(&last) = verse_tokens.last()
                && !book.tokens[last as usize].is_original
            {
                book.tokens[last as usize].text.push_str(frag);
            }
            continue;
        }
        // читаем маркер
        let mstart = i + 1;
        let mut j = mstart;
        while j < n
            && (bytes[j].is_ascii_alphanumeric()
                || bytes[j] == b'*'
                || bytes[j] == b'+'
                || bytes[j] == b'-')
        {
            j += 1;
        }
        let marker_raw = &src[mstart..j];
        // тело до следующего маркера
        let bstart = j;
        let mut k = bstart;
        while k < n && bytes[k] != b'\\' {
            k += 1;
        }
        let body = &src[bstart..k];

        // Закрывающие маркеры (`\w*`) и терминаторы атрибутов (`\*`):
        // сами не несут текста, но их «тело» — это потоковые символы,
        // среди которых бывает пунктуация после слова/группы.
        if marker_raw == "*" || marker_raw.ends_with('*') {
            let frag = body.trim();
            if !frag.is_empty()
                && frag.chars().all(|c| PUNCT.contains(&c))
                && let Some(&last) = verse_tokens.last()
                && !book.tokens[last as usize].is_original
            {
                book.tokens[last as usize].text.push_str(frag);
            }
            i = k;
            continue;
        }

        match marker_raw {
            "c" => {
                flush_verse(cur_vs, cur_ch, &mut units, &mut verse_tokens, &mut verses);
                cur_vs = 0;
                flush_chapter(cur_ch, &mut verses, &mut chapters);
                cur_ch = body.trim().parse().unwrap_or(0);
            }
            "v" => {
                flush_verse(cur_vs, cur_ch, &mut units, &mut verse_tokens, &mut verses);
                cur_vs = body
                    .trim_start()
                    .split_whitespace()
                    .next()
                    .and_then(|w| w.parse().ok())
                    .unwrap_or(0);
            }
            "zaln-s" => {
                let content = attr(body, "x-content").unwrap_or("").to_string();
                let strong = attr(body, "x-strong").unwrap_or("").to_string();
                let lemma = attr(body, "x-lemma").unwrap_or("").to_string();
                let morph = attr(body, "x-morph").unwrap_or("").to_string();
                let lang = lang_of_strong(&strong);
                let unit_idx = if zaln_stack.is_empty() {
                    units.push(AlignUnit {
                        translations: Vec::new(),
                        originals: Vec::new(),
                    });
                    units.len() - 1
                } else {
                    // вложенный zaln — часть внешней единицы
                    zaln_stack[0]
                };
                if !content.is_empty() {
                    let id = push_token!(content, lang, true, strong, lemma, morph);
                    units[unit_idx].originals.push(id);
                }
                zaln_stack.push(unit_idx);
            }
            "zaln-e" => {
                zaln_stack.pop();
            }
            "w" => {
                let word = body
                    .trim_start()
                    .split('|')
                    .next()
                    .unwrap_or("")
                    .trim_end()
                    .to_string();
                if !word.is_empty() {
                    let id = push_token!(
                        word,
                        Lang::Ru,
                        false,
                        String::new(),
                        String::new(),
                        String::new()
                    );
                    if let Some(&uidx) = zaln_stack.first() {
                        units[uidx].translations.push(id);
                    } else {
                        units.push(AlignUnit {
                            translations: vec![id],
                            originals: Vec::new(),
                        });
                    }
                }
            }
            _ => {}
        }
        i = k;
    }
    flush_verse(cur_vs, cur_ch, &mut units, &mut verse_tokens, &mut verses);
    flush_chapter(cur_ch, &mut verses, &mut chapters);
    book.chapters = chapters;
    book
}
