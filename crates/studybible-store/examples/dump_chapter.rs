//! Canonical chapter dump for the .NET M4 byte-parity oracle.
//! Usage: dump_chapter <module.sb|.sbz> <book> <chapter>; output is UTF-8, LF lines.

use rusqlite::params;
use std::fmt::Write as _;
use std::path::Path;
use studybible_core::text::Span;
use studybible_core::BookCode;
use studybible_store::{cache, sbz, Module};

fn q(s: &str) -> String {
    let mut out = String::with_capacity(s.len() + 2);
    out.push('"');
    for c in s.chars() {
        match c {
            '\\' => out.push_str("\\\\"),
            '"' => out.push_str("\\\""),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                write!(out, "\\u{:04x}", c as u32).expect("write");
            }
            c => out.push(c),
        }
    }
    out.push('"');
    out
}

fn open_module(path: &Path) -> Module {
    let mut head = [0u8; 5];
    let n = std::fs::File::open(path)
        .and_then(|mut f| std::io::Read::read(&mut f, &mut head))
        .expect("open module");
    if n == 5 && sbz::is_sbz(&head) {
        let dir = cache::cache_dir_for(path);
        let target = cache::cached_path(path, &dir).expect("cache path");
        if Module::open_as(&target, path).is_err() {
            cache::unpack_to(path, &target).expect("unpack sbz");
        }
        Module::open_as(&target, path).expect("open cached module")
    } else {
        Module::open(path).expect("open module")
    }
}

fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.len() != 3 {
        eprintln!("usage: dump_chapter <module.sb|.sbz> <book> <chapter>");
        std::process::exit(2);
    }
    let module_path = Path::new(&args[0]);
    let book = BookCode::new(&args[1]).expect("book code");
    let chapter_n: u16 = args[2].parse().expect("chapter number");
    let module = open_module(module_path);
    let meta = module.meta();
    let chapter = module
        .chapter(book, chapter_n)
        .expect("read chapter")
        .expect("chapter exists");

    let mut out = String::new();
    out.push_str("sbm-chapter-dump-v1\n");
    let has_span_pack = module
        .conn()
        .query_row("SELECT count(*) FROM (SELECT 1 FROM span_pack LIMIT 1)", [], |r| r.get::<_, i64>(0))
        .unwrap_or(0)
        > 0;
    writeln!(
        out,
        "module id={} title={} language={} direction={} versification={} name_profile={} book_order={} version={} required={} span_pack={}",
        q(&meta.id),
        q(&meta.title),
        q(&meta.language),
        q(&meta.direction),
        q(&meta.versification),
        q(&meta.name_profile),
        q(&meta.book_order),
        q(&meta.version),
        q(&meta.required.join(",")),
        if has_span_pack { "1" } else { "0" }
    )
    .expect("write");
    {
        let mut st = module
            .conn()
            .prepare("SELECT key, value FROM meta ORDER BY key")
            .expect("meta query");
        let rows = st
            .query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?)))
            .expect("meta rows");
        for row in rows {
            let (key, value) = row.expect("meta row");
            writeln!(out, "meta {}={}", q(&key), q(&value)).expect("write");
        }
    }
    {
        let mut st = module
            .conn()
            .prepare("SELECT code, book_id, ord, title FROM books ORDER BY ord")
            .expect("books query");
        let rows = st
            .query_map([], |r| {
                Ok((
                    r.get::<_, String>(0)?,
                    r.get::<_, i64>(1)?,
                    r.get::<_, i64>(2)?,
                    r.get::<_, String>(3)?,
                ))
            })
            .expect("book rows");
        for row in rows {
            let (code, id, ord, title) = row.expect("book row");
            writeln!(out, "book {} id={} ord={} title={}", q(&code), id, ord, q(&title)).expect("write");
        }
    }
    let bid: i64 = module
        .conn()
        .query_row("SELECT book_id FROM books WHERE code=?1", params![args[1]], |r| r.get(0))
        .expect("book id");
    {
        let mut st = module
            .conn()
            .prepare("SELECT marker, text FROM book_headers WHERE book_id=?1 ORDER BY marker")
            .expect("headers query");
        let rows = st
            .query_map(params![bid], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?)))
            .expect("header rows");
        for row in rows {
            let (marker, text) = row.expect("header row");
            writeln!(out, "header {}={}", q(&marker), q(&text)).expect("write");
        }
    }
    writeln!(out, "chapter {} {}", q(&args[1]), chapter_n).expect("write");
    let mut raw_count = 0usize;
    {
        let mut st = module
            .conn()
            .prepare("SELECT verse, text FROM verses WHERE book_id=?1 AND chapter=?2 ORDER BY verse")
            .expect("verses query");
        let rows = st
            .query_map(params![bid, chapter_n], |r| Ok((r.get::<_, u16>(0)?, r.get::<_, String>(1)?)))
            .expect("verse rows");
        for row in rows {
            let (verse, text) = row.expect("verse row");
            raw_count += 1;
            writeln!(out, "rawverse {} {}", verse, q(&text)).expect("write");
        }
    }

    let mut current_verse: Option<u16> = None;
    let mut span_count = 0usize;
    for (block_index, block) in chapter.blocks.iter().enumerate() {
        writeln!(out, "block {} {}", block_index, q(&block.marker)).expect("write");
        for span in &block.spans {
            span_count += 1;
            match span {
                Span::Verse(n) => {
                    current_verse = Some(*n);
                    writeln!(out, "span v num={} verse={}", n, n).expect("write");
                }
                Span::Text { text, style, attrs } => {
                    let verse = current_verse.map(|v| v.to_string()).unwrap_or_else(|| "-".to_string());
                    writeln!(out, "span t verse={} style={} attrs={} text={}", verse, q(style), q(attrs), q(text)).expect("write");
                }
                Span::Note { kind, caller, text, attrs } => {
                    let verse = current_verse.map(|v| v.to_string()).unwrap_or_else(|| "-".to_string());
                    writeln!(out, "span n kind={} verse={} caller={} attrs={} text={}", kind, verse, q(caller), q(attrs), q(text)).expect("write");
                }
            }
        }
    }
    writeln!(
        out,
        "stats blocks={} spans={} rawverses={}",
        chapter.blocks.len(), span_count, raw_count
    )
    .expect("write");
    out.push_str("end\n");
    print!("{out}");
}
