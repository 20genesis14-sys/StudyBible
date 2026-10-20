#!/usr/bin/env py
"""step02b_enrich_vocab.py: vocab_enr.tsv = vocab + колонка enc_text.

Обогащение термина контекстом для энкодинга (решение владельца
2026-10-20: licensed текст — только ВХОД энкодера на сборке;
в артефакт попадают необратимые векторы):
- имя сущности (lang en/?) с short_description → `name — description`
- имя без описания / RU-имя → `name — type, gloss1, gloss2`
- госс → `gloss (domain)`; домен → `domain (UBS domain)`
- text/ubs/phrase-термины → без изменений.

Запуск: python step02b_enrich_vocab.py → vocab_enr.tsv;
затем step02_fast.py --skip-verses --terms-file vocab_enr.tsv --terms-col 5
"""

import sqlite3
import sys
from collections import defaultdict
from pathlib import Path

DATA = Path(r"D:\StudyBible-data")
SEM = DATA / "work" / "strongs" / "semantic"
KNOW = DATA / "modules" / "knowledge.sb"
LEX = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
LEX_RU = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"

sys.path.insert(0, str(Path(__file__).parent))
from step01_corpus import norm

MAX_DESC_WORDS = 40


def main() -> int:
    kn = sqlite3.connect(f"file:{KNOW}?mode=ro", uri=True)
    lx = sqlite3.connect(f"file:{LEX}?mode=ro", uri=True)
    lxr = sqlite3.connect(f"file:{LEX_RU}?mode=ro", uri=True)

    ents = {}
    for eid_, typ, strongs, desc in kn.execute(
        "SELECT id, type, strongs, short_description FROM entities"
    ):
        ents[eid_] = (typ, (strongs or "").split(), desc or "")
    name_to_entities = defaultdict(list)
    for eid_, name, lang in kn.execute("SELECT entity_id, name, lang FROM entity_names"):
        n = norm(name)
        if n:
            name_to_entities[n].append((eid_, lang))

    gloss_of_estr, dom_of_estr = {}, {}
    for estr, gloss, dom in lx.execute(
        "SELECT estrong, gloss, sense_domain FROM lex WHERE estrong<>''"
    ):
        if gloss:
            gloss_of_estr.setdefault(estr, gloss)
        if dom:
            dom_of_estr.setdefault(estr, dom.split(";")[0].strip())
    gloss_ru, dom_ru = {}, {}
    for estr, gloss, dom in lxr.execute(
        "SELECT estrong, gloss, sense_domain FROM lex WHERE estrong<>''"
    ):
        if gloss:
            gloss_ru.setdefault(estr, gloss)
        if dom:
            dom_ru.setdefault(estr, dom.split(";")[0].strip())
    dom_of_gloss = {}
    for gloss, dom in lx.execute("SELECT gloss, sense_domain FROM lex WHERE gloss<>''"):
        if dom:
            dom_of_gloss.setdefault(norm(gloss), dom.split(";")[0].strip())
    dom_of_gloss_ru = {}
    for gloss, dom in lxr.execute("SELECT gloss, sense_domain FROM lex WHERE gloss<>''"):
        if dom:
            dom_of_gloss_ru.setdefault(norm(gloss), dom.split(";")[0].strip())

    def enc_text(term: str, lang: str) -> str:
        n = norm(term)
        if not n:
            return term
        ent_ids = name_to_entities.get(n)
        if ent_ids:
            eid_ = ent_ids[0][0]
            typ, strongs, desc = ents.get(eid_, ("", [], ""))
            if desc:
                # описание EN — e5 мультиязычен, RU-имени это тоже помогает
                # (RU-глоссы имён часто повторяют само имя — шум)
                words = desc.split()[:MAX_DESC_WORDS]
                return f"{term} — {' '.join(words)}"
            gl = [(gloss_ru.get(s) if lang == "ru" else None) or gloss_of_estr.get(s) for s in strongs[:3]]
            gl = [g for g in gl if g]
            tail = ", ".join(gl) if gl else typ
            return f"{term} — {tail}" if tail else term
        dom = (dom_of_gloss_ru if lang == "ru" else dom_of_gloss).get(n)
        if dom:
            return f"{term} ({dom})"
        return term

    out = SEM / "vocab_enr.tsv"
    n_enr = 0
    with out.open("w", encoding="utf-8", newline="\n") as f:
        for line in (SEM / "vocab.tsv").open(encoding="utf-8"):
            r = line.rstrip("\n").split("\t")
            enc = enc_text(r[1], r[2]) if len(r) > 2 else r[1]
            if enc != r[1]:
                n_enr += 1
            f.write(line.rstrip("\n") + "\t" + enc + "\n")
    print(f"vocab_enr: {n_enr} обогащённых терминов → {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
