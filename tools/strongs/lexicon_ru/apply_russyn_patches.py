"""Применение ручных патчей выравнивания к слою russyn-strongs (patches_russyn.json).

Удаляет указанные пары (слово, код) в стихе и добавляет новые связи с пометкой
flags='...,manual' и source='manual-patch'. Идемпотентно: сначала удаляет
строки с source='manual-patch' для данного стиха, затем вставляет заново.
Проверяет, что ожидаемые удаляемые строки существуют.
"""
import json
import sqlite3
import sys
from pathlib import Path

DATA = Path("C:/StudyBible-data")
LAYER = DATA / "work" / "strongs" / "layers" / "russyn-strongs.sb"
PATCHES = Path(__file__).resolve().parent / "patches_russyn.json"


def main() -> None:
    spec = json.loads(PATCHES.read_text(encoding="utf-8"))
    con = sqlite3.connect(LAYER)
    for p in spec["patches"]:
        b, c, v = p["book_id"], p["chapter"], p["verse"]
        fresh = con.execute("SELECT count(*) FROM links WHERE book_id=? AND chapter=? AND verse=? "
                            "AND source='manual-patch'", (b, c, v)).fetchone()[0] == 0
        con.execute("DELETE FROM links WHERE book_id=? AND chapter=? AND verse=? AND source='manual-patch'",
                    (b, c, v))
        if fresh:
            for w, code in p["remove"]:
                n = con.execute("DELETE FROM links WHERE book_id=? AND chapter=? AND verse=? AND word=? AND strong=?",
                                (b, c, v, w, code)).rowcount
                assert n == 1, f"{p['id']}: нет строки для удаления ({w}, {code}), n={n}"
        for w, code, conf, flags in p["add"]:
            con.execute("INSERT INTO links(book_id, chapter, verse, word, ref, strong, conf, flags, source)"
                        " VALUES(?,?,?,?,?,?,?,?,?)",
                        (b, c, v, w, f"Isa.{c}.{v}#manual", code, conf, flags, "manual-patch"))
        print(f"патч {p['id']}: удалено {len(p['remove'])}, добавлено {len(p['add'])}")
    con.commit()
    con.close()


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
