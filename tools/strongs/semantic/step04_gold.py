#!/usr/bin/env py
"""step04_gold.py: золото eval из Nave's Topical Bible (public domain).

Вход : sources/topical/nave-parsed.json (basokant/nave, Nave's 1897)
       + work/strongs/semantic/semantic-vec.sb (off_verse)
Выход: work/strongs/semantic/eval_topics.tsv
       title \t n_gold \t verse_no,verse_no,…

OSIS-ссылки раскрываются в отдельные стихи (диапазоны, целые главы) и
мапятся на verse_no корпуса через off_verse (координаты eng).
Темы без стихов в корпусе пропускаются.
"""

import os
import json
import re
import sqlite3
import sys
from pathlib import Path

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
NAVE = DATA / "sources" / "topical" / "nave-parsed.json"
IDX = DATA / "work" / "strongs" / "semantic" / "semantic-vec.sb"
OUT = DATA / "work" / "strongs" / "semantic" / "eval_topics.tsv"


def main() -> int:
    ic = sqlite3.connect(f"file:{IDX}?mode=ro", uri=True)
    vno_of = {
        (b, c, v): n
        for n, b, c, v in ic.execute(
            "SELECT verse_no, book_id, chapter, verse FROM off_verse"
        )
    }
    osis_by_bid = dict(ic.execute("SELECT book_id, code FROM books"))
    # osis-имена Nave (Exod, 1Chr…) → book_id: по osis-колонке каталога
    import csv

    books_tsv = Path(r"C:\StudyBible\data\profiles\books.tsv")
    bid_by_osis = {}
    with books_tsv.open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f, delimiter="\t"):
            if row.get("order_list", "").strip().isdigit():
                bid_by_osis[row["osis"].lower()] = int(row["order_list"])

    def verse_refs(s: str):
        """'Exod.6.16-Exod.6.20' | '1Chr.24' → [(bid, ch, vs), …]"""
        s = s.strip()
        if not s:
            return []
        if "-" in s:
            a, b = s.split("-", 1)
        else:
            a, b = s, s
        def parse(ref):
            m = re.match(r"^([A-Za-z0-9]+)\.(\d+)(?:\.(\d+))?$", ref.strip())
            if not m:
                return None
            bid = bid_by_osis.get(m.group(1).lower())
            if bid is None:
                return None
            ch = int(m.group(2))
            vs = int(m.group(3)) if m.group(3) else None
            return bid, ch, vs
        pa, pb = parse(a), parse(b)
        if pa is None or pb is None:
            return []
        (b1, c1, v1), (b2, c2, v2) = pa, pb
        if b1 != b2:
            return []
        if v1 is None or v2 is None:  # целая глава(ы)
            out = []
            for ch in range(c1, c2 + 1):
                out.extend(
                    (b1, ch, v)
                    for v in range(1, 200)
                    if (b1, ch, v) in vno_of
                )
            return out
        if (c1, v1) > (c2, v2):
            c1, v1, c2, v2 = c2, v2, c1, v1
        return [
            (b1, c, v)
            for (c, v) in [
                (c1 + i, j)
                for i in range(c2 - c1 + 1)
                for j in (range(v1, 200) if c1 + i < c2 else range(v1, v2 + 1))
            ]
            if (b1, c, v) in vno_of
        ]

    data = json.loads(NAVE.read_text(encoding="utf-8"))
    rows = []
    n_topics = n_refs = n_unmapped = 0
    for topic in data:
        title = topic.get("title", "").strip()
        if not title:
            continue
        n_topics += 1
        vs = set()
        for st in topic.get("subtopics", []):
            for ref in st.get("verses", []):
                n_refs += 1
                for r in verse_refs(ref):
                    n = vno_of.get(r)
                    if n is None:
                        n_unmapped += 1
                    else:
                        vs.add(n)
        if vs:
            rows.append((title, len(vs), ",".join(map(str, sorted(vs)))))

    with OUT.open("w", encoding="utf-8", newline="\n") as f:
        for title, n, list_ in rows:
            f.write(f"{title}\t{n}\t{list_}\n")
    print(f"topics: {n_topics}, nav verses: {n_refs}, unmapped: {n_unmapped}")
    print(f"eval topics with corpus verses: {len(rows)}")
    in_range = sum(1 for _, n, _ in rows if 5 <= n <= 50)
    print(f"  topics with 5<=n_gold<=50 (основной eval): {in_range}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
