#!/usr/bin/env py
"""step03c_llm.py — LLM-теги перикоп → post_topic + vocab (src='llm').

Шаг по HANDOFF-post-tags (этап C). Запуск ПОСЛЕ step03b_cardcat.py:
читает llm-tags-clean.json (merge_llm_tags.py в workdir), дописывает
постинги в post_topic.tsv и термины-алиасы концептов в vocab.tsv
с src='llm'.

- Термины каждого задействованного концепта: label_en (en), label_ru
  (ru), seeds (en). Термин — и вся фраза, и каждое слово ≥3 не-STOP
  (как у theme-каналов). Norm-дедуп: один vid на уникальный norm —
  постинги всех концептов, поделивших слово, объединяются по max
  весу (иначе общая лексика 'god'/'world' плодила бы vid'ы и забивала
  бюджет match_terms MAX_TERMS=12).
- Постинги: weight = 240 при conf>=9, 225 при conf 7–8, 150 для
  water-штрафованных (llm-flags.json; на 2026-10-23 список пуст —
  плотности все <3%). src='llm' — provenance для абляции
  «без llm-постингов» (vec_term.source='llm').
- vid: новые строки в КОНЦЕ vocab.tsv (позиционная схема step03:
  vid = номер строки). Идемпотентно: при повторном запуске сначала
  отрезаются старые llm-строки vocab и строки их vid из post_topic.
- post_topic: кэп TOP_N_CORE=120 постингов на термин, как у прочих
  не-text источников. post_xref НЕ трогаем: llm-постинги — уже
  курированные стихи, размазывание по соседям размыло бы точность.
"""

import os
import json
import re
import unicodedata
from collections import defaultdict
from pathlib import Path

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"

W_HI, W_LO, W_PEN = 240, 225, 150   # conf>=9 / 7–8 / water-штраф
TOP_N = 120                          # кэп постингов на термин (как TOP_N_CORE)
STOP = {
    "to", "the", "of", "a", "an", "in", "on", "for", "by", "with",
    "and", "or", "is", "be", "that", "who", "whom", "as", "at",
    "from", "into", "unto", "upon", "one", "any", "some",
}

_OLD_RU = {"ѣ": "е", "і": "и", "ѳ": "ф", "ѵ": "и"}
_HEB_FINAL = str.maketrans("ךםןףץ", "כמנפצ")


def norm(s: str) -> str:
    """Точный порт studybible_core::normalize::for_search (как step03)."""
    s = s.replace("й", "").replace("Й", "")
    s = unicodedata.normalize("NFD", s.lower())
    s = s.replace("ё", "е").translate(_HEB_FINAL)
    s = "".join(_OLD_RU.get(c, c) for c in s)
    s = s.replace("־", " ").replace("ς", "σ")
    s = "".join(c for c in s if not unicodedata.combining(c))
    s = s.replace("", "й")
    out, sp = [], True
    for c in s:
        if c.isalnum():
            out.append(c)
            sp = False
        elif not sp:
            out.append(" ")
            sp = True
    return "".join(out).strip()


def main() -> int:
    import argparse

    ap = argparse.ArgumentParser()
    # --labels-only: термины только из label_en/label_ru концепта
    # (без seeds). Вариант для абляции: seeds дают ~10x терминов и
    # размывают топ-50 (шаг D гейта).
    ap.add_argument("--labels-only", action="store_true")
    # --seed-weight N: seeds сохраняются, но их постинги пишутся с
    # весом N вместо 240/225 — покрытие seeds без доминирования над
    # курированными каналами (абляция гибрида label/seeds).
    ap.add_argument("--seed-weight", type=int, default=0)
    # --llm-freq N: freq-столбец llm-строк vocab (→ sif_w). freq=0
    # даёт sif=255 — максимальный вес термина, сомнительно для
    # курированного канала; freq≈321 при freqs_sum≈2.57M → sif≈180.
    ap.add_argument("--llm-freq", type=int, default=0)
    args = ap.parse_args()

    # --- единицы: uid → (book, chapter) ---
    units = {}
    for ln in (SEM / "units.tsv").open(encoding="utf-8"):
        uid, canon, rng, _h, _t = ln.rstrip("\n").split("\t")
        ch = int(rng.split(":")[0])
        units[uid] = (int(uid.split(".")[0]), ch)

    # --- vno: eng-координаты (индекс строки corpus.tsv, как step03b) ---
    vno_of = {}
    for i, ln in enumerate((SEM / "corpus.tsv").open(encoding="utf-8")):
        r = ln.rstrip("\n").split("\t")
        vno_of.setdefault((int(r[1]), int(r[2]), int(r[3])), i)

    # --- русские названия концептов (2026-12-18): перевод каталога
    # тремя файлами concepts-ru-labels*.tsv (sbc,label_ru,aliases_ru,
    # status; статус ok/review — берём ВСЕ строки). Склейка здесь, в
    # сборке: сами файлы и concepts.tsv не модифицируются. Лейбл и
    # алиасы становятся ru-терминами концепта наравне с label_en —
    # русский запрос находит концепт напрямую через term_norm. ---
    ru_extra: dict[str, list[str]] = {}
    for fname in ("concepts-ru-labels.tsv", "concepts-ru-labels-3301-5700.tsv",
                  "concepts-ru-labels-5701-8023.tsv"):
        fp = SEM / fname
        if not fp.exists():
            continue
        for ln in fp.open(encoding="utf-8"):
            r = ln.rstrip("\n").split("\t")
            if len(r) < 3 or r[0] == "sbc":
                continue
            terms = [r[1]] + [a.strip() for a in (r[2] or "").split(",") if a.strip()]
            ru_extra.setdefault(r[0], []).extend(t for t in terms if t)
    print(f"  ru-лейблы концептов: {len(ru_extra)} sbc из concepts-ru-labels*")

    # --- концепты: sbc → [(term,lang)…] ---
    concepts = {}
    for ln in (SEM / "concepts.tsv").open(encoding="utf-8"):
        r = ln.rstrip("\n").split("\t")
        if r[0] == "sbc":
            continue
        # concepts.tsv может нести 6-ю колонку aliases_ru из частичного
        # мержа (2026-12-17) — терпимый разбор; полные данные всё равно
        # даёт overlay из concepts-ru-labels*.tsv, дедуп по norm.
        sbc, en, ru, _src, seeds = r[0], r[1], r[2], r[3], r[4]
        aliases_ru = r[5] if len(r) > 5 else ""
        lab, sed = set(), set()
        for t, lang, into in (
            [(en, "en", lab), (ru, "ru", lab)]
            + [(a, "ru", lab) for a in (aliases_ru or "").split(",")]
            + [(t2, "ru", lab) for t2 in ru_extra.get(sbc, [])]
            + ([(s, "en", sed) for s in (seeds or "").split(",")]
               if not args.labels_only else [])
        ):
            t = t.strip()
            if not t:
                continue
            n = norm(t)
            if not n:
                continue
            into.add((n, lang))
            for w in n.split():
                if len(w) >= 3 and w not in STOP:
                    into.add((w, lang))
        concepts[sbc] = (lab, sed)

    # --- water-штрафы (этап A; список может быть пуст) ---
    penalty = set()
    flags = SEM / "llm-flags.json"
    if flags.exists():
        penalty = set(json.loads(flags.read_text(encoding="utf-8")).get("water", []))

    # --- llm-tags-clean → verses(term-norm) → max weight ---
    tags = json.loads((SEM / "llm-tags-clean.json").read_text(encoding="utf-8"))
    n_tags = 0
    post_of: dict[str, dict[int, int]] = defaultdict(dict)   # (norm,lang) → {vno: w}
    post_seed: dict[str, dict[int, int]] = defaultdict(dict)  # то же для seed-норм
    for uid, d in tags.items():
        b, ch = units[uid]
        for tg in d["tags"]:
            n_tags += 1
            w = W_PEN if tg["c"] in penalty else (W_HI if tg["conf"] >= 9 else W_LO)
            sw = args.seed_weight or w  # seed-нормы: отдельный вес или тот же
            vnos = {vno_of[(b, ch, v)] for v in tg["v"] if (b, ch, v) in vno_of}
            lab, sed = concepts.get(tg["c"], ((), ()))
            for n_, lang in lab:
                posts = post_of[(n_, lang)]
                for vno in vnos:
                    if w > posts.get(vno, 0):
                        posts[vno] = w
            for n_, lang in sed:
                posts = post_seed[(n_, lang)]
                for vno in vnos:
                    if sw > posts.get(vno, 0):
                        posts[vno] = sw
    # слияние: label-роль сильнее seed-роли (веса уже проставлены)
    for key, posts in post_seed.items():
        dst = post_of.setdefault(key, {})
        for vno, w in posts.items():
            if w > dst.get(vno, 0):
                dst[vno] = w
    print(f"  tags: {n_tags}, term-norms with postings: {len(post_of)}")

    # --- vocab.tsv: отрезать старые llm-строки (идемпотентность) ---
    vpath = SEM / "vocab.tsv"
    vlines = vpath.read_text(encoding="utf-8").splitlines()
    keep, drop_vids = [], set()
    for i, ln in enumerate(vlines, 1):
        r = ln.split("\t")
        if len(r) > 3 and r[3] == "llm":
            drop_vids.add(i)
        else:
            keep.append(ln)
    if drop_vids:
        print(f"  vocab: отрезано llm-строк {len(drop_vids)}")
    base_vid = len(keep)  # vid первой новой llm-строки = base_vid+1

    # --- post_topic.tsv: отрезать строки старых llm-vid ---
    ppath = SEM / "post_topic.tsv"
    plines = []
    for ln in ppath.read_text(encoding="utf-8").splitlines():
        vid = int(ln.split("\t", 1)[0])
        if vid not in drop_vids:
            plines.append(ln)

    # --- новые термины + постинги ---
    vid_of: dict[tuple[str, str], int] = {}
    new_rows, new_posts = [], []
    norms_sorted = sorted(post_of)  # детерминированный порядок
    for key in norms_sorted:
        n_, lang = key
        posts = sorted(post_of[key].items(), key=lambda kv: -kv[1])[:TOP_N]
        if not posts:
            continue
        base_vid += 1
        vid_of[key] = base_vid
        # термин восстанавливаем из norm (нижний регистр — термины в
        # vocab в основной форме; term_norm всё равно нормализует)
        new_rows.append(f"{base_vid}\t{n_}\t{lang}\tllm\t{args.llm_freq}")
        new_posts.append(f"{base_vid}\t" + ",".join(f"{v}:{w}" for v, w in sorted(posts)))

    vpath.write_text("\n".join(keep + new_rows) + "\n", encoding="utf-8")
    plines += new_posts
    plines.sort(key=lambda ln: int(ln.split("\t", 1)[0]))
    ppath.write_text("\n".join(plines) + "\n", encoding="utf-8")

    n_pairs = sum(ln.count(":") for ln in new_posts)
    print(f"  llm: {len(new_rows)} терминов (vid {len(keep)+1}..{base_vid}), "
          f"{n_pairs} пар постингов")
    print(f"  vocab: {len(keep)}+{len(new_rows)} строк -> {vpath}")
    print(f"  post_topic: {len(plines)} строк -> {ppath}")
    return 0


if __name__ == "__main__":
    import sys
    sys.exit(main())
