"""Применение ручных коррекций русских определений (overrides.json) и пересборка entries.

Для каждого ключа из overrides.json: удаляет его строку step-ru и пишет строку
lex_def (def_source='override', def_license='CC BY-SA 4.0', conf=9, review='verified',
flags='override'). Поле basis (основание коррекции) хранится в overrides.json,
в модуль не попадает. Исходный слой STEP не меняется.

После применения коррекций пересобирает сводную таблицу entries в strongs-step-ru.sb,
чтобы карточки общего словаря отражали актуальные глоссы, домены, многозначные
статьи step-ru и ручные коррекции (R2-03).

Запускать ПОСЛЕ synthesize_step_ru.py. Идемпотентно.
"""
import json
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
OVERRIDES = Path(__file__).resolve().parent / "overrides.json"


def rebuild_ru_entries(con: sqlite3.Connection) -> int:
    step_def: dict[str, str] = {}
    corp_def: dict[str, str] = {}
    for k, dsrc, dtxt in con.execute(
        "SELECT key, def_source, def FROM lex_def WHERE def_source IN ('step-ru', 'override', 'corpus-ru')"
    ):
        if dsrc in ("step-ru", "override"):
            step_def[k] = dtxt
        elif dsrc == "corpus-ru":
            corp_def[k] = dtxt

    con.execute("DELETE FROM entries")
    entry_rows = []
    for idx, (key, lemma, xlit, ru_gloss, ru_dom) in enumerate(
        con.execute("SELECT key, lemma, xlit, gloss, sense_domain FROM lex ORDER BY key").fetchall(),
        start=1,
    ):
        st_txt = step_def.get(key, "")
        numbered_lines = [ln for ln in st_txt.splitlines() if ln[:2] in ("1)", "2)", "3)", "4)", "5)", "6)", "7)", "8)", "9)")]
        entry_text = f"{lemma} ({xlit}) — {ru_gloss}"
        if numbered_lines:
            entry_text += "\n" + "\n".join(numbered_lines)
        if ru_dom:
            entry_text += f"\nСемантическая область: {ru_dom}"
        c_txt = corp_def.get(key, "")
        if c_txt:
            entry_text += "\n" + " ".join(c_txt.splitlines())
        entry_rows.append((idx, key, key.lower(), entry_text))

    con.executemany("INSERT INTO entries VALUES (?,?,?,?)", entry_rows)
    return len(entry_rows)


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
    n_entries = rebuild_ru_entries(con)
    con.commit()
    con.close()
    print(f"apply_overrides: коррекций={len(items)} ru_entries={n_entries}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
