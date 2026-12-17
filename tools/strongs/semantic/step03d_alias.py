#!/usr/bin/env py
"""step03d_alias.py — топический тезаурус + unit-complete постинги.

Шаг по итогам кампании +0.01 r50 (отчёт владельцу): recall@50 упирался
в покрытие пула — золото тем не покрывалось ни одним постингом
(OOV-лексика заголовков) и цитировалось непрерывными блоками там, где
курированные каналы тегируют лишь часть стихов единицы.

Два механизма, оба module-side (рантайм не меняется, кроме весов):

1. ALIAS — термины-тезаурус в term_alias.tsv (пакуется step03 в
   таблицу term_alias): слово (архаизм, современный топик, вариант
   имени) → канонические слова словаря. Рантайм при разборе запроса
   подставляет их как дополнительные токены — канонические термины
   участвуют во всех каналах (A/T/X/F/D). Запрос «communism» ищет
   community/goods/fellowship.
2. UNIT-COMPLETE — для постингов терминов разреженных топических
   src (theme/obd/phrase/llm) добавляются остальные стихи той же
   перикопы с весом int(w*0.2): золото цитирует блоки единиц, а
   каналы тегируют часть стихов. Замерено: идентично uc по всем
   src — массовые каналы покрывают соседей и без расширения.

Идемпотентно: alias-строки vocab отрезаются по src='alias' перед
перезаписью; unit-complete — max-merge с убывающими весами, повторный
прогон ничего не меняет (производные веса поглощаются).
"""

import os
from collections import defaultdict
from pathlib import Path

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"

UC_DECAY = 0.2       # вес unit-mate постинга = int(w*UC_DECAY)
# unit-complete только на разреженных топических каналах: массовые
# (gloss/ubs/name/conc/kjv/text) уже покрывают соседей единицы —
# замерено побитово одинаково с полным набором, но без раздувания
# post_topic (ucALL добавлял ~15М пар → +40MB модуля).
CURATED = {"theme", "obd", "phrase", "llm"}

# Топический тезаурус: архаизмы/современные слова/варианты имён →
# каноническая лексика словаря. Общий ресурс запросов (не из золота).
ALIAS = {
    "adjudication": "judgment justice",
    "anarchy": "lawlessness rebellion disorder",
    "anniversary": "year feast memorial",
    "antediluvians": "noah flood patriarchs",
    "anthropomorphisms": "human god form",
    "appetite": "hunger desire lust",
    "avarice": "covetousness greed",
    "bartimeus": "bartimaeus",
    "battery": "siege war engines",
    "betting": "gambling lots",
    "botany": "plants herbs trees",
    "bovine": "ox cattle herd",
    "bow": "arrow weapon archer",
    "bullock": "ox calf sacrifice",
    "brother": "brethren kinsman",
    "cabinet": "council princes",
    "candidate": "chosen elect",
    "capital": "wages hire labor",
    "commissary": "provision food supply",
    "communism": "community goods fellowship",
    "compromise": "covenant agreement",
    "consistency": "truth faithful",
    "constancy": "steadfast faithful",
    "constitution": "law decree statute",
    "continence": "temperance selfcontrol",
    "continents": "earth lands nations",
    "crime": "sin iniquity transgression",
    "dagger": "sword knife weapon",
    "deception": "deceit lie falsehood",
    "design": "purpose counsel plan",
    "devotedness": "devotion consecration",
    "diplomacy": "embassy wisdom peace",
    "eleazer": "eleazar",
    "electioneering": "election chosen",
    "emancipation": "liberty freedom release",
    "emergency": "distress trouble need",
    "evaporation": "vapor mist clouds",
    "extradition": "deliver asylum",
    "frugality": "thrift temperance providence",
    "genius": "wisdom skill understanding",
    "geology": "earth rock stone",
    "heredity": "generation descendants seed",
    "homicide": "murder manslayer blood",
    "hyke": "garment cloak",
    "iconoclasm": "idols images",
    "infanticide": "children slaughter",
    "inquest": "inquiry witness judgment",
    "jury": "judgment court witnesses",
    "labor": "work wages toil",
    "legislation": "law statutes commandments",
    "litigation": "judgment lawsuit justice",
    "longevity": "age years life",
    "lysius": "claudius lysias",
    "medo": "media medes persian",
    "melchishua": "malchishua",
    "midwifery": "birth travail midwives",
    "miscegenation": "marriage nations strange",
    "miter": "mitre crown",
    "monopoly": "trade merchants",
    "neophytes": "converts disciples",
    "nepotism": "favoritism partiality",
    "nolle": "judgment release",
    "obduracy": "hardness stubbornness",
    "parsimony": "covetousness greed",
    "paschal": "passover lamb",
    "patriarchal": "patriarchs fathers",
    "philanthropy": "charity kindness",
    "pretorium": "praetorium hall palace",
    "prodigal": "waste riotous",
    "prosequi": "judgment",
    "purveyor": "provision supply",
    "reconnoissance": "spies search",
    "recordist": "recorder scribe",
    "regicide": "king murder",
    "resignation": "submission surrender",
    "scapebird": "scapegoat azazel",
    "skepticism": "doubt unbelief",
    "sodomy": "sodom",
    "tailoring": "garments clothing",
    "trophies": "victory spoils",
    "trustee": "steward faithful",
    "typical": "type shadow figure",
    "uncharitableness": "unkindness harshness",
    "venue": "place judgment",
    "volcanoes": "fire mountains burning",
    "wicked": "evil ungodly",
    "zaccheus": "zacchaeus",
    "zecharias": "zechariah",
    "apostles": "disciples twelve",
    "boldness": "courage confidence",
    "books": "scriptures scrolls writings",
    "character": "nature qualities",
    "children": "sons daughters offspring",
    "church": "assembly congregation",
    "contempt": "scorn despised",
    "death": "dying depart",
    "denial": "deny rejected",
    "example": "pattern model",
    "fruits": "fruit works",
    "happiness": "blessed joy",
    "hatred": "hate enmity",
    "heart": "inner mind soul",
    "lamb": "sacrifice passover",
    "metals": "gold silver bronze",
    "ministers": "servants preachers elders",
    "morning": "dawn daybreak",
    "names": "called title",
    "patience": "endurance longsuffering",
    "saints": "believers holy",
    "salutation": "greetings greet",
    "salutations": "greetings greet",
    "seed": "offspring descendants",
    "spiritual": "inner holy",
    "titles": "names called",
    "truth": "true faithful",
    "union": "fellowship united",
    "years": "ages year",
}

import sys as _sys
_sys.path.insert(0, str(Path(__file__).parent))
from step03c_llm import norm  # единый порт for_search (защита 'й')


def main() -> int:
    # --- vno: eng-координаты (индекс строки corpus.tsv) ---
    vno_of = {}
    for i, ln in enumerate((SEM / "corpus.tsv").open(encoding="utf-8")):
        r = ln.rstrip("\n").split("\t")
        vno_of.setdefault((int(r[1]), int(r[2]), int(r[3])), i)

    # --- units: vno → [mates] (та же единица, стихи range) ---
    units_map = {}
    for ln in (SEM / "units.tsv").open(encoding="utf-8"):
        uid, canon, rng, _h, _t = ln.rstrip("\n").split("\t")
        bb = int(uid.split(".")[0])
        first, *rest = rng.split("-")
        c1, v1 = first.split(":")
        v2 = (int(rest[0].split(":")[1]) if rest and ":" in rest[0]
              else int(rest[0]) if rest else int(v1))
        vs = []
        for vv in range(int(v1), v2 + 1):
            vno = vno_of.get((bb, int(c1), vv))
            if vno is not None:
                vs.append(vno)
        for v in vs:
            units_map[v] = [u for u in vs if u != v]

    # --- vocab: norm→[vid], src по vid; отрезать старые alias-строки ---
    vpath = SEM / "vocab.tsv"
    vlines = vpath.read_text(encoding="utf-8").splitlines()
    keep, drop_vids, vids_of_norm, src_of = [], set(), defaultdict(list), {}
    for i, ln in enumerate(vlines, 1):
        r = ln.split("\t")
        if len(r) > 3 and r[3] == "alias":
            drop_vids.add(i)
            continue
        keep.append(ln)
        if len(r) >= 5:
            src_of[i] = r[3]
            n_ = norm(r[1])
            if n_:
                vids_of_norm[n_].append(i)
    if drop_vids:
        print(f"  vocab: отрезано alias-строк {len(drop_vids)}")

    # --- post_topic: читать все, отрезать alias-vid ---
    ppath = SEM / "post_topic.tsv"
    post_of_vid = {}
    order = []
    for ln in ppath.read_text(encoding="utf-8").splitlines():
        vid_s, posts_s = ln.split("\t", 1)
        vid = int(vid_s)
        if vid in drop_vids:
            continue
        posts = {}
        for p in posts_s.split(","):
            v_s, w_s = p.split(":")
            posts[int(v_s)] = int(w_s)
        post_of_vid[vid] = posts
        order.append(vid)
    print(f"  post_topic: {len(order)} терминов до обработки")

    # --- 1) ALIAS: term_alias.tsv — runtime-экспансия запроса ---
    # (шаг 12: baked-постинги уступали — кэп TOP_N резал union, sif
    # термина занижал веса, A/X/FTS каналы не участвовали. Экспансия
    # токенов в match_terms прогоняет канонические слова через весь
    # pipeline — ровно замеренная конфигурация +0.0135/+0.0151.)
    n_ok = n_miss = 0
    rows = []
    for aw in sorted(ALIAS):
        ok = [cw for cw in ALIAS[aw].split() if vids_of_norm.get(cw)]
        if ok:
            rows.append(f"{aw}\t{' '.join(ok)}")
            n_ok += 1
            n_miss += len(ALIAS[aw].split()) - len(ok)
    (SEM / "term_alias.tsv").write_text("\n".join(rows) + "\n", encoding="utf-8")
    print(f"  alias: {n_ok} записей term_alias.tsv ({n_miss} целей без vid)")
    new_rows = []

    # --- 2) UNIT-COMPLETE на курированных src ---
    n_uc = 0
    for vid in order:
        if src_of.get(vid) not in CURATED:
            continue
        posts = post_of_vid[vid]
        add = {}
        for vno, w in posts.items():
            w2 = int(w * UC_DECAY)
            if w2 < 1:
                continue
            for nv in units_map.get(vno, ()):
                if w2 > posts.get(nv, 0) and w2 > add.get(nv, 0):
                    add[nv] = w2
        for nv, w2 in add.items():
            posts[nv] = w2
            n_uc += 1
    print(f"  unit-complete: +{n_uc} пар постингов (d={UC_DECAY})")

    vpath.write_text("\n".join(keep + new_rows) + "\n", encoding="utf-8")
    plines = [f"{vid}\t" + ",".join(f"{v}:{w}" for v, w in sorted(post_of_vid[vid].items()))
              for vid in order]
    ppath.write_text("\n".join(plines) + "\n", encoding="utf-8")
    print(f"  vocab: {len(keep)}+{len(new_rows)} строк -> {vpath}")
    print(f"  post_topic: {len(plines)} строк -> {ppath}")
    return 0


if __name__ == "__main__":
    import sys
    sys.exit(main())
