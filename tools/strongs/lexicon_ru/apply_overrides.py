"""Применение ручных коррекций русских определений (overrides.json).

Для каждого ключа из overrides.json: удаляет его строку step-ru и пишет строку
lex_def (def_source='override', def_license='CC BY-SA 4.0', conf=9, review='verified',
flags='override'). Поле basis (основание коррекции) хранится в overrides.json,
в модуль не попадает. Исходный слой STEP не меняется.

Запускать ПОСЛЕ synthesize_step_ru.py. Идемпотентно.
"""
import json
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
OVERRIDES = Path(__file__).resolve().parent / "overrides.json"


def main() -> None:
    data = json.loads(OVERRIDES.read_text(encoding="utf-8"))
    items = {k: v for k, v in data.items() if not k.startswith("_")}
    con = sqlite3.connect(LEX_SB)
    lex = {k for (k,) in con.execute("SELECT key FROM lex")}
    missing = [k for k in items if k not in lex]
    assert not missing, f"коррекции для ключей вне lex: {missing}"
    con.execute("DELETE FROM lex_def WHERE def_source='override'")
    for k, v in items.items():
        con.execute("DELETE FROM lex_def WHERE key=? AND def_source='step-ru'", (k,))
        con.execute(
            "INSERT INTO lex_def(key, lang, def, def_source, def_license, conf, flags, review)"
            " VALUES(?,?,?,?,?,?,?,?)",
            (k, "ru", v["def"], "override", "CC BY-SA 4.0", 9, "override", "verified"),
        )
        if "gloss" in v:
            con.execute("UPDATE lex SET gloss=? WHERE key=? AND lang='ru'", (v["gloss"], k))
    con.commit()
    con.close()
    print(f"apply_overrides: коррекций={len(items)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
