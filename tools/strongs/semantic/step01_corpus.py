#!/usr/bin/env py
"""step01_corpus.py: корпус и словарь semantic-vec (ADR 0032).

Выходы в work/strongs/semantic/:
- corpus.tsv   verse_no, book_id, chapter, verse, en_text, ru_text
  (verse_no — плотная нумерация по (books.ord, chapter, verse);
   стих 0 не входит; RU-текст синодальный, пара EN=BSB задаётся
   слоем russyn-strongs: links.ref (wid, eng) ↔ строка слоя (rsc))
- vocab.tsv    vid, term, lang, source, freq
- tmpl.tsv     vid, prefix, suffix   (шаблоны вопросов, слот {X})

Частоты (SIF) — число вхождений терма (нижний регистр, ё→е) в
склеенном нормализованном тексте корпуса соответствующего языка;
0 → default_freq.
"""

import json
import re
import sqlite3
import sys
from pathlib import Path

DATA = Path(r"D:\StudyBible-data")
OUT = DATA / "work" / "strongs" / "semantic"

EN = DATA / "modules" / "engbsb.sb"
RU = DATA / "modules" / "russyn.sb"
PAIR_LAYER = DATA / "work" / "strongs" / "layers" / "russyn-strongs.sb"
LEX_EN = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
LEX_RU = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
KNOW = DATA / "modules" / "knowledge.sb"
UBS_EN_JSON = DATA / "work" / "strongs" / "lexicon" / "ubs_domains_en.json"
UBS_RU_PY = Path(r"D:\StudyBible\tools\strongs\lexicon_ru\ubs_domains_ru.py")
PHRASES = Path(r"D:\StudyBible\tools\strongs\semantic\phrases_ru_en.txt")
TEMPLATES = Path(r"D:\StudyBible\tools\strongs\semantic\templates_ru_en.txt")


def norm(s: str) -> str:
    s = s.lower().replace("ё", "е")
    s = re.sub(r"[^\w\s]", " ", s, flags=re.UNICODE)
    return re.sub(r"\s+", " ", s).strip()


def ro(base: sqlite3.Connection) -> sqlite3.Connection:
    base.execute("PRAGMA query_only=1")
    return base


def main() -> int:
    OUT.mkdir(parents=True, exist_ok=True)
    en = sqlite3.connect(f"file:{EN}?mode=ro", uri=True)
    ru = sqlite3.connect(f"file:{RU}?mode=ro", uri=True)
    layer = sqlite3.connect(f"file:{PAIR_LAYER}?mode=ro", uri=True)

    books = en.execute("SELECT book_id, ord FROM books ORDER BY ord").fetchall()
    ord_by_bid = {b: o for b, o in books}

    # --- карта rsc → eng через слой russyn-strongs (wid → eng-стих) ---
    # books слоя — тот же каталог; wid.book = код книги в верхней раскладке,
    # поэтому ref разбираем по каталогу кодов.
    codes_by_ord = {
        o: en.execute("SELECT code FROM books WHERE book_id=?", (b,)).fetchone()[0]
        for b, o in books
    }
    catalog_ord = {}
    for b, code in en.execute("SELECT book_id, code FROM books"):
        catalog_ord[code.upper()] = b
    import re as _re

    rsc_to_eng = {}
    for bid, ch, vs, ref in layer.execute("SELECT book_id, chapter, verse, ref FROM links WHERE ref<>''"):
        m = _re.match(r"([^.]+)\.(\d+)\.(\d+)#", ref)
        if not m:
            continue
        eb = catalog_ord.get(m.group(1).upper())
        if eb is not None:
            rsc_to_eng.setdefault((bid, ch, vs), (eb, int(m.group(2)), int(m.group(3))))

    # --- корпус: пара EN(eng) ↔ RU(rsc) ---
    en_verses = {
        (b, c, v): t
        for b, c, v, t in en.execute("SELECT book_id, chapter, verse, text FROM verses WHERE verse>0")
    }
    ru_verses = {
        (b, c, v): t
        for b, c, v, t in ru.execute("SELECT book_id, chapter, verse, text FROM verses WHERE verse>0")
    }
    corpus = []  # (ord_key, bid, ch, vs, en_text, ru_text)
    # идём по русским стихам в каноническом порядке, тянем EN по карте
    ru_rows = sorted(
        ((ord_by_bid[b], c, v, b) for (b, c, v) in ru_verses),
    )
    used_eng = set()
    for o, c, v, b in ru_rows:
        pair = rsc_to_eng.get((b, c, v))
        en_text = ""
        if pair is not None and pair in en_verses:
            en_text = en_verses[pair]
            used_eng.add(pair)
        corpus.append(((o, c, v), b, c, v, en_text, ru_verses[(b, c, v)]))
    # EN-стихи без русской пары (для полноты корпуса) — в конец
    for (b, c, v), t in sorted(en_verses.items(), key=lambda kv: (ord_by_bid[kv[0][0]], kv[0][1], kv[0][2])):
        if (b, c, v) not in used_eng:
            corpus.append(((ord_by_bid[b], c, v), b, c, v, t, ""))

    with open(OUT / "corpus.tsv", "w", encoding="utf-8", newline="\n") as f:
        for i, (_k, b, c, v, et, rt) in enumerate(corpus):
            et = et.replace("\t", " ").replace("\n", " ")
            rt = rt.replace("\t", " ").replace("\n", " ")
            f.write(f"{i}\t{b}\t{c}\t{v}\t{et}\t{rt}\n")
    n_both = sum(1 for r in corpus if r[4] and r[5])
    print(f"corpus: {len(corpus)} verses (both {n_both}, en-only {sum(1 for r in corpus if r[4] and not r[5])}, ru-only {sum(1 for r in corpus if r[5] and not r[4])})")

    # --- словарь ---
    vocab = []  # (term, lang, source)
    for g, in ro(sqlite3.connect(f"file:{LEX_EN}?mode=ro", uri=True)).execute(
        "SELECT DISTINCT gloss FROM lex WHERE gloss<>''"
    ):
        vocab.append((g.strip(), "en", "gloss"))
    for g, in ro(sqlite3.connect(f"file:{LEX_RU}?mode=ro", uri=True)).execute(
        "SELECT DISTINCT gloss FROM lex WHERE gloss<>''"
    ):
        vocab.append((g.strip(), "ru", "gloss"))
    for d in json.loads(UBS_EN_JSON.read_text(encoding="utf-8")):
        # формат: список строк или [{...}] — берём строковые поля
        if isinstance(d, str):
            vocab.append((d, "en", "ubs"))
        else:
            t = d.get("label") or d.get("name") or d.get("domain")
            if t:
                vocab.append((t, "en", "ubs"))
    ns = UBS_RU_PY.read_text(encoding="utf-8")
    m = _re.search(r"DOMAIN_EN_TO_RU\s*=\s*\{(.*?)\n\}", ns, _re.S)
    if m:
        for pair in _re.findall(r'"([^"]+)"\s*:\s*"([^"]+)"', m.group(1)):
            vocab.append((pair[1], "ru", "ubs"))
    know = sqlite3.connect(f"file:{KNOW}?mode=ro", uri=True)
    for nm, in know.execute(
        "SELECT DISTINCT name FROM entity_names WHERE lang IN ('eng','ru') AND name<>''"
    ):
        vocab.append((nm.strip(), "?", "name"))
    for line in PHRASES.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line and not line.startswith("#"):
            vocab.append((line, "?", "phrase"))
    # дедуп по нормализованной форме
    seen = set()
    vocab_dedup = []
    for t, lang, src in vocab:
        k = norm(t)
        if k and k not in seen:
            seen.add(k)
            vocab_dedup.append((t, lang, src))
    print(f"vocab: raw {len(vocab)} dedup {len(vocab_dedup)}")

    # --- частоты (SIF) ---
    en_all = norm(" ".join(r[4] for r in corpus if r[4]))
    ru_all = norm(" ".join(r[5] for r in corpus if r[5]))
    rows = []
    for t, lang, src in vocab_dedup:
        k = norm(t)
        if lang == "ru":
            freq = ru_all.count(k) if len(k) > 2 else 0
        elif lang == "en":
            freq = en_all.count(k) if len(k) > 2 else 0
        else:
            freq = en_all.count(k) + ru_all.count(k)
        rows.append((t, lang, src, freq))

    with open(OUT / "vocab.tsv", "w", encoding="utf-8", newline="\n") as f:
        for i, (t, lang, src, freq) in enumerate(rows, 1):
            f.write(f"{i}\t{t}\t{lang}\t{src}\t{freq}\n")

    # --- шаблоны ---
    trows = []
    for line in TEMPLATES.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "{X}" not in line:
            continue
        prefix, suffix = line.split("{X}", 1)
        lang = "ru" if _re.search(r"[а-яА-ЯёЁ]", line) else "en"
        trows.append((line, lang))
    with open(OUT / "tmpl.tsv", "w", encoding="utf-8", newline="\n") as f:
        for i, (pat, lang) in enumerate(trows, 1):
            f.write(f"{i}\t{pat}\t{lang}\n")
    print(f"templates: {len(trows)}")
    print(f"wrote corpus.tsv / vocab.tsv / tmpl.tsv in {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
