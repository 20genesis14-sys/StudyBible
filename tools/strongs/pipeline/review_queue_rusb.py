"""Экспорт очереди strongs-review для rusb-strongs (ADR 0028).

Собирает все арбитрованные позиции (arb-a / arb-tie) + контрольные группы
(consensus, russyn-fill, aq-only) в JSON для рецензии. Стратифицированная
выборка ~450 позиций; дедупликация по (word, dsR, dsA) — один вердикт на
уникальную тройку (решение применяется ко всем её позициям).

Запись приёмов: verdicts пополняются в review-rusb-verdicts.json:
{ "<triple-key>": "L"|"R"|"B"|"N"|{"alt": "..."} }
  L = layer (A-сторона) верна, R = russyn верна, B = обе защитимы,
  N = обе неверны (alt = правильный ds).
"""

import collections
import json
import pathlib
import random
import sqlite3
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from build_ru_layers import norm_ru, tokenize_module  # noqa: E402

DATA = pathlib.Path(r"D:/StudyBible-data")
LAYER = DATA / "work" / "strongs" / "layers" / "rusb-strongs.sb"
RUSB = DATA / "work" / "strongs" / "layers" / "rusb.sb"
RUSSYN_LINKS = DATA / "work" / "strongs" / "layers" / "russyn-strongs.sb"
LEX = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
OUT = DATA / "work" / "strongs" / "layers" / "review-rusb-queue.json"

SAMPLE = {"arb-a": 200, "arb-tie": 150, "consensus": 50, "aq-fill": 50}


def main() -> None:
    _m, verses = tokenize_module(RUSB)
    lyr = sqlite3.connect(LAYER)
    links = {}
    for b, c, v, w, s, cf, fl in lyr.execute(
        "SELECT book_id,chapter,verse,word,strong,conf,flags FROM links"
    ):
        links[(b, c, v, w)] = (s, cf, fl)
    rus = sqlite3.connect(RUSSYN_LINKS)
    L1 = {(b, c, v, w): s for b, c, v, w, s in
          rus.execute("SELECT book_id,chapter,verse,word,strong FROM links")}
    le = sqlite3.connect(LEX)
    G = {k: g for k, g in le.execute("SELECT key,gloss FROM lex")}

    pool = collections.defaultdict(list)
    for (b, c, v, w), (s, cf, fl) in links.items():
        cls = ("arb-a" if "arb-a" in fl else
               "arb-tie" if "arb-tie" in fl else
               "consensus" if "consensus" in fl else "aq-fill")
        if (b, c, v) not in verses:
            continue
        pool[cls].append((b, c, v, w))

    random.seed(20261016)
    items = []
    seen_triple = {}
    for cls, want in SAMPLE.items():
        lst = pool[cls]
        random.shuffle(lst)
        taken = 0
        for b, c, v, w in lst:
            if taken >= want:
                break
            words = verses[(b, c, v)][0]
            if w >= len(words):
                continue
            nw = norm_ru(words[w])
            ds = links[(b, c, v, w)][0]
            dr = (L1.get((b, c, v, w)) or "")
            tkey = f"{nw}|{dr}|{ds}"
            items.append({
                "bcv": [b, c, v], "w": w, "word": words[w],
                "verse": " ".join(words[:40]),
                "class": cls, "layer_ds": ds, "russyn_ds": dr,
                "layer_gloss": "; ".join(f"{d}={G.get(d, '?')}" for d in ds.split()),
                "russyn_gloss": "; ".join(f"{d}={G.get(d, '?')}" for d in dr.split()),
                "triple": tkey,
                "triple_seen": tkey in seen_triple,
            })
            seen_triple[tkey] = True
            taken += 1
    OUT.write_text(json.dumps(items, ensure_ascii=False, indent=1), encoding="utf-8")
    uniq = {i["triple"] for i in items}
    print(f"queue: {len(items)} items -> {OUT}")
    print("by class:", dict(collections.Counter(i["class"] for i in items)))
    print("unique triples:", len(uniq))


if __name__ == "__main__":
    main()
