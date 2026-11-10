"""Пост-проход extra-ds / tr-var (ADR 0029): ds вне mid-набора стиха.

Для каждой связи слоя проверяет, что все её dStrong входят в набор
кандидатов стиха в step-orig (учитывая versification модуля и
verse_map.json rsc↔eng).

Режимы:
  --layer X.sb --module Y.sb        → ds вне набора → флаг `extra-ds`,
                                      conf = min(conf, 7)
  --tr                              → то же, но флаг `tr-var` и БЕЗ
                                      штрафа conf (текстуальная база
                                      TR vs critical — сигнал, не ошибка)

Идемпотентно: флаги не дублируются. Пишется прямо в файл слоя.
"""

import argparse
import collections
import json
import pathlib
import sqlite3
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from build_ru_layers import (  # noqa: E402
    build_rsc_to_eng,
    get_orig_cands_for_verse,
    load_orig_with_mid,
    tokenize_module,
)

DATA = pathlib.Path(r"C:/StudyBible-data")
VERSE_MAP = DATA / "work" / "strongs" / "measure" / "verse_map.json"


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--layer", required=True)
    ap.add_argument("--module", required=True)
    ap.add_argument("--tr", action="store_true")
    args = ap.parse_args()
    flag = "tr-var" if args.tr else "extra-ds"

    meta, verses = tokenize_module(args.module)
    vers = meta.get("versification", "eng")
    orig, _mid_map = load_orig_with_mid()
    r2e = build_rsc_to_eng(json.loads(VERSE_MAP.read_text(encoding="utf-8")))

    db = sqlite3.connect(args.layer)
    rows = [(b, c, v, w, s, cf, fl) for b, c, v, w, s, cf, fl in db.execute(
        "SELECT book_id,chapter,verse,word,strong,conf,flags FROM links")]
    stats = collections.Counter()
    changed = []
    for b, c, v, w, s, cf, fl in rows:
        if flag in fl or not s:
            continue
        if (b, c, v) not in verses:
            continue
        cands = get_orig_cands_for_verse(orig, r2e, vers, b, c, v)
        vds = {d for cd in cands for d in cd.dstrongs}
        if not vds:
            stats["no-cands"] += 1
            continue
        if set(s.split()) <= vds:
            continue
        stats[flag] += 1
        ncf = cf if args.tr else min(cf, 7)
        changed.append((b, c, v, w, ncf, fl + f",{flag}"))

    db.executemany(
        "UPDATE links SET conf=?, flags=? "
        "WHERE book_id=? AND chapter=? AND verse=? AND word=?",
        [(cf, fl, b, c, v, w) for b, c, v, w, cf, fl in changed],
    )
    db.commit()
    print(f"{args.layer}: {dict(stats)} of {len(rows)} links, "
          f"flagged {len(changed)}")


if __name__ == "__main__":
    main()
