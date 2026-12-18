#!/usr/bin/env python3
"""Зонд коллизий стем-fallback алиасов (ревью 2026-12-18, находка 2).

Воспроизводимая проверка утверждения из GATE-B.md: группировка ключей
term_alias по snowball-стему (точное зеркало semantic.rs search_ranked
и step05_eval Engine.__init__): кириллические ключи — russian-стеммер,
остальные — english. Коллизия = ≥2 РАЗНЫХ ключа на один стем: тогда
стем-fallback токена может подтянуть чужой ключ, а кэп «до 2 ключей
на стем» молча отбрасывает третий и дальше.

Запуск:
  STUDYBIBLE_DATA=/home/ged300/StudyBible-data \
    python3 tools/strongs/semantic/step09_alias_stem_probe.py

Артефакт: work/strongs/semantic/report-alias-stem-probe.json
"""
import json
import os
import sqlite3
import sys
from collections import Counter, defaultdict
from pathlib import Path

DATA = Path(os.environ.get("STUDYBIBLE_DATA", "/home/ged300/StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"
MODULE = SEM / "semantic-vec.sb"


def main() -> int:
    import snowballstemmer

    st_en = snowballstemmer.stemmer("english")
    st_ru = snowballstemmer.stemmer("russian")

    db = sqlite3.connect(f"file:{MODULE}?mode=ro", uri=True)
    keys = [n for (n,) in db.execute("SELECT norm FROM term_alias")]
    print(f"ключей term_alias: {len(keys)}")

    groups: dict[str, list[str]] = defaultdict(list)
    for k in keys:
        cyr = any("а" <= c <= "я" or c == "ё" for c in k)
        st = (st_ru if cyr else st_en).stemWord(k)
        if k not in groups[st]:
            groups[st].append(k)

    sizes = Counter(len(v) for v in groups.values())
    collisions = {s: ks for s, ks in groups.items() if len(ks) >= 2}
    capped = {s: ks for s, ks in groups.items() if len(ks) >= 3}
    print(f"стемов всего: {len(groups)}")
    print("распределение размеров групп (размер → число стемов):")
    for sz in sorted(sizes):
        print(f"  {sz} ключ{'а' if sz < 5 else 'ей'}: {sizes[sz]}")
    print(f"стемов с коллизией (≥2 разных ключа): {len(collisions)}")
    print(f"стемов, где кэп 2 отбрасывает ключи (≥3): {len(capped)}")
    examples = sorted(collisions.items(), key=lambda kv: -len(kv[1]))[:15]
    if examples:
        print("примеры коллизий:")
        for s, ks in examples:
            print(f"  {s!r}: {ks}")

    report = {
        "module": str(MODULE),
        "alias_keys": len(keys),
        "stems": len(groups),
        "size_distribution": {str(k): v for k, v in sorted(sizes.items())},
        "colliding_stems": len(collisions),
        "capped_stems": len(capped),
        "collisions": {s: ks for s, ks in sorted(collisions.items())},
    }
    out = SEM / "report-alias-stem-probe.json"
    out.write_text(json.dumps(report, ensure_ascii=False, indent=1))
    print(f"-> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
