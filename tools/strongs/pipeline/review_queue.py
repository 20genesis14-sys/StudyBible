"""Универсальный экспорт очереди strongs-review (ADR 0029).

Параметризованная версия review_queue_rusb.py для любого слоя:
  --layer    слой .sb со связями (обяз.)
  --module   модуль .sb с текстом (обяз.)
  --baseline слой .sb-базис для сравнения (опц.; пусто → только классы слоя)
  --out      куда писать JSON (умолч.: review-<layer>-queue.json рядом)
  --sample   "cls:N,cls:N" — размеры выборки по классам
  --seed     сид перемешивания

Классы берутся из flags связи: первый тег из CLASSES или 'other'.
triple = "norm_word|ds_baseline|ds_layer" — вердикт на тройку
применяется ко всем её позициям (см. adjudicate_rusb.load_verdicts).
"""

import argparse
import collections
import json
import pathlib
import random
import sqlite3
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from build_ru_layers import norm_ru, tokenize_module  # noqa: E402

DATA = pathlib.Path(r"C:/StudyBible-data")
LEX = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
CLASSES = ("arb-bsb-A", "arb-bsb-R", "arb-bsb-tie",
           "arb-a", "arb-tie", "consensus", "aq-only", "russyn-fill",
           "patched", "extra-ds", "tr-var")


def norm_word(w: str, lang: str) -> str:
    if lang == "ru":
        return norm_ru(w)
    return w.lower().strip(".,;:!?\"'()[]—–")  # en/прочие — нижний регистр


def classify(flags: str) -> str:
    for c in CLASSES:
        if c in flags:
            return c
    return "other"


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--layer", required=True)
    ap.add_argument("--module", required=True)
    ap.add_argument("--baseline", default=None)
    ap.add_argument("--out", default=None)
    ap.add_argument("--sample", default="arb-a:200,arb-tie:150,consensus:50,other:50")
    ap.add_argument("--seed", type=int, default=20261016)
    ap.add_argument("--lang", default="ru", help="язык модуля (нормализация triple)")
    args = ap.parse_args()

    layer_p, mod_p = pathlib.Path(args.layer), pathlib.Path(args.module)
    _m, verses = tokenize_module(mod_p)
    lyr = sqlite3.connect(layer_p)
    links = {(b, c, v, w): (s, cf, fl) for b, c, v, w, s, cf, fl in
             lyr.execute(
                 "SELECT book_id,chapter,verse,word,strong,conf,flags FROM links")}
    L1 = {}
    if args.baseline:
        rus = sqlite3.connect(args.baseline)
        L1 = {(b, c, v, w): s for b, c, v, w, s in rus.execute(
            "SELECT book_id,chapter,verse,word,strong FROM links")}
    le = sqlite3.connect(LEX)
    G = {k: g for k, g in le.execute("SELECT key,gloss FROM lex")}

    pool = collections.defaultdict(list)
    for (b, c, v, w), (s, cf, fl) in links.items():
        if (b, c, v) in verses:
            pool[classify(fl)].append((b, c, v, w))

    want = dict(p.split(":") for p in args.sample.split(","))
    random.seed(args.seed)
    items, seen = [], {}
    for cls, n in want.items():
        lst = pool.get(cls, [])
        random.shuffle(lst)
        taken = 0
        for b, c, v, w in lst:
            if taken >= int(n):
                break
            words = verses[(b, c, v)][0]
            if w >= len(words):
                continue
            nw = norm_word(words[w], args.lang)
            ds = links[(b, c, v, w)][0]
            dr = L1.get((b, c, v, w), "")
            tkey = f"{nw}|{dr}|{ds}"
            items.append({
                "bcv": [b, c, v], "w": w, "word": words[w],
                "verse": " ".join(words[:40]),
                "class": cls, "layer_ds": ds, "baseline_ds": dr,
                "layer_gloss": "; ".join(
                    f"{d}={G.get(d, '?')}" for d in ds.split()),
                "baseline_gloss": "; ".join(
                    f"{d}={G.get(d, '?')}" for d in dr.split()),
                "triple": tkey, "triple_seen": tkey in seen,
            })
            seen[tkey] = True
            taken += 1

    out = pathlib.Path(args.out) if args.out else \
        layer_p.with_name(f"review-{layer_p.stem}-queue.json")
    out.write_text(json.dumps(items, ensure_ascii=False, indent=1),
                   encoding="utf-8")
    print(f"queue: {len(items)} items -> {out}")
    print("by class:", dict(collections.Counter(i["class"] for i in items)))
    print("unique triples:", len({i["triple"] for i in items}))


if __name__ == "__main__":
    main()
