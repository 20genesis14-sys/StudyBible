#!/usr/bin/env py
"""step07_pericopes.py — Этап 1 Шага 12: единицы разметки (перикопы).

Строит units.tsv из USFM BSB: заголовки \s1/\s2/\ms открывают перикопу,
длинные (>20 стихов) режутся на части. Формат строки:
  unit\tbook\tch1:v1-ch2:v2\theading\ttext
unit — BB.CC.VVVV (стих начала); text — «C:V слова … ».

Выборка пилота: --pilot N пишет units-pilot.tsv — каждый (total//N)-й
юнит, стратифицированно по потоку (стабильно, жанры покрыты).
"""

import glob
import re
import sys
from pathlib import Path

DATA = Path(r"D:\StudyBible-data")
SEM = DATA / "work" / "strongs" / "semantic"
USFM_DIR = DATA / "sources" / "engbsb"
B = chr(92)

BOOK_ORDER = {}
en_books = SEM.parent.parent / "modules" / "engbsb.sb"


def book_ids() -> dict[str, tuple[int, str]]:
    import sqlite3
    en = sqlite3.connect(f"file:{DATA}/modules/engbsb.sb?mode=ro", uri=True)
    out = {c.upper(): (b, t) for b, c, t in
           en.execute("SELECT book_id, code, title FROM books")}
    en.close()
    return out


def clean(txt: str) -> str:
    txt = re.sub(r"\\f.*?\\f\*", " ", txt)
    txt = re.sub(r"\\add\*?", " ", txt)
    txt = re.sub(r"\|strong=\"[^\"]*\"", " ", txt)
    return re.sub(r"\\[a-z0-9]+\*?", " ", txt)


def main() -> int:
    pilot = 0
    if "--pilot" in sys.argv:
        pilot = int(sys.argv[sys.argv.index("--pilot") + 1])
    bid_of = book_ids()
    units = []  # (book_code, ch0, v0, ch1, v1, heading, [(c,v,text)])

    for fp in sorted(USFM_DIR.glob("*.usfm")):
        m = re.match(r"\d+-([A-Z0-9]+)eng", fp.name)
        code = m.group(1) if m else None
        if code not in bid_of:
            continue
        head, verses, ch = "", [], 0
        def flush():
            if verses:
                units.append((code, verses, head))
        for ln in fp.open(encoding="utf-8", errors="replace"):
            if ln.startswith(B + "c "):
                ch = int(ln.split()[1].split(".")[0])
            elif ln.startswith((B + "s1", B + "s2", B + "ms")):
                flush()
                verses = []
                head = clean(ln).strip()
            elif ln.startswith(B + "v "):
                p = ln.split(None, 2)
                if len(p) < 3 or not p[1].split("-")[0].isdigit():
                    continue
                verses.append((ch, int(p[1].split("-")[0]), clean(p[2]).strip()))
        flush()

    # режем длинные на части <=20 стихов
    flat = []
    for code, verses, head in units:
        for i in range(0, len(verses), 20):
            flat.append((code, verses[i:i + 20], head))
    print(f"перикоп: {len(units)} -> {len(flat)} единиц")

    def write(path: Path, rows):
        with path.open("w", encoding="utf-8", newline="\n") as f:
            for code, vs, head in rows:
                bid, _ = bid_of[code]
                uid = f"{bid:02d}.{vs[0][0]:03d}.{vs[0][1]:04d}"
                rng = f"{vs[0][0]}:{vs[0][1]}-{vs[-1][0]}:{vs[-1][1]}"
                txt = " ".join(f"{c}:{v} {t}" for c, v, t in vs)
                f.write(f"{uid}\t{code}\t{rng}\t{head}\t{txt}\n")

    write(SEM / "units.tsv", flat)
    if pilot:
        step = max(1, len(flat) // pilot)
        sel = flat[::step][:pilot]
        write(SEM / "units-pilot.tsv", sel)
        print(f"пилот: {len(sel)} единиц -> units-pilot.tsv")
    return 0


if __name__ == "__main__":
    sys.exit(main())
