"""Арбитраж engbsb-strongs (Clear-Bible) vs bsb_tables (нативный BSB).

`engbsb-strongs.diffs.tsv` каталогизирует 8 482 позиции, где корень
слоя расходится с bsb_tables:  `b.c.v.w<TAB>classic_bsb<TAB>ds_layer`.
Сторона A = слой (Clear-Bible), сторона B = bsb_tables classic
код → dStrong через priors_en.classic_to_dstrongs.

Улики (упрощённый арбитр ADR 0028 для английского):
  supp   — слово в word_priors кода стороны (lex=2 / stem=1 / none=0);
  func   — служебное слово совместимо с кодом (FUNC_ENG_TO_CODES);
  pos    — грубая часть речи (-ed/-ing/-s → V; the/a → T ...);
  одинаковый классический корень (norm_classic совпадает) → B — это
  суб-кодовое уточнение того же лексема, не конфликт.

`--build` переписывает слой; без него — только статистика и примеры.
"""

import argparse
import collections
import json
import pathlib
import re
import sqlite3
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from priors import norm_classic, stem_en  # noqa: E402
from contour1 import AUX_ENG_WORDS, FUNC_ENG_TO_CODES  # noqa: E402
from build_ru_layers import tokenize_module  # noqa: E402

DATA = pathlib.Path(r"C:/StudyBible-data")
LAYER = DATA / "work" / "strongs" / "layers" / "engbsb-strongs.sb"
BSB_SB = DATA / "modules" / "engbsb.sb"
DIFFS = DATA / "work" / "strongs" / "layers" / "engbsb-strongs.diffs.tsv"
PRIORS = DATA / "work" / "strongs" / "pipeline" / "priors_en.json"
VERDICTS = DATA / "work" / "strongs" / "layers" / "review-bsb-verdicts.json"

RE_V = re.compile(r"(ed|ing|s|es|eth)$")


def norm_en(w: str) -> str:
    return w.lower().strip(".,;:!?\"'()[]—–’“”")


def en_pos(w: str) -> set[str]:
    wl = norm_en(w)
    if wl in AUX_ENG_WORDS or wl in FUNC_ENG_TO_CODES:
        return {"AUX"}
    if len(wl) >= 5 and RE_V.search(wl):
        return {"V", "N"}
    return {"N", "V", "A"}


def load_priors() -> tuple[dict[str, dict[str, int]], dict[str, set[str]]]:
    """word -> {ds: count} и ds -> {stems} из priors_en.word_priors."""
    p = json.loads(PRIORS.read_text(encoding="utf-8"))
    w2d: dict[str, dict[str, int]] = collections.defaultdict(dict)
    d2s: dict[str, set[str]] = collections.defaultdict(set)
    for side in ("OT", "NT"):
        for w, lst in p["word_priors"].get(side, {}).items():
            st = stem_en(w)
            for ds, c in lst:
                if c > w2d[w].get(ds, 0):
                    w2d[w][ds] = c
                if c >= 3:
                    d2s[ds].add(st)
    return w2d, d2s


def supp(word: str, ds_list: list[str], wp, d2s) -> int:
    wl = norm_en(word)
    lvl = 0
    for d in ds_list:
        if wp.get(wl, {}).get(d):
            lvl = 2
    if lvl == 0 and wl not in AUX_ENG_WORDS:
        st = stem_en(wl)
        if any(st in d2s.get(d, ()) for d in ds_list):
            lvl = 1
    if lvl == 0 and wl in FUNC_ENG_TO_CODES:
        if any(d in FUNC_ENG_TO_CODES[wl] or d.startswith(("H9", "G3588"))
               for d in ds_list):
            lvl = 1
    return lvl


LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
ORIG_SB = DATA / "work" / "strongs" / "orig" / "step-orig.sb"


def verse_ds_map() -> dict[tuple, dict[str, list[str]]]:
    """(b,c,v) -> {classic -> [exact dStrong]} из step-orig."""
    from build_ru_layers import load_orig_with_mid
    orig, _mid = load_orig_with_mid()
    out: dict[tuple, dict[str, list[str]]] = collections.defaultdict(
        lambda: collections.defaultdict(list))
    for (b, c, v), cands in orig.items():
        for cd in cands:
            for d in cd.dstrongs:
                cl = norm_classic(d)
                if cl and d not in out[(b, c, v)][cl]:
                    out[(b, c, v)][cl].append(d)
    return out


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--build", action="store_true")
    args = ap.parse_args()

    _m, verses = tokenize_module(BSB_SB)
    pri = json.loads(PRIORS.read_text(encoding="utf-8"))
    c2d = pri["classic_to_dstrongs"]
    wp, d2s = load_priors()
    ledb = sqlite3.connect(LEX_SB)
    base_of = {k: b for k, b in ledb.execute("SELECT key,base FROM lex")}
    vds = verse_ds_map()
    verdicts = json.loads(VERDICTS.read_text(encoding="utf-8")) \
        if VERDICTS.exists() else {}

    db = sqlite3.connect(LAYER)
    links = {(b, c, v, w): (s, cf, fl) for b, c, v, w, s, cf, fl in
             db.execute("SELECT book_id,chapter,verse,word,strong,conf,flags"
                        " FROM links")}

    wins = collections.Counter()
    rows_out = []
    ex = []
    for line in DIFFS.read_text(encoding="utf-8").splitlines():
        pos, cl_b, ds_a = line.split("\t")
        b, c, v, w = (int(x) for x in pos.split("."))
        ds_b = c2d.get(cl_b, [cl_b])
        kk = (b, c, v, w)
        if kk not in links:
            continue
        words = verses.get((b, c, v), ([],))[0]
        word = words[w] if w < len(words) else ""
        nw = norm_en(word)
        # тройка для вердиктов: word|dsB(bsb)|dsA(layer)
        tkey = f"{nw}|{' '.join(ds_b)}|{ds_a}"
        vd = verdicts.get(tkey)
        a_list = links[kk][0].split()
        # тот же лексем (lex.base): суб-кодовый вариант, не конфликт
        baseA = {base_of.get(d, d) for d in a_list}
        baseB = {base_of.get(d, d) for d in ds_b}
        if baseA & baseB and not vd:
            wins["samelex"] += 1
            continue
        # точный dStrong для B-стороны: через mid-кандидатов стиха
        exact_b = vds.get((b, c, v), {}).get(cl_b) or ds_b
        if vd:
            who = {"L": "A", "B": "TIE", "R": "B", "N": "NONE"}[vd]
        else:
            sA, sB = supp(word, a_list, wp, d2s), supp(word, exact_b, wp, d2s)
            if sA != sB:
                who = "A" if sA > sB else "B"
            else:
                who = "TIE"
        wins[who] += 1
        if vd or who != "A":
            ex.append((pos, word, ds_a, exact_b, who, vd or ""))
        if who == "NONE":
            rows_out.append((b, c, v, w, None))
        elif who in ("B", "TIE"):
            # рецензия ADR 0029: на ничьих базис (bsb_tables) верен ~68 %
            rows_out.append((b, c, v, w,
                             (" ".join(exact_b), 8, "head,arb-bsb-R"
                              if who == "B" else "head,arb-bsb-tie")))
        elif who == "A" and vd == "L":
            rows_out.append((b, c, v, w, (ds_a, 9, "head,arb-bsb-A")))

    print("wins:", dict(wins))
    for e in ex[:40]:
        print(e)

    if args.build:
        for b, c, v, w, upd in rows_out:
            if upd is None:
                db.execute("DELETE FROM links WHERE book_id=? AND chapter=?"
                           " AND verse=? AND word=?", (b, c, v, w))
            else:
                db.execute(
                    "UPDATE links SET strong=?, conf=?, flags=? WHERE "
                    "book_id=? AND chapter=? AND verse=? AND word=?",
                    (upd[0], upd[1], upd[2], b, c, v, w))
        db.commit()
        print("patched:", len(rows_out))


if __name__ == "__main__":
    main()
