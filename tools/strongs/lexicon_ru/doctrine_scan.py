"""Доктринальный маркер-скан новых RU-строк словаря (план-ru-lexicon.md, шаг C).

Критерий (DECISIONS): допустимо содержание, выводимое из библейского контекста;
внесённое извне как данность — дефект, помечается флагом при ревью.
Скан НЕ удаляет строки: только дописывает флаг 'doctrine' в lex_def.flags
и пишет отчёт с примерами для ручной проверки.

Проверяемые def_source: step-ru, llm-en2ru, llm-gen (новые строки шага A/B).
Идемпотентно: сначала снимает флаг 'doctrine' со своих строк, затем ставит заново.
"""
import re
import sqlite3
import sys
from pathlib import Path

DATA = Path("C:/StudyBible-data")
LEX_SB = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
REPORT = DATA / "work" / "strongs" / "lexicon" / "report-doctrine-scan.md"
SOURCES = ("step-ru", "llm-en2ru", "llm-gen")

# маркеры внешней доктрины; префиксы корней (\b не ставим — русская морфология).
# По решению пользователя (DECISIONS 2026-10-19): «предопределять / предопределение»
# не помечаются (библейское понятие в Деян 4:28, Рим 8:29 и др.);
# для «чистилищ» ставится граница начала слова, чтобы библейское «очистилище» (Евр 9:5)
# не срабатывало.
MARKERS = {
    "троица": r"троиц|тринитар|триипост|трёхипост|трехипост",
    "ипостась": r"ипостас",
    "единосущ": r"единосущ",
    "бессмертие души": r"бессмертн\w* душ|душа бессмертн|бессмертие души",
    "вечные муки": r"вечн\w* мук|вечн\w* наказан|вечн\w* ад\b|адск\w* мук",
    "чистилище": r"(?<![а-яё])чистилищ",
    "непорочное зачатие": r"непорочн\w* зачат",
}
RX = {k: re.compile(v, re.IGNORECASE) for k, v in MARKERS.items()}


def scan_text(text: str) -> list[str]:
    return [k for k, rx in RX.items() if rx.search(text or "")]


def main() -> None:
    con = sqlite3.connect(LEX_SB)
    marks = ",".join("?" * len(SOURCES))
    rows = con.execute(
        f"SELECT rowid, key, def_source, def, flags FROM lex_def WHERE def_source IN ({marks})",
        SOURCES,
    ).fetchall()

    updates = []
    hits_by_marker: dict[str, int] = {k: 0 for k in MARKERS}
    examples: dict[str, list[tuple[str, str]]] = {k: [] for k in MARKERS}
    flagged = 0
    for rid, key, src, text, flags in rows:
        flags_clean = ",".join(f for f in (flags or "").split(",") if f and f != "doctrine")
        found = scan_text(text)
        for m in found:
            hits_by_marker[m] += 1
            if len(examples[m]) < 3:
                examples[m].append((key, src))
        if found:
            flagged += 1
            flags_clean = ",".join(filter(None, [flags_clean, "doctrine"]))
        updates.append((flags_clean, rid))
    con.executemany("UPDATE lex_def SET flags=? WHERE rowid=?", updates)
    con.commit()
    con.close()

    total = len(rows)
    print(f"doctrine_scan: проверено строк={total}, с флагом={flagged}")
    for k, n in sorted(hits_by_marker.items(), key=lambda kv: -kv[1]):
        if n:
            print(f"  {k}: {n}")

    lines = [
        "# Доктринальный маркер-скан (шаг C, план-ru-lexicon.md)",
        "",
        f"Проверено строк: {total} (источники: {', '.join(SOURCES)}).",
        f"Помечено флагом `doctrine`: {flagged}. Строки НЕ удалены — только флаг.",
        "",
        "| маркер | попаданий | примеры (ключ, источник) |",
        "|---|---|---|",
    ]
    for k in MARKERS:
        ex = ", ".join(f"{a} ({b})" for a, b in examples[k]) or "—"
        lines.append(f"| {k} | {hits_by_marker[k]} | {ex} |")
    lines += ["", "Критерий ревью: внесённое извне как данность — дефект; выводимое",
              "из библейского контекста — допустимо. Флагованные строки — на ручную проверку."]
    REPORT.write_text("\n".join(lines) + "\n", encoding="utf-8")
    print("report:", REPORT)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
