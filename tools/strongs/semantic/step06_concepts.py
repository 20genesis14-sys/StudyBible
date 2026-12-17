#!/usr/bin/env py
"""step06_concepts.py — Этап 0 Шага 12: словарь понятий sbc:*.

Склеивает заголовки тематических словарей (DBT, Tyndale OBD, Biblica
key terms EN+RU) в проектные концепты `sbc:NNNN` с маппингом на
источники. Собственные ID нужны, чтобы в модуль не попадал индекс
DBT (OQ 61). Названия тем Nave/Torrey не используются нигде.

Выход: work/strongs/semantic/concepts.tsv
  sbc\tlabel_en\tlabel_ru\tsources\tseeds
sources — csv-список dbt:CODE|obd:RID|bkt:RID; seeds — EN-кандидаты
алиасов (подзаголовки h2 и слова первого предложения определения
DBT, для LLM-расширения на этапе 1).
"""

import json
import re
import sys
import zipfile
from pathlib import Path

DATA = Path(r"C:\StudyBible-data")
SEM = DATA / "work" / "strongs" / "semantic"
SRC = DATA / "sources" / "strongs"

sys.path.insert(0, str(Path(__file__).parent))
from step01_corpus import norm

# Решение владельца 2026-12-15: biblica-keyterms исключены отовсюду
# (CC BY-SA 4.0, лицензия чистой полностью) — словарь концептов
# очищен хирургически в самом concepts.tsv (225 bkt-only строк удалено,
# bkt-источники срезаны у 323 смешанных), ids сохранены.
# ВНИМАНИЕ: полный перезапуск этого скрипта ПЕРЕНУМЕРУЕТ sbc-ids и
# сломает стык с замороженным llm-tags-clean.json — не запускать без
# перегенерации LLM-тегов (отдельное решение владельца). Скрипт
# оставлен как документация первоначальной генерации.
ZIPS = {
    "dbt": SRC / "dict-themes" / "English-json.zip",
    "obd": SRC / "aquifer-obd" / "English-json.zip",
    "obd_ru": SRC / "aquifer-obd" / "Russian-json.zip",
}

STOP = {
    "the", "a", "an", "of", "to", "in", "on", "for", "by", "and", "or",
    "is", "are", "was", "be", "that", "this", "it", "as", "at", "from",
    "with", "who", "its", "their", "his", "her", "he", "she", "they",
}


def items(zp: Path) -> list[dict]:
    if not zp.exists():
        return []
    out = []
    with zipfile.ZipFile(zp) as z:
        for nm in z.namelist():
            if nm.endswith(".content.json"):
                try:
                    out += json.loads(z.read(nm).decode("utf-8"))
                except (json.JSONDecodeError, UnicodeDecodeError):
                    continue
    return out


def clean_title(t: str) -> tuple[str, str]:
    """(нормализованный заголовок, код DBT или '')."""
    code = ""
    m = re.match(r"^(\d{3,5}):\s*(.*)$", t)
    if m:
        code, t = m.group(1), m.group(2)
    t = re.sub(r"\s*\(.*?\)\s*$", "", t).strip()
    return norm(t), code


def dbt_seeds(content) -> str:
    """Подзаголовки h2 + редкие существительные первого предложения."""
    if isinstance(content, list):
        content = " ".join(str(c) for c in content)
    txt = str(content or "")
    seeds = []
    for h in re.findall(r"<h2[^>]*>(.*?)</h2>", txt, flags=re.S):
        h = norm(re.sub(r"<[^>]+>", " ", h))
        if h:
            seeds.append(h)
    p = re.search(r"<p[^>]*>(.*?)</p>", txt, flags=re.S)
    if p:
        sent = re.sub(r"<[^>]+>", " ", p.group(1))[:200]
        for w in norm(sent).split():
            if len(w) > 4 and w not in STOP:
                seeds.append(w)
    seen, out = set(), []
    for s in seeds:
        if s not in seen:
            seen.add(s)
            out.append(s)
    return ",".join(out[:12])


def main() -> int:
    # {norm_label: {"label_en": t, "label_ru": t, "srcs": set(), "seeds": set()}}
    con: dict[str, dict] = {}

    def add(label: str, src: str, seeds: str = "", label_ru: str = "") -> None:
        nl = norm(label)
        if not nl or len(nl) < 3:
            return
        c = con.setdefault(nl, {"label_en": label, "label_ru": "",
                                "srcs": set(), "seeds": set()})
        c["srcs"].add(src)
        if seeds:
            c["seeds"].update(s for s in seeds.split(",") if s and s != nl)
        if label_ru and not c["label_ru"]:
            c["label_ru"] = label_ru

    # 1. DBT: «5951: slander» → код + seeds из h2/определения
    for it in items(ZIPS["dbt"]):
        nl, code = clean_title(it.get("title") or "")
        if nl:
            add(nl, f"dbt:{code}" if code else "dbt", dbt_seeds(it.get("content")))
    n_dbt = len(con)

    # 2. OBD EN + Biblica key terms EN
    for it in items(ZIPS["obd"]):
        nl, _ = clean_title(it.get("title") or "")
        if nl:
            add(nl, f"obd:{it.get('reference_id', '')}")
    n_obd = len(con) - n_dbt
    # (biblica key terms EN больше не читаются — см. шапку ZIPS)

    # 3. RU-заголовки: стык по reference_id через norm (obd_ru)
    ru_of_rid: dict[str, str] = {}
    for it in items(ZIPS["obd_ru"]):
        ru_of_rid[str(it.get("reference_id"))] = it.get("title") or ""
    rid_of_norm: dict[str, str] = {}
    for it in items(ZIPS["obd"]):
        rid_of_norm[norm(it.get("title") or "")] = str(it.get("reference_id", ""))
    n_ru = 0
    for nl, c in con.items():
        rid = rid_of_norm.get(nl)
        ru = ru_of_rid.get(rid or "")
        if ru:
            c["label_ru"] = ru
            n_ru += 1

    # 4. ID: DBT по коду, затем остальные по алфавиту
    def sort_key(kv):
        nl, c = kv
        dbt = next((s for s in c["srcs"] if s.startswith("dbt:")), "")
        return (0, int(dbt.split(":")[1])) if dbt and dbt.split(":")[1].isdigit() else (1, nl)

    out = SEM / "concepts.tsv"
    with out.open("w", encoding="utf-8", newline="\n") as f:
        f.write("sbc\tlabel_en\tlabel_ru\tsources\tseeds\n")
        for i, (nl, c) in enumerate(sorted(con.items(), key=sort_key), 1):
            f.write(f"sbc:{i:04d}\t{nl}\t{c['label_ru']}\t"
                    f"{','.join(sorted(c['srcs']))}\t{','.join(sorted(c['seeds']))}\n")
    print(f"концептов: {len(con)} (dbt {n_dbt}, +obd {n_obd}, ru-меток {n_ru}) -> {out}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
