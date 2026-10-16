"""Патч-проход russyn-strongs v2 (ADR 0029).

Слой `rusb-strongs` (после рецензии ADR 0028) содержит решения по всем
конфликтам с russyn на идентичных стихах. Этот скрипт переносит
подтверждённые исправления обратно в russyn-слой:

- позиции, где rusb выбрал сторону Aquifer (`arb-a`):
    * тройка покрыта вердиктом L → патч, conf 9;
    * без вердикта → патч, conf 8 (ниже порога приоров корпуса);
- позиции, где rusb отсутствует, а вердикт по тройке — N → связь
  russyn снимается;
- прочие позиции без изменений (consensus/arb-r/arb-tie → russyn уже
  прав или сторона сохранена).

Запуск ПОСЛЕ build_ru_layers.py (тот пересобирает исходный слой).
Идемпотентно: повторный запуск детектирует флаг `patched-by-aq` и
не двоит.
"""

import collections
import json
import pathlib
import sqlite3
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from build_ru_layers import norm_ru, tokenize_module  # noqa: E402
import reseat_rusb_layer as R  # noqa: E402

LAYERS = R.DATA / "work" / "strongs" / "layers"
RUSSYN_LAY = LAYERS / "russyn-strongs.sb"
RUSB_LAY = LAYERS / "rusb-strongs.sb"
VERDICTS = LAYERS / "review-rusb-verdicts.json"


def main() -> None:
    bak = RUSSYN_LAY.with_suffix(".v1.bak")
    if not bak.exists():
        import shutil
        shutil.copy2(RUSSYN_LAY, bak)
        print("backup:", bak)
    _m1, v1 = tokenize_module(R.RUSSYN_SB)
    _m2, v2 = tokenize_module(R.RUSB_SB)
    identical: set[tuple] = set()
    for k, (ws1, _s1) in v1.items():
        ws2 = v2.get(k, (None,))[0]
        if ws2 is None or len(ws2) != len(ws1):
            continue
        if [norm_ru(x) for x in ws1] == [norm_ru(x) for x in ws2]:
            identical.add(k)

    verdicts = json.loads(VERDICTS.read_text(encoding="utf-8")) \
        if VERDICTS.exists() else {}

    aq = sqlite3.connect(RUSB_LAY)
    A = {(b, c, v, w): (s, cf, fl) for b, c, v, w, s, cf, fl in aq.execute(
        "SELECT book_id,chapter,verse,word,strong,conf,flags FROM links")}

    db = sqlite3.connect(RUSSYN_LAY)
    rows = [(b, c, v, w, ref, s, cf, fl) for b, c, v, w, ref, s, cf, fl in
            db.execute("SELECT book_id,chapter,verse,word,ref,strong,conf,flags FROM links")]
    stats = collections.Counter()
    new_rows = []
    for b, c, v, w, ref, s, cf, fl in rows:
        key = (b, c, v, w)
        if (b, c, v) not in identical or "patched" in fl:
            new_rows.append((b, c, v, w, ref, s, cf, fl))
            continue
        word = v1[(b, c, v)][0][w] if w < len(v1[(b, c, v)][0]) else ""
        a = A.get(key)
        if a is None:
            # rusb не выдал связь: либо added, либо вердикт N
            hits = [t for t in verdicts
                    if t.startswith(f"{norm_ru(word)}|{s}|")
                    and verdicts[t] == "N"]
            if hits:
                stats["dropped-N"] += 1
                continue
            new_rows.append((b, c, v, w, ref, s, cf, fl))
            continue
        as_, acf, afl = a
        if "arb-a" not in afl or set(as_.split()) == set(s.split()):
            new_rows.append((b, c, v, w, ref, s, cf, fl))
            continue
        # rusb выбрал Aquifer против russyn — патч
        vd = verdicts.get(f"{norm_ru(word)}|{s}|{as_}")
        if vd in ("R", "B", "N"):
            new_rows.append((b, c, v, w, ref, s, cf, fl))
            continue
        ncf = 9 if vd == "L" else 8
        stats["patched-9" if vd == "L" else "patched-8"] += 1
        new_rows.append((b, c, v, w, ref, as_, ncf, fl + ",patched-by-aq"))

    db.execute("DELETE FROM links")
    db.executemany(
        "INSERT INTO links(book_id,chapter,verse,word,ref,strong,conf,flags,source)"
        " VALUES(?,?,?,?,?,?,?,?,'patch-v2')",
        new_rows,
    )
    # meta: поднимаем версию
    db.execute("UPDATE meta SET value=? WHERE key='version'",
               ("0.2.0",))
    db.commit()
    print("identical verses:", len(identical), "|", dict(stats),
          "| links:", len(rows), "->", len(new_rows))


if __name__ == "__main__":
    main()
