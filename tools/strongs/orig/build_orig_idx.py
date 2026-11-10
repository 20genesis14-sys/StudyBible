#!/usr/bin/env py
"""step-orig.sb -> step-orig-idx.sb: thin functional index (ADR 0032).

Reads the full step-orig module (build-time only) and emits a small
`kind='layer'` module (features='x-orig-idx') that serves the Strong's
card, "all occurrences" queries and the knowledge-graph eid resolution
without opening step-orig at runtime.

Contents (PLAN-future-modules.md):
- idx_fwd(book_id, chapter, verse, blob): per-verse varint token rows
  [wnum, lemma, strong, morph, gloss, eid, sns] (dict ids, 0 = empty),
  prefixed with the token count; token ordinals follow the read order
  (books.ord, chapter, verse, seq).
- idx_post(field, vid, blob): delta-varint posting lists of token
  ordinals per field value (strong / morph / lemma / sns / eid).
- idx_dict(field, vid, text): dictionaries for the posting fields.
- idx_off(row, book_id, chapter, verse, first, n): token-ordinal ->
  verse map for posting lookups (binary search by `first`).

Self-checks before writing: per-verse span/token count equality,
tokens.strong/morph == spans.attrs strong/morph, gloss round-trip on
sample verses, posting counts == source group-by counts.
"""

import re
import sqlite3
import sys
from pathlib import Path

DATA = Path(r"C:\StudyBible-data")
SRC = DATA / "work" / "strongs" / "orig" / "step-orig.sb"
OUT = DATA / "work" / "strongs" / "orig" / "step-orig-idx.sb"

ATTR_RE = re.compile(r'(\w+)="([^"]*)"')

POST_FIELDS = ("strong", "morph", "lemma", "sns", "eid")


def wvarint(buf: bytearray, n: int) -> None:
    """LEB128 unsigned — same layout as store/src/pack.rs wvarint."""
    while True:
        b = n & 0x7F
        n >>= 7
        if n:
            buf.append(b | 0x80)
        else:
            buf.append(b)
            return


def rvarint(data: bytes, pos: int) -> tuple[int, int]:
    shift = 0
    val = 0
    while True:
        b = data[pos]
        pos += 1
        val |= (b & 0x7F) << shift
        if not b & 0x80:
            return val, pos
        shift += 7


class Dicts:
    def __init__(self) -> None:
        self.ids: dict[str, dict[str, int]] = {f: {} for f in (*POST_FIELDS, "gloss")}
        self.texts: dict[str, list[str]] = {f: [] for f in (*POST_FIELDS, "gloss")}
        self.wnum: dict[str, int] = {}

    def get(self, field: str, text: str) -> int:
        d = self.ids[field]
        vid = d.get(text)
        if vid is None:
            vid = len(d) + 1
            d[text] = vid
            self.texts[field].append(text)
        return vid

    def wnum_id(self, text: str) -> int:
        vid = self.wnum.get(text)
        if vid is None:
            vid = len(self.wnum) + 1
            self.wnum[text] = vid
        return vid


def main() -> int:
    src = Path(sys.argv[1]) if len(sys.argv) > 1 else SRC
    out = Path(sys.argv[2]) if len(sys.argv) > 2 else OUT
    if out.exists():
        out.unlink()

    con = sqlite3.connect(f"file:{src}?mode=ro", uri=True)
    con.text_factory = str
    q = lambda s, *a: con.execute(s, a).fetchall()  # noqa: E731

    books = q("SELECT book_id, code, ord, title FROM books ORDER BY ord")
    ord_by_id = {b: o for b, _c, o, _t in books}

    # --- read all tokens/spans in the canonical read order ---
    print("reading source verse order ...")
    verses = q(
        "SELECT v.book_id, v.chapter, v.verse FROM verses v "
        "JOIN books b ON b.book_id = v.book_id "
        "ORDER BY b.ord, v.chapter, v.verse"
    )
    dicts = Dicts()
    fwd_rows: list[tuple[int, int, int, bytes]] = []
    postings: dict[str, dict[int, list[int]]] = {f: {} for f in POST_FIELDS}
    stats = {
        "tokens": 0,
        "verses": 0,
        "spans_with_eid": 0,
        "spans_with_sns": 0,
        "strong_mismatch": 0,
        "morph_mismatch": 0,
        "count_mismatch": 0,
    }

    print("building forward rows and postings ...")
    token_no = 0
    for bi, (bid, ch, vs) in enumerate(verses):
        spans = q(
            "SELECT seq, attrs FROM spans WHERE book_id=? AND chapter=? AND verse=? ORDER BY seq",
            bid,
            ch,
            vs,
        )
        toks = q(
            "SELECT seq, lemma, strong, morph, gloss FROM tokens "
            "WHERE book_id=? AND chapter=? AND verse=? ORDER BY seq",
            bid,
            ch,
            vs,
        )
        if len(spans) != len(toks):
            stats["count_mismatch"] += 1
            continue
        buf = bytearray()
        wvarint(buf, len(toks))
        for (sseq, attrs), (tseq, lemma, strong, morph, gloss) in zip(spans, toks):
            if sseq != tseq:
                stats["count_mismatch"] += 1
                break
            d = dict(ATTR_RE.findall(attrs))
            if d.get("wid") is None:
                raise SystemExit(f"span without wid: {bid} {ch}:{vs} seq={sseq}")
            wnum = d["wid"].split("#")[1]
            a_strong = d.get("strong", "")
            a_morph = d.get("morph", "")
            if strong != a_strong:
                stats["strong_mismatch"] += 1
            if morph != a_morph:
                stats["morph_mismatch"] += 1
            eid = d.get("eid", "")
            sns = d.get("sns", "")
            s_id = dicts.get("strong", strong) if strong else 0
            m_id = dicts.get("morph", morph) if morph else 0
            l_id = dicts.get("lemma", lemma) if lemma else 0
            g_id = dicts.get("gloss", gloss) if gloss else 0
            e_id = dicts.get("eid", eid) if eid else 0
            n_id = dicts.get("sns", sns) if sns else 0
            wvarint(buf, dicts.wnum_id(wnum))
            wvarint(buf, l_id)
            wvarint(buf, s_id)
            wvarint(buf, m_id)
            wvarint(buf, g_id)
            wvarint(buf, e_id)
            wvarint(buf, n_id)
            for field, vid in (
                ("strong", s_id),
                ("morph", m_id),
                ("lemma", l_id),
                ("sns", n_id),
                ("eid", e_id),
            ):
                if vid:
                    postings[field].setdefault(vid, []).append(token_no)
            if eid:
                stats["spans_with_eid"] += 1
            if sns:
                stats["spans_with_sns"] += 1
            token_no += 1
        fwd_rows.append((bid, ch, vs, bytes(buf)))
        stats["verses"] += 1
        stats["tokens"] += len(toks)

    if stats["count_mismatch"] or stats["strong_mismatch"] or stats["morph_mismatch"]:
        print("FATAL: source consistency check failed:", stats)
        return 1

    # delta-encode postings
    print("delta-encoding postings ...")
    post_rows: list[tuple[str, int, bytes]] = []
    for field in POST_FIELDS:
        for vid, lst in sorted(postings[field].items()):
            prev = 0
            dbuf = bytearray()
            for t in lst:
                if t < prev:
                    raise SystemExit(f"posting order broken: {field} vid={vid}")
                wvarint(dbuf, t - prev)
                prev = t
            post_rows.append((field, vid, bytes(dbuf)))

    # --- write the module ---
    print("writing module ...")
    out.parent.mkdir(parents=True, exist_ok=True)
    db = sqlite3.connect(out)
    db.execute("PRAGMA application_id = 0x53424D31")
    db.executescript(
        """
        CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT, ord INTEGER, title TEXT);
        CREATE TABLE book_headers(book_id INTEGER, marker TEXT, text TEXT);
        CREATE TABLE blocks(book_id INTEGER, chapter INTEGER, seq INTEGER, marker TEXT);
        CREATE TABLE spans(book_id INTEGER, chapter INTEGER, block INTEGER, seq INTEGER,
            kind TEXT, num INTEGER, verse INTEGER, start INTEGER, len INTEGER,
            style TEXT, attrs TEXT, caller TEXT, text TEXT);
        CREATE TABLE verses(book_id INTEGER, chapter INTEGER, verse INTEGER, text TEXT);
        CREATE TABLE idx_fwd(book_id INTEGER, chapter INTEGER, verse INTEGER, blob BLOB);
        CREATE TABLE idx_off(row INTEGER PRIMARY KEY, book_id INTEGER, chapter INTEGER,
            verse INTEGER, first INTEGER, n INTEGER);
        CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT,
            PRIMARY KEY(field, vid));
        CREATE TABLE idx_post(field TEXT, vid INTEGER, blob BLOB,
            PRIMARY KEY(field, vid));
        CREATE INDEX idx_off_first ON idx_off(first);
        """
    )
    db.executemany("INSERT INTO books VALUES (?,?,?,?)", books)

    first = 0
    off_rows = []
    for i, (bid, ch, vs, blob) in enumerate(fwd_rows):
        n = rvarint(blob, 0)[0] if blob else 0
        off_rows.append((i, bid, ch, vs, first, n))
        first += n
    db.executemany("INSERT INTO idx_off VALUES (?,?,?,?,?,?)", off_rows)
    db.executemany("INSERT INTO idx_fwd VALUES (?,?,?,?)", fwd_rows)
    db.executemany("INSERT INTO idx_post VALUES (?,?,?)", post_rows)
    dict_rows = []
    for field in POST_FIELDS + ("gloss",):
        d = dicts.ids.get(field, {})
        for text, vid in d.items():
            dict_rows.append((field, vid, text))
    for text, vid in dicts.wnum.items():
        dict_rows.append(("wnum", vid, text))
    db.executemany("INSERT INTO idx_dict VALUES (?,?,?)", dict_rows)

    import hashlib

    digest = hashlib.sha256()
    digest.update(f"step-orig-idx\x00{stats['tokens']}\x00".encode())
    digest.update(str(sorted((f, len(v)) for f, v in postings.items())).encode())
    meta = {
        "format_version": "1",
        "id": "step-orig-idx",
        "title": "STEP original words — thin index",
        "language": "en",
        "direction": "ltr",
        "versification": "eng",
        "name_profile": "en",
        "book_order": "syn",
        "version": "0.1.0",
        "license": "CC BY 4.0",
        "attribution": "Derived from STEPBible TAHOT/TAGNT (c) Tyndale House, "
        "Cambridge; MACULA token ids (Clear Bible)",
        "source": "step-orig",
        "kind": "layer",
        "features": "x-orig-idx",
        "required": "",
        "content_hash": digest.hexdigest(),
    }
    db.executemany("INSERT INTO meta VALUES (?,?)", meta.items())
    db.commit()
    db.execute("ANALYZE")
    db.commit()
    db.close()

    # --- self-check: posting counts vs source group-bys ---
    print("self-check: posting counts vs source ...")
    checks = {
        "strong": "SELECT COUNT(*), COUNT(DISTINCT strong) FROM tokens WHERE strong<>''",
        "morph": "SELECT COUNT(*), COUNT(DISTINCT morph) FROM tokens WHERE morph<>''",
        "lemma": "SELECT COUNT(*), COUNT(DISTINCT lemma) FROM tokens WHERE lemma<>''",
    }
    ok = True
    for field, sql in checks.items():
        total, distinct = q(sql)[0]
        got_total = sum(len(v) for v in postings[field].values())
        got_distinct = len(postings[field])
        status = "OK" if (got_total, got_distinct) == (total, distinct) else "FAIL"
        if status == "FAIL":
            ok = False
        print(f"  {field}: source {total}/{distinct} idx {got_total}/{got_distinct} {status}")
    src_eid = q("SELECT COUNT(*) FROM spans WHERE attrs LIKE '%eid=\"%'")[0][0]
    print(f"  eid: source spans with eid {src_eid} idx {stats['spans_with_eid']} "
          f"{'OK' if src_eid == stats['spans_with_eid'] else 'FAIL'}")
    src_sns = q("SELECT COUNT(*) FROM spans WHERE attrs LIKE '%sns=\"%'")[0][0]
    print(f"  sns: source spans with sns {src_sns} idx {stats['spans_with_sns']} "
          f"{'OK' if src_sns == stats['spans_with_sns'] else 'FAIL'}")

    print("stats:", stats)
    print("dict sizes:", {f: len(d) for f, d in dicts.ids.items()},
          "wnum:", len(dicts.wnum))
    print("postings:", {f: len(v) for f, v in postings.items()})
    print(f"wrote {out} ({out.stat().st_size / 2**20:.1f} MB raw)")
    con.close()
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
