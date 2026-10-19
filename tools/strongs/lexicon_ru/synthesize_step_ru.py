"""Синтез step-ru: структурированные современные русские словарные значения.

Заполняет lex_def (lang='ru', def_source='step-ru') на ВСЕ ключи lex
из уже проверенных русских полей: gloss + sense_label + sense_domain.
Проза не нужна: для редких ключей это и есть полноценная статья
(план-ru-lexicon.md, шаг A); частотные дополнительно получат
LLM-переводы (llm-en2ru).

def_source='step-ru', def_license='CC BY 4.0', conf=8, review='auto'.
Идемпотентно: сначала удаляет свои строки, затем пересчитывает.
Запускать после build_lexicon_ru.py (и после extend_corpus_ru /
apply_llm_defs — порядок не важен, строки независимы).
"""
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"

ROW_CONF = 8


def ru_part(sense_label: str) -> str:
    """'love → любовь; любви' -> 'любовь; любви' (русская часть метки)."""
    if sense_label and "→" in sense_label:
        return sense_label.split("→", 1)[1].strip()
    return (sense_label or "").strip()


def compose(gloss: str, sense_label: str, domain: str) -> str:
    """Современная структурированная статья: gloss — метка значения · домен.

    sense_label добавляем только если русская часть НЕ дублирует gloss
    (у большинства ключей gloss и метка построены из одних данных).
    """
    parts = [gloss]
    if sense_label:
        rs = ru_part(sense_label)
        if rs and rs != gloss:
            parts.append(rs)
    text = " — ".join(p for p in parts if p)
    if domain:
        text += "\nСемантическая область: " + domain
    return text


def main() -> None:
    con = sqlite3.connect(LEX_SB)
    con.execute("DELETE FROM lex_def WHERE def_source='step-ru'")
    rows = [
        (k, "ru", compose(g, s, d), "step-ru", "CC BY 4.0", ROW_CONF, "", "auto")
        for k, g, s, d in con.execute(
            "SELECT key, gloss, sense_label, sense_domain FROM lex"
        )
    ]
    con.executemany(
        "INSERT INTO lex_def(key, lang, def, def_source, def_license, conf, flags, review)"
        " VALUES(?,?,?,?,?,?,?,?)",
        rows,
    )
    con.commit()

    # гейт покрытия: строка на каждый ключ lex
    n_lex = con.execute("SELECT count(*) FROM lex").fetchone()[0]
    n_step = con.execute(
        "SELECT count(*) FROM lex_def WHERE def_source='step-ru'"
    ).fetchone()[0]
    orphan = con.execute(
        "SELECT count(*) FROM lex_def d WHERE d.def_source='step-ru'"
        " AND NOT EXISTS (SELECT 1 FROM lex l WHERE l.key=d.key)"
    ).fetchone()[0]
    con.close()
    print(f"synthesize_step_ru: rows={len(rows)} lex={n_lex} step-ru={n_step} orphan={orphan}")
    assert n_step == n_lex == len(rows), "покрытие step-ru != число ключей lex"
    assert orphan == 0, "сироты step-ru"


if __name__ == "__main__":
    main()