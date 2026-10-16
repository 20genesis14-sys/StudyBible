"""Корпусные строки использования для английского лексикона (ADR 0029).

Симметрично русской ветке: сканирует слои переводов и пишет:
1. bucket'ы редакций в priors_en.json:
   `dstrong_bsb_en` (engbsb-strongs.sb) и `dstrong_kjv_en`
   (eng-kjv2006-strongs.sb) — top-8 форм, только head + conf>=9;
2. строки lex_def `def_source='corpus-en'` в strongs-step.sb:
   «Usage (BSB): … / Usage (KJV): …».

Идемпотентно: старые corpus-en строки удаляются перед вставкой.
"""

import argparse
import collections
import json
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
REPO = Path("D:/StudyBible")
LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
PRIORS = DATA / "work" / "strongs" / "pipeline" / "priors_en.json"
LAYERS = DATA / "work" / "strongs" / "layers"
MODULES = DATA / "modules"

sys.path.insert(0, str(REPO / "tools" / "strongs" / "pipeline"))
from contour1 import AUX_ENG_WORDS  # noqa: E402
from build_ru_layers import tokenize_module  # noqa: E402

MIN_CONF = 9
STOP = {"’s", "s"} | AUX_ENG_WORDS


def norm_en(w: str) -> str:
    return w.lower().strip(".,;:!?\"'()[]—–’“”")


def scan(layer_sb: Path, module_sb: Path) -> dict[str, collections.Counter]:
    _m, verses = tokenize_module(module_sb)
    wmap = {(b, c, v, i): w for (b, c, v), (ws, _s) in verses.items()
            for i, w in enumerate(ws)}
    out: dict[str, collections.Counter] = collections.defaultdict(collections.Counter)
    con = sqlite3.connect(layer_sb)
    for b, c, v, w, s, cf, fl in con.execute(
        "SELECT book_id,chapter,verse,word,strong,conf,flags FROM links"
    ):
        if cf < MIN_CONF or "head" not in fl or not s:
            continue
        w0 = wmap.get((b, c, v, w))
        if not w0:
            continue
        wn = norm_en(w0)
        if wn in STOP or len(wn) < 2:
            continue
        for d in s.split():
            if not d.startswith("H9"):
                out[d][wn] += 1
    con.close()
    return out


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--no-lex", action="store_true",
                    help="только обновить priors_en.json")
    args = ap.parse_args()

    bsb = scan(LAYERS / "engbsb-strongs.sb", MODULES / "engbsb.sb")
    kjv = scan(LAYERS / "eng-kjv2006-strongs.sb",
               MODULES / "eng-kjv2006.sb")
    print(f"bsb keys={len(bsb)}  kjv keys={len(kjv)}")

    pri = json.loads(PRIORS.read_text(encoding="utf-8"))
    pri["dstrong_bsb_en"] = {k: c.most_common(8) for k, c in bsb.items()}
    pri["dstrong_kjv_en"] = {k: c.most_common(8) for k, c in kjv.items()}
    PRIORS.write_text(json.dumps(pri, ensure_ascii=False), encoding="utf-8")
    print("priors_en.json updated")

    if args.no_lex:
        return
    con = sqlite3.connect(LEX_SB)
    con.execute("DELETE FROM lex_def WHERE def_source='corpus-en'")
    keys = set(bsb) | set(kjv)
    ins = []
    for k in sorted(keys):
        parts = []
        if bsb.get(k):
            parts.append("Usage (BSB): " + ", ".join(
                f"{w} ({c})" for w, c in bsb[k].most_common(6)) + ".")
        if kjv.get(k):
            parts.append("Usage (KJV): " + ", ".join(
                f"{w} ({c})" for w, c in kjv[k].most_common(6)) + ".")
        ins.append((k, "en", "\n".join(parts), "corpus-en",
                    "CC BY-SA 4.0", 10, "", "auto"))
    con.executemany("INSERT INTO lex_def VALUES(?,?,?,?,?,?,?,?)", ins)
    con.commit()
    print(f"corpus-en rows: {len(ins)}")


if __name__ == "__main__":
    main()
