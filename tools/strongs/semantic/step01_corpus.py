#!/usr/bin/env py
"""step01_corpus.py: корпус и словарь semantic-vec (ADR 0032).

Выходы в work/strongs/semantic/:
- corpus.tsv   verse_no, book_id, chapter, verse, en_text, ru_text
  (координаты строго ENG — итерация по engbsb.verses; RU-текст
  синодальный притянут к eng-стиху через слой russyn-strongs:
  majority-vote по словесным links.ref (wid, eng); линки на v0
  (надписания Псалмов) сливаются в v=1 соответствующего псалма;
  rsc-стихи без линков — identity-fallback, счётчик в логе)
- vocab.tsv    vid, term, lang, source, freq
- tmpl.tsv     vid, prefix, suffix   (шаблоны вопросов, слот {X})

Словарь: глоссы dStrong EN+RU, домены UBS EN+RU, глоссы UBS-связок
(ubs-senses-bound.glosses_en + doms_ru), имена knowledge.sb, авторские
фразы + слова текстов корпуса с freq≥3 (закрывают OOV-темы Nave).
norm() — точный порт Rust for_search()+обвязки (NFD, ё→е,
дореформенные ѣ/і/ѳ/ѵ, финали иврита, маqaf, ς→σ, снятие диакритики).

Частоты (SIF) — число вхождений нормализованного терма в склеенном
нормализованном тексте корпуса соответствующего языка;
0 → default_freq.
"""

import os
import json
import re
import sqlite3
import sys
import unicodedata
from collections import Counter, defaultdict
from pathlib import Path

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
OUT = DATA / "work" / "strongs" / "semantic"

EN = DATA / "modules" / "engbsb.sb"
RU = DATA / "modules" / "russyn.sb"
PAIR_LAYER = DATA / "work" / "strongs" / "layers" / "russyn-strongs.sb"
LEX_EN = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
LEX_RU = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
KNOW = DATA / "modules" / "knowledge.sb"
UBS_EN_JSON = DATA / "work" / "strongs" / "lexicon" / "ubs_domains_en.json"
UBS_RU_PY = Path(r"C:\StudyBible\tools\strongs\lexicon_ru\ubs_domains_ru.py")
UBS_BOUND = DATA / "work" / "strongs" / "lexicon" / "ubs-senses-bound.json"
PHRASES = Path(r"C:\StudyBible\tools\strongs\semantic\phrases_ru_en.txt")
TEMPLATES = Path(r"C:\StudyBible\tools\strongs\semantic\templates_ru_en.txt")


def _is_combining(o: int) -> bool:
    return (
        0x0300 <= o <= 0x036F
        or 0x0483 <= o <= 0x0489
        or 0x0591 <= o <= 0x05BD
        or o == 0x05BF
        or 0x05C1 <= o <= 0x05C2
        or 0x05C4 <= o <= 0x05C5
        or o == 0x05C7
        or 0x0610 <= o <= 0x061A
        or 0x064B <= o <= 0x065F
        or o == 0x0670
        or 0x1AB0 <= o <= 0x1AFF
        or 0x1DC0 <= o <= 0x1DFF
        or 0x20D0 <= o <= 0x20FF
        or 0xFE20 <= o <= 0xFE2F
    )


def _for_search(s: str) -> str:
    """Точный порт Rust `for_search` (studybible-core/normalize.rs):
    й прячется за PUA до NFD; таблица замен (ё→е, дореформенные,
    финали иврита, маqaf→пробел, ς→σ); combining-классы снимаются;
    остальное — lowercase."""
    out = []
    for c in unicodedata.normalize("NFD", s.replace("й", "").replace("Й", "")):
        o = ord(c)
        if o == 0xAD:
            continue
        if c == "":
            out.append("й")
        elif c in "ёЁ" or c in "ѣѢ":
            out.append("е")
        elif c in "іІ" or c in "ѵѴ":
            out.append("и")
        elif c in "ѳѲ":
            out.append("ф")
        elif c == "ך":
            out.append("כ")
        elif c == "ם":
            out.append("מ")
        elif c == "ן":
            out.append("נ")
        elif c == "ף":
            out.append("פ")
        elif c == "ץ":
            out.append("צ")
        elif o == 0x05BE:
            out.append(" ")
        elif c in "ςϹ":
            out.append("σ")
        elif _is_combining(o):
            continue
        else:
            out.append(c.lower())
    return "".join(out)


def norm(s: str) -> str:
    """norm() = обвязка рантайма поверх _for_search: только alnum и
    пробелы, схлопывание. Совпадает посимвольно с semantic.rs::norm."""
    out = []
    sp = True
    for c in _for_search(s):
        if c.isalnum():
            out.append(c)
            sp = False
        elif not sp:
            out.append(" ")
            sp = True
    return "".join(out).strip()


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

    # --- карта rsc→eng через слой russyn-strongs: majority-vote по
    # словесным линкам стиха (раньше брали первый линк — надписания
    # и смешанные стихи промахивались). Линки на v0 — отдельный счёт.
    votes: dict[tuple, Counter] = defaultdict(Counter)
    v0_votes: dict[tuple, Counter] = defaultdict(Counter)
    for bid, ch, vs, ref in layer.execute("SELECT book_id, chapter, verse, ref FROM links WHERE ref<>''"):
        m = _re.match(r"([^.]+)\.(\d+)\.(\d+)#", ref)
        if not m:
            continue
        eb = catalog_ord.get(m.group(1).upper())
        if eb is None:
            continue
        tgt = (eb, int(m.group(2)), int(m.group(3)))
        (v0_votes if tgt[2] == 0 else votes)[(bid, ch, vs)][tgt] += 1
    rsc_to_eng = {k: c.most_common(1)[0][0] for k, c in votes.items()}
    rsc_to_v0 = {k: c.most_common(1)[0][0] for k, c in v0_votes.items()}

    en_verses = {
        (b, c, v): t
        for b, c, v, t in en.execute("SELECT book_id, chapter, verse, text FROM verses WHERE verse>0")
    }
    ru_verses = {
        (b, c, v): t
        for b, c, v, t in ru.execute("SELECT book_id, chapter, verse, text FROM verses WHERE verse>0")
    }

    # инверсия: eng-стих → список rsc-стихов (слитые стихи бывают)
    eng_from_rsc: dict[tuple, list] = defaultdict(list)
    for rkey, ekey in rsc_to_eng.items():
        eng_from_rsc[ekey].append(rkey)
    # надписания: rsc-стихи, голосующие ТОЛЬКО на eng (b,ch,0) → eng (b,ch,1)
    # (стихи с v0∩v>0 голосами идут по majority — иначе их RU-текст
    # попадал бы и в надписание, и в свой стих одновременно)
    sup: dict[tuple, list] = defaultdict(list)
    for rkey, ekey in rsc_to_v0.items():
        if rkey not in rsc_to_eng:
            sup[(ekey[0], ekey[1])].append(rkey)
    # rsc-стихи совсем без линков — identity-fallback (редкость; счёт в лог)
    n_fallback = 0
    for rkey in ru_verses:
        if rkey not in rsc_to_eng and rkey not in rsc_to_v0:
            if rkey in en_verses:
                eng_from_rsc[rkey].append(rkey)
            n_fallback += 1

    # --- корпус: строго eng-координаты, итерация по engbsb.verses ---
    corpus = []  # (ord_key, bid, ch, vs, en_text, ru_text)
    en_rows = sorted((ord_by_bid[b], c, v, b) for (b, c, v) in en_verses)
    n_sup = 0
    for o, c, v, b in en_rows:
        parts = []
        if v == 1:
            heads = sorted(sup.get((b, c), []))
            parts += [ru_verses[rk] for rk in heads if rk in ru_verses]
            n_sup += len(heads)
        parts += [
            ru_verses[rk]
            for rk in sorted(eng_from_rsc.get((b, c, v), []))
            if rk in ru_verses
        ]
        corpus.append(((o, c, v), b, c, v, en_verses[(b, c, v)], " ".join(parts)))

    with open(OUT / "corpus.tsv", "w", encoding="utf-8", newline="\n") as f:
        for i, (_k, b, c, v, et, rt) in enumerate(corpus):
            et = et.replace("\t", " ").replace("\n", " ")
            rt = rt.replace("\t", " ").replace("\n", " ")
            f.write(f"{i}\t{b}\t{c}\t{v}\t{et}\t{rt}\n")
    n_paired = sum(1 for r in corpus if r[5])
    print(
        f"corpus: {len(corpus)} eng verses (paired {n_paired}, en-only "
        f"{len(corpus) - n_paired}, superscription merged {n_sup}, "
        f"rsc fallback {n_fallback}, rsc consumed "
        f"{sum(len(v) for v in eng_from_rsc.values())}/{len(ru_verses)})"
    )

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
    # UBS-связки: глоссы смыслов + русские домены (OOV-покрытие тем)
    bound = json.loads(UBS_BOUND.read_text(encoding="utf-8"))
    for senses in bound.values():
        for sn in senses:
            for g in sn.get("glosses_en") or []:
                vocab.append((g, "en", "ubs"))
            for d in sn.get("doms_ru") or []:
                vocab.append((d, "ru", "ubs"))
    # слова текстов корпуса с freq≥3 — закрывают словарные дыры
    # (alien, arrest, adder…), формы без стемминга ловит префикс/term_stem
    cnt_en: Counter = Counter()
    cnt_ru: Counter = Counter()
    for r in corpus:
        for t in norm(r[4]).split():
            if len(t) >= 3:
                cnt_en[t] += 1
        if len(r) > 5:
            for t in norm(r[5]).split():
                if len(t) >= 3:
                    cnt_ru[t] += 1
    for w, f in cnt_en.items():
        if f >= 3:
            vocab.append((w, "en", "text"))
    for w, f in cnt_ru.items():
        if f >= 3:
            vocab.append((w, "ru", "text"))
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
            # \n/\t внутри термина (UBS-глоссы с переносами) ломают TSV —
            # строка-продолжение потом съедает колонки в step03
            t = t.replace("\n", " ").replace("\t", " ").strip()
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
