"""Генератор LLM-батча en→ru (план-ru-lexicon.md, шаг B, решение D1).

Берёт ключи, у которых есть EN-проза (ubs-sdbh/sdgnt, oshb-bdb, abbott-smith,
bdb-*), но нет русской прозы (кроме corpus-ru usage-строк), ранжирует их по
частоте употребления (сумма счётчиков из corpus-ru «форма (N)») и пишет
топ-N в llm-batch-ru-<tag>.json. Формат элемента совпадает с llm-batch-ru.json:
{key, base, lemma[8], en[{src, def}]}.

Ключи, уже переведённые в llm-batch-ru-out.json, пропускаются.
"""
import json
import re
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
LEX_DIR = DATA / "work" / "strongs" / "lexicon"
LEX_SB = LEX_DIR / "strongs-step-ru.sb"
EN_SB = LEX_DIR / "strongs-step.sb"
DONE = LEX_DIR / "llm-batch-ru-out.json"
EN_SRCS = ("ubs-sdbh", "ubs-sdgnt", "oshb-bdb", "abbott-smith",
           "bdb-full", "bdb-hebrew-aq", "bdb-aramaic")


def freq_by_key(ru: sqlite3.Connection) -> dict[str, int]:
    freq: dict[str, int] = {}
    for k, d in ru.execute("SELECT key, def FROM lex_def WHERE def_source='corpus-ru'"):
        freq[k] = sum(int(x) for x in re.findall(r"\((\d+)\)", d or ""))
    return freq


def main(top: int = 500, tag: str = "t500") -> None:
    ru = sqlite3.connect(LEX_SB)
    en = sqlite3.connect(EN_SB)
    ru_prose = {k for (k,) in ru.execute(
        "SELECT key FROM lex_def WHERE lang='ru' AND def_source NOT IN ('corpus-ru','step-ru')")}
    done = set(json.loads(DONE.read_text(encoding="utf-8")).keys()) if DONE.exists() else set()

    en_prose: dict[str, list[dict]] = {}
    qmarks = ",".join("?" * len(EN_SRCS))
    for k, src, d in en.execute(
            f"SELECT key, def_source, def FROM lex_def WHERE def_source IN ({qmarks})", EN_SRCS):
        en_prose.setdefault(k, []).append({"src": src, "def": d})

    lex = {k: (b, lemma, xlit, pos, gloss, sense, dom) for k, b, lemma, xlit, pos, gloss, sense, dom in
           en.execute("SELECT key, base, lemma, xlit, pos, gloss, sense_label, sense_domain FROM lex")}

    freq = freq_by_key(ru)
    need = [k for k in en_prose if k not in ru_prose and k not in done]
    need.sort(key=lambda k: (-freq.get(k, 0), k))
    pick = need[:top]

    batch = []
    for k in pick:
        b, lemma, xlit, pos, gloss, sense, dom = lex[k]
        batch.append({
            "key": k, "base": b,
            "lemma": [lemma, xlit, pos, gloss, sense, dom, "", k],
            "en": en_prose[k],
        })
    out = LEX_DIR / f"llm-batch-ru-{tag}.json"
    out.write_text(json.dumps(batch, ensure_ascii=False, indent=1), encoding="utf-8")
    print(f"gen_llm_batch: кандидатов без ru-прозы={len(need)}, "
          f"уже переведено={len(done)}, в батче={len(batch)} -> {out.name}")
    print(f"  частота последнего в батче: {freq.get(pick[-1], 0) if pick else 0}")
    print(f"  H={sum(k.startswith('H') for k in pick)} G={sum(k.startswith('G') for k in pick)}")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
