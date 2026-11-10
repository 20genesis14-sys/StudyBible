#!/usr/bin/env py
"""step02c_lexvocab.py: расширение vocab.tsv терминами из тематических и
конкордансных источников (PLAN-semantic-vec-repair, шаг 10.3).

Зачем: 174/1499 тем Nave написаны по лексике KJV (1611) и отсутствуют в
BSB-словаре (bishop, apothecary, adder, charity, publican, palsy, kine,
unicorn...), а абстрактные темы (atheism, abstinence, betrothal) не имели
словарной статьи вовсе. Новые термины получают vid, а их векторы
синтезируются на сборке (step03) как mean(pv[vnos]) из собственных
post_topic — БЕЗ перекодирования трансформером.

Источники (все локальные, C:\\StudyBible-data):
- sources/strongs/dict-themes/*.zip        — Dictionary of Bible Themes
- sources/strongs/aquifer-obd/*.zip        — Tyndale OBD (EN + RU)
- sources/strongs/biblica-keyterms/*.zip   — Biblica key terms (EN + RU)
- sources/eng-kjv2006/*.usfm               — лексика KJV (>=2 стихов)
- lexicon/strongs-step.sb / -ru.sb, lex_def corpus-en/corpus-ru —
  конкорданция переводов по ключам Стронга

Выход: vocab.tsv (дописанные строки в конец, прежние vid не двигаются).
Далее: `cargo run --bin stem_dump < vocab.tsv > stems_rust.tsv`,
затем step03b (постинги) и step03 (модуль; синтез векторов).
"""

import json
import re
import sqlite3
import sys
import zipfile
from pathlib import Path

DATA = Path(r"C:\StudyBible-data")
SEM = DATA / "work" / "strongs" / "semantic"
SRC_STRONGS = DATA / "sources" / "strongs"
KJV_DIR = DATA / "sources" / "eng-kjv2006"
ASV_DIR = DATA / "sources" / "strongs" / "asv-bible" / "usx-english-only"
LEX = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
LEX_RU = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
EN = DATA / "modules" / "engbsb.sb"

sys.path.insert(0, str(Path(__file__).parent))
from step01_corpus import norm  # единая нормализация

STOP = {
    "to", "the", "of", "a", "an", "in", "on", "for", "by", "with",
    "and", "or", "is", "be", "that", "who", "whom", "as", "at",
    "from", "into", "unto", "upon", "one", "any", "some", "his", "her",
}


def cyr(s: str) -> bool:
    return any("а" <= c <= "я" or c == "ё" for c in s)


def titles_from_zip(zpath: Path) -> list[str]:
    """Заголовки статей из Aquifer/Dictionary zip (json/*.content.json)."""
    out = []
    if not zpath.exists():
        return out
    with zipfile.ZipFile(zpath) as z:
        for nm in z.namelist():
            if not nm.endswith(".content.json"):
                continue
            try:
                items = json.loads(z.read(nm).decode("utf-8"))
            except (json.JSONDecodeError, UnicodeDecodeError):
                continue
            for it in items:
                t = it.get("title") or ""
                t = re.sub(r"^\d+:\s*", "", t)      # dict-themes: «1015: God»
                t = re.sub(r"\s*\(.*?\)\s*$", "", t)  # «Baal (Idol)»
                t = t.strip()
                if t:
                    out.append(t)
    return out


def kjv_words() -> dict[str, int]:
    """Слово -> число стихов KJV (лексика 1611 вне BSB)."""
    en = sqlite3.connect(f"file:{EN}?mode=ro", uri=True)
    bid_of_code = {c.upper(): b for b, c in en.execute("SELECT book_id, code FROM books")}
    en.close()
    cnt: dict[str, int] = {}
    if not KJV_DIR.exists():
        return cnt
    for fp in sorted(KJV_DIR.glob("*.usfm")):
        m = re.match(r"\d+-([A-Z0-9]+)eng-kjv", fp.name)
        bid = bid_of_code.get(m.group(1)) if m else None
        if bid is None:
            continue
        for ln in fp.open(encoding="utf-8", errors="replace"):
            if not ln.startswith("\\v "):
                continue
            txt = re.sub(r"\\f.*?\\f\*", " ", ln)
            txt = re.sub(r"\\add\*?", " ", txt)
            txt = re.sub(r"\\[a-z0-9]+\*?", " ", txt)
            txt = re.sub(r"\|strong=\"[^\"]*\"", " ", txt)
            for w in set(norm(txt).split()):
                if len(w) >= 2 and w not in STOP:
                    cnt[w] = cnt.get(w, 0) + 1
    return cnt


def concordance_words(path: Path, src: str, min_n: int = 2) -> dict[str, int]:
    """Слова конкорданции переводов: «word (n)» -> n (сумма по ключам)."""
    out: dict[str, int] = {}
    if not path.exists():
        return out
    db = sqlite3.connect(f"file:{path}?mode=ro", uri=True)
    for (d,) in db.execute("SELECT def FROM lex_def WHERE def_source=?", (src,)):
        if not d:
            continue
        for m in re.finditer(r"([^\W\d_][^\W\d_'\- ]*)\s*\((\d+)\)", d):
            w = norm(m.group(1))
            n = int(m.group(2))
            if len(w) >= 2 and w not in STOP and n >= min_n:
                out[w] = out.get(w, 0) + n
    db.close()
    return out


def main() -> int:
    rows = []
    for ln in (SEM / "vocab.tsv").open(encoding="utf-8"):
        rows.append(ln.rstrip("\n").split("\t"))
    have = {norm(r[1]) for r in rows if len(r) > 1 and r[1]}
    base = len(rows)
    print(f"vocab: {base} терминов", flush=True)

    # кандидаты: (термин, src, freq)
    cands: dict[str, tuple[str, int]] = {}

    def add(term: str, src: str, freq: int = 1) -> None:
        n = norm(term)
        if not n or n in have or n in cands:
            return
        # фразы — целиком; для длинных заголовков добавляем и слова
        cands[n] = (src, freq)
        if len(n.split()) > 1:
            for w in n.split():
                if len(w) >= 3 and w not in STOP and w not in have and w not in cands:
                    cands[w] = (src, 1)

    # 1. тематические словари (EN)
    n_th = 0
    for t in titles_from_zip(SRC_STRONGS / "dict-themes" / "English-json.zip"):
        add(t, "theme")
        n_th += 1
    print(f"  dict-themes заголовков: {n_th}", flush=True)

    # 2. Aquifer OBD + Biblica keyterms (EN + RU)
    n_obd = 0
    for zp in [
        SRC_STRONGS / "aquifer-obd" / "English-json.zip",
        SRC_STRONGS / "aquifer-obd" / "Russian-json.zip",
        SRC_STRONGS / "biblica-keyterms" / "English-json.zip",
        SRC_STRONGS / "biblica-keyterms" / "Russian-json.zip",
    ]:
        ts = titles_from_zip(zp)
        for t in ts:
            add(t, "obd")
        n_obd += len(ts)
    print(f"  aquifer/biblica заголовков: {n_obd}", flush=True)

    # 3. лексика KJV (>=1 стих — шаг 11.4: гапаксы вроде backbiting/
    # backbiters/apothecary встречаются ровно раз и несут темы Nave)
    kw = kjv_words()
    n_kjv = 0
    for w, c in kw.items():
        if c >= 1:
            add(w, "kjv", c)
            n_kjv += 1
    print(f"  KJV слов (>=1 стих): {n_kjv}, уникальных: {len(kw)}", flush=True)

    # 3b. лексика ASV-1901 (американская орфография Nave: ax, armor,
    # favor, honor, labor, neighbor, savor, vapor — в KJV они -our/axe)
    n_asv = 0
    if ASV_DIR.exists():
        aw: dict[str, int] = {}
        for fp in sorted(ASV_DIR.glob("*.usx")):
            txt = fp.read_text(encoding="utf-8", errors="replace")
            txt = re.sub(r"<[^>]+>", " ", txt)
            for w in set(norm(txt).split()):
                if len(w) >= 2 and w not in STOP:
                    aw[w] = aw.get(w, 0) + 1
        for w, c in aw.items():
            if c >= 2:
                add(w, "asv", c)
                n_asv += 1
        print(f"  ASV слов (>=2): {n_asv}, уникальных: {len(aw)}", flush=True)

    # 4. конкорданция переводов по ключам Стронга
    ce = concordance_words(LEX, "corpus-en")
    for w, c in ce.items():
        add(w, "conc", c)
    cru = concordance_words(LEX_RU, "corpus-ru")
    for w, c in cru.items():
        add(w, "conc", c)
    print(f"  corpus-en слов: {len(ce)}, corpus-ru слов: {len(cru)}", flush=True)

    # 5. орфографические варианты UK↔US (шаг 11.4): Nave пишет по-американски
    # (ax, honor, favor, labor, vapor, savior), KJV/BSB — по-британски
    # (axe, honour, favour, labour, vapour, saviour). Вариант получает
    # свой vid, а постинги подтягиваются алиасом на сборке (step03b).
    def variants(w: str) -> list[str]:
        out = []
        if w.endswith("our"):
            out.append(w[:-3] + "or")          # favour->favor, saviour->savior
        if w.endswith("or"):
            out.append(w[:-2] + "our")          # favor->favour
        if w.endswith("ise"):
            out.append(w[:-3] + "ize")
        if w.endswith("ize"):
            out.append(w[:-3] + "ise")
        for a, b in (
            ("axe", "ax"), ("shew", "show"), ("judgement", "judgment"),
            ("worshipping", "worshiping"), ("counsellor", "counselor"),
            ("travelling", "traveling"), ("jeweller", "jeweler"),
            ("colours", "colors"), ("colour", "color"),
        ):
            if w == a:
                out.append(b)
            elif w == b:
                out.append(a)
        return out

    n_var = 0
    for w in list(have | set(cands)):
        for v in variants(w):
            if v not in have and v not in cands:
                cands[v] = ("var", 1)
                n_var += 1
    print(f"  орфографических вариантов: {n_var}", flush=True)

    # запись: vid продолжает нумерацию, lang по письменности
    added = 0
    with (SEM / "vocab.tsv").open("a", encoding="utf-8", newline="\n") as f:
        for n, (src, freq) in sorted(cands.items(), key=lambda kv: kv[0]):
            vid = base + added + 1
            lang = "ru" if cyr(n) else "en"
            f.write(f"{vid}\t{n}\t{lang}\t{src}\t{freq}\n")
            added += 1
    print(f"добавлено: {added} -> vocab {base + added}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
