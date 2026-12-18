#!/usr/bin/env py
"""step03b_cardcat.py: картотека → post_topic.tsv (ADR 0032, шаг 1).

Каналы (всё на сборке, рантайм получает готовые постинги):
- mention : term_norm = имени entity_names → verse_mentions (w=255;
            v=0 надписания → v=1). verse_mentions — eng-координаты.
- eid     : idx_dict field='eid' 'Name@Ref' → name → term vid →
            eid-постинги step-orig-idx (w=200).
- strong  : термин→ключи dStrong (госс лексикона / entity.strongs) →
            idx strong-постинги; вес убывает от частотности ключа,
            n>4000 — отбрасываем (H3068 и пр. заливают выдачу).
- domain  : UBS-домен-термин → ключи с этим sense_domain → strongs →
            стихи (w = 0.6·strong_weight, ключи кэпом по частоте).
- xref    : 1 шаг распространения — топ-стихи термина дают затухающий
            бонус 0.35 своим топ-перекрёстным ссылкам (pairs edges.sqlite,
            g = bid·1e7 + ch·1e4 + v, eng-координаты, топ-8 на стих).

Выход: work/strongs/semantic/post_topic.tsv
       term_vid \t vno1:w1,vno2:w2,…   (w int 0..255, ≤TOP_N_TOPIC пар)
step03 упаковывает в post_topic тем же Δvarint+int8 блобом, что post_sem.
"""

import os
import bisect
import json
import math
import re
import sqlite3
import sys
from collections import defaultdict
from pathlib import Path

import numpy as np

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"
KNOW = DATA / "modules" / "knowledge.sb"
IDX = DATA / "work" / "strongs" / "orig" / "step-orig-idx.sb"
LEX = DATA / "work" / "strongs" / "lexicon" / "strongs-step.sb"
LEX_RU = DATA / "work" / "strongs" / "lexicon" / "strongs-step-ru.sb"
UBS_BOUND = DATA / "work" / "strongs" / "lexicon" / "ubs-senses-bound.json"
EDGES = DATA / "work" / "xrefs" / "edges.sqlite"
EN = DATA / "modules" / "engbsb.sb"
USFM_DIR = DATA / "sources" / "engbsb"

TOP_N_TOPIC = 60       # постингов на термин (src='text')
TOP_N_CORE = 120       # постингов на термин ядра (name/gloss/ubs/phrase)
XREF_DECAY = 0.35
XREF_K = 8             # топ-соседей xref на стих
XREF_SRC_TOP = 20      # стихов-источников xref на термин
STRONG_N_MAX = 4000    # ключи чаще — не несут сигнала темы
DOMAIN_KEYS_CAP = 400  # ключей на домен (по редкости)

# приоритет источника при выборе vid для нормализованного слова (шаг 5.2);
# theme/obd/kjv/conc — термины Шага 10 (тематические словари и конкорданции)
SRC_PRIO = {
    "name": 0, "gloss": 1, "ubs": 2, "theme": 3, "obd": 3,
    "phrase": 4, "kjv": 5, "asv": 5, "conc": 5, "text": 6, "var": 7,
}
SRC_STRONGS = DATA / "sources" / "strongs"
KJV_DIR = DATA / "sources" / "eng-kjv2006"
# Решение владельца 2026-12-15: dict-themes (Manser), aquifer-obd
# (Tyndale OBD) и biblica-keyterms исключены из сборки — все три
# CC BY-SA 4.0, лицензия поставляемого индекса должна быть чистой
# полностью (biblica давал всего 6 zip-постингов, потеря ничтожна).
# Список пуст намеренно: zip-канал тематических словарей отключён.
THEME_ZIPS: list[tuple[Path, str]] = []
import zipfile  # noqa: E402  (локально: нужен только новым каналам)

sys.path.insert(0, str(Path(__file__).parent))
from step01_corpus import norm  # единая нормализация со словарём

TOPICAL = DATA / "sources" / "topical"
BOOKS_TSV = Path(__file__).resolve().parents[3] / "data" / "profiles" / "books.tsv"


def rvarint(buf: bytes, pos: list[int]) -> int:
    shift = 0
    val = 0
    while True:
        b = buf[pos[0]]
        pos[0] += 1
        val |= (b & 0x7F) << shift
        if not b & 0x80:
            return val
        shift += 7


def strong_weight(n: int) -> int:
    """Вес постинга ключа dStrong с n стихами: редкие — 200, частые
    затухают по логу до 0 при n=4000. Шаг 11.3: массовые ключи (n>80)
    ограничены потолком 195, чтобы не вытеснять курированные
    словарные ссылки (dict-themes/OBD/key_refs, веса 235–245)."""
    if n > STRONG_N_MAX or n <= 0:
        return 0
    w = int(200 * (math.log(STRONG_N_MAX + 1) - math.log(n)) / math.log(STRONG_N_MAX + 1)) or 1
    return min(w, 195) if n > 80 else w


def main() -> int:
    import argparse

    ap = argparse.ArgumentParser()
    # clean-eval (default): без Nave/Torrey — честный замер гейта.
    # release: открытые топик-индексы включаются в поставку пользователю.
    ap.add_argument("--profile", choices=["clean-eval", "release"], default="clean-eval")
    args = ap.parse_args()
    # --- verse_no ↔ eng-координаты (как off_verse: индекс строки corpus) ---
    corpus = [l.rstrip("\n").split("\t") for l in (SEM / "corpus.tsv").open(encoding="utf-8")]
    vno_of = {}
    for i, r in enumerate(corpus):
        vno_of.setdefault((int(r[1]), int(r[2]), int(r[3])), i)
    # --- словарь: norm(term) → vid (1-based, как term_norm) ---
    # шаг 5.2: одно norm может иметь несколько vid (name+gloss+ubs+text);
    # постинги вешаем на vid с лучшим приоритетом источника.
    vid_of_norm = {}
    src_of_vid = {}
    for i, r in enumerate((SEM / "vocab.tsv").open(encoding="utf-8"), 1):
        t = r.rstrip("\n").split("\t")
        src = t[3] if len(t) > 3 else "text"
        src_of_vid[i] = src
        n_ = norm(t[1])
        cur = vid_of_norm.get(n_)
        if cur is None or SRC_PRIO.get(src, 9) < SRC_PRIO.get(src_of_vid[cur], 9):
            vid_of_norm[n_] = i
    vidnorm_count = len(vid_of_norm)
    print(f"vocab norms: {vidnorm_count}", flush=True)

    # --- каталог книг: code → book_id (OSIS/usfm верхний регистр) ---
    en = sqlite3.connect(f"file:{EN}?mode=ro", uri=True)
    bid_of_code = {c.upper(): b for b, c in en.execute("SELECT book_id, code FROM books")}
    bid_of_title = {t.lower(): b for b, c, t in en.execute("SELECT book_id, code, title FROM books")}

    # --- step-orig-idx: verse_of_token + постинги по полю ---
    ix = sqlite3.connect(f"file:{IDX}?mode=ro", uri=True)
    offs = []  # (first, n, bid, ch, vs)
    for b, c, v, f, n in ix.execute("SELECT book_id, chapter, verse, first, n FROM idx_off ORDER BY first"):
        offs.append((f, n, b, c, v))
    firsts = [o[0] for o in offs]

    def verse_of(t: int):
        i = bisect.bisect_right(firsts, t) - 1
        if i < 0:
            return None
        f, n, b, c, v = offs[i]
        return (b, c, v) if t < f + n else None

    def postings(field: str, vid: int) -> list[int]:
        """ordиналы токенов → уникальные vno (v=0 надписания → v=1).
        idx_post: чистый Δvarint-список ординалов, байта веса нет."""
        row = ix.execute("SELECT blob FROM idx_post WHERE field=? AND vid=?", (field, vid)).fetchone()
        if not row:
            return []
        blob, pos, prev, out, seen = row[0], [0], 0, [], set()
        while pos[0] < len(blob):
            prev += rvarint(blob, pos)
            v = verse_of(prev)
            if v is None:
                continue
            b, c, vs = v
            key = (b, c, vs if vs > 0 else 1)
            vno = vno_of.get(key)
            if vno is not None and vno not in seen:
                seen.add(vno)
                out.append(vno)
        return out

    # словари idx_dict по полю
    dict_of = {}
    for field, vid, text in ix.execute("SELECT field, vid, text FROM idx_dict"):
        dict_of[(field, text)] = vid

    # --- eid-постинги: name → [vno…] ---
    print("eid postings …", flush=True)
    eid_posts = {}
    for (field, text), vid in dict_of.items():
        if field != "eid":
            continue
        name = norm(re.sub(r"@.*", "", text))
        eid_posts.setdefault(name, []).append(vid)
    eid_verses = {}
    for name, vids in eid_posts.items():
        vs = []
        for vid in vids:
            vs += postings("eid", vid)
        eid_verses[name] = list(dict.fromkeys(vs))
    print(f"  eids: {len(eid_verses)} имён", flush=True)

    # --- strong-постинги лениво: estrong → [vno…] (кэш) ---
    strong_cache = {}

    def strong_verses(estr: str) -> list[int]:
        if estr not in strong_cache:
            vid = dict_of.get(("strong", estr))
            strong_cache[estr] = postings("strong", vid) if vid else []
        return strong_cache[estr]

    # --- knowledge: имена сущностей + strongs + verse_mentions ---
    print("knowledge …", flush=True)
    kn = sqlite3.connect(f"file:{KNOW}?mode=ro", uri=True)
    # омонимы: 'Aaron' → person:Aaron (canonical) и place:Arnon (alias);
    # canonical имена идут первыми, alias — только своей сущности (5.2/6.2)
    eid_of_name = defaultdict(list)  # term_norm → entity_ids
    for entity_id, name, lang, kind in kn.execute(
        "SELECT entity_id, name, lang, kind FROM entity_names"
    ):
        n = norm(name)
        if n:
            eid_of_name[n].append((kind != "alias", entity_id))
    for n_, lst in eid_of_name.items():
        lst.sort(key=lambda p: -int(p[0]))
        eid_of_name[n_] = [e for _, e in lst]
    strongs_of_entity = {}
    desc_of_entity = {}  # шаг 6.2: eid → "en ru" описание (лицензия: build-only)
    for eid_, typ, strongs, sdesc, md in kn.execute(
        "SELECT id, type, strongs, short_description, metadata FROM entities"
    ):
        if strongs:
            strongs_of_entity[eid_] = (typ, strongs.split())
        parts = [sdesc or ""]
        try:
            m = json.loads(md) if md else {}
            parts.append(m.get("short_description_ru") or "")
        except (json.JSONDecodeError, TypeError):
            pass
        d = " ".join(p for p in parts if p).strip()
        if d:
            desc_of_entity[eid_] = d
    vm = defaultdict(list)  # entity_id → [vno…]
    n_vm = 0
    for book, ch, vs, eid_ in kn.execute(
        "SELECT book, chapter, verse, entity_id FROM verse_mentions"
    ):
        b = bid_of_code.get(str(book).upper())
        if b is None:
            continue
        key = (b, ch, vs if vs > 0 else 1)
        vno = vno_of.get(key)
        if vno is not None:
            vm[eid_].append(vno)
            n_vm += 1
    print(f"  mentions: {n_vm} mapped, entities: {len(strongs_of_entity)}", flush=True)

    # --- лексикон: gloss-термин→ключи, домен→ключи, ключ→estrong,
    #     контент-слова глосс→ключи (steal → 'to steal') — EN+RU ---
    print("lexicon …", flush=True)
    STOP = {
        "to", "the", "of", "a", "an", "in", "on", "for", "by", "with",
        "and", "or", "is", "be", "that", "who", "whom", "as", "at",
        "from", "into", "unto", "upon", "one", "any", "some",
    }
    keys_of_gloss = defaultdict(set)
    keys_of_glossword = defaultdict(set)
    keys_of_domain = defaultdict(set)
    estr_of_key = {}
    for lex_path in (LEX, LEX_RU):
        lx = sqlite3.connect(f"file:{lex_path}?mode=ro", uri=True)
        for key, estr, gloss, dom in lx.execute(
            "SELECT key, estrong, gloss, sense_domain FROM lex"
        ):
            if estr:
                estr_of_key[key] = estr
            if gloss:
                ng = norm(gloss)
                keys_of_gloss[ng].add(key)
                for w in ng.split():
                    if len(w) >= 3 and w not in STOP:
                        keys_of_glossword[w].add(key)
            for d in (dom or "").split(";"):
                d = d.strip()
                if d:
                    keys_of_domain[norm(d)].add(key)
        lx.close()

    # --- xref-граф: verse → топ-K соседей по score ---
    # Шаг 11.1: OpenBible cross_references (CC-BY, голосование) — 44k+
    # надёжных пар вместо консенсуса edges.sqlite (29k, score>=4.0);
    # + параллельные места ParallelPassages.xml как высоковесные связи.
    print("xrefs …", flush=True)
    adj = defaultdict(list)  # vno → [(score, vno2)]
    n_adj = 0

    def ob_to_vno(s: str):
        p = s.split(".")
        if len(p) != 3:
            return None
        name = p[0].strip().lower()
        bid = bid_of_code.get(name.upper()) or bid_of_title.get(name)
        if bid is None:
            for k, v in bid_of_title.items():
                if k.startswith(name):
                    bid = v
                    break
        if bid is None:
            return None
        try:
            return vno_of.get((bid, int(p[1]), int(p[2])))
        except ValueError:
            return None

    OB = DATA / "sources" / "openbible-xrefs" / "cross_references.txt"
    if OB.exists():
        import csv
        with OB.open(encoding="utf-8") as f:
            rd = csv.reader(f, delimiter="\t")
            next(rd, None)
            for row in rd:
                if len(row) < 3:
                    continue
                a, z = ob_to_vno(row[0]), ob_to_vno(row[1])
                try:
                    score = float(row[2])
                except ValueError:
                    continue
                if a is None or z is None or score < 5:
                    continue
                adj[a].append((score, z))
                adj[z].append((score, a))
                n_adj += 1
        print(f"  OpenBible pairs (votes>=5): {n_adj}", flush=True)
    else:
        ed = sqlite3.connect(f"file:{EDGES}?mode=ro", uri=True)
        for g1, g2, score in ed.execute(
            "SELECT g1, g2, score FROM pairs WHERE score >= 4.0"
        ):
            # канонический декод g (build_consensus.py): bid·1e7 + ch·1e4 + v
            b1, c1, v1 = g1 // 10_000_000, (g1 // 10_000) % 1000, g1 % 10_000
            b2, c2, v2 = g2 // 10_000_000, (g2 // 10_000) % 1000, g2 % 10_000
            a = vno_of.get((b1, c1, v1))
            z = vno_of.get((b2, c2, v2))
            if a is None or z is None:
                continue
            adj[a].append((score, z))
            adj[z].append((score, a))
            n_adj += 1
        print(f"  edges.sqlite fallback pairs: {n_adj}", flush=True)

    # Шаг 11.2: параллельные места (синоптика, цитаты ВЗ в НЗ) —
    # точный связующий граф, высокий вес (как голоса xref)
    PARA = DATA / "sources" / "ParallelPassages.xml"
    n_par = 0
    if PARA.exists():
        xml = PARA.read_text(encoding="utf-8-sig")
        groups = re.findall(r"<Passage>(.*?)</Passage>", xml, flags=re.S)
        for g in groups:
            vs: set[int] = set()
            for ref in re.findall(r"<Verse[^>]*>([^<]+)</Verse>", g):
                m = re.match(r"^([1-3]?[A-Z]{2,3})\s+(\d+):(\d+)(?:-(\d+))?$", ref.strip())
                if not m:
                    continue
                bid = bid_of_code.get(m.group(1))
                if bid is None:
                    continue
                ch, v1 = int(m.group(2)), int(m.group(3))
                v2 = int(m.group(4)) if m.group(4) else v1
                for v in range(v1, min(v2, v1 + 10) + 1):
                    vno = vno_of.get((bid, ch, v))
                    if vno is not None:
                        vs.add(vno)
            if len(vs) < 2:
                continue
            for a in vs:
                for z in vs:
                    if a != z:
                        adj[a].append((50.0, z))
                        n_par += 1
        print(f"  параллельных связей: {n_par}, групп: {len(groups)}", flush=True)

    for k in adj:
        adj[k].sort(reverse=True)
        del adj[k][XREF_K:]
    print(f"  pairs accepted: {n_adj + n_par}, verses with xrefs: {len(adj)}", flush=True)

    # --- шаг 5.1: ранжирование постингов до среза TOP_N ---
    # cent(vno): центральность стиха в графе xrefs (in-degree по score).
    deg = [0.0] * len(corpus)
    for vno, nbrs in adj.items():
        deg[vno] = sum(s for s, _ in nbrs)
    def cent(vno: int) -> int:
        return min(30, int(5 * math.log1p(deg[vno])))

    # sem_bonus(vid,vno): косинус вектора термина к вектору стиха (0..25).
    # Эмбеддинги уже L2-нормированы сборкой; считаем svec = V @ T[vid] лениво.
    print("loading embeddings for sem_bonus …", flush=True)
    V = np.asarray(np.load(SEM / "verse_emb.npy", mmap_mode="r"), dtype=np.float32)
    T = np.load(SEM / "term_emb.npy", mmap_mode="r")
    nv = np.linalg.norm(V, axis=1, keepdims=True)
    nv[nv == 0] = 1.0
    VN = V / nv
    del V
    svec_cache: dict[int, np.ndarray] = {}

    n_T = len(T)  # новые термины Шага 10 ещё не имеют вектора (step03 синтезирует)

    def sem_bonus(vid: int, vno: int) -> int:
        if vid > n_T:
            return 0
        sv = svec_cache.get(vid)
        if sv is None:
            tv = np.array(T[vid - 1], dtype=np.float32)
            n = float(np.linalg.norm(tv))
            if n > 0:
                tv /= n
            sv = VN @ tv
            svec_cache[vid] = sv
        c = float(sv[vno])
        return max(0, min(25, int(round(25 * c)))) if c > 0 else 0

    # --- сборка постингов по терминам ---
    print("assembling postings …", flush=True)
    topic: dict[int, dict[int, int]] = defaultdict(dict)

    def put(vid: int, vno: int, w: int) -> None:
        cur = topic[vid].get(vno, 0)
        if w > cur:
            topic[vid][vno] = w

    # mention + entity strongs
    for n_, eids in eid_of_name.items():
        vid = vid_of_norm.get(n_)
        if vid is None:
            continue
        for e in eids:
            for vno in vm.get(e, ()):
                put(vid, vno, min(255, 200 + cent(vno) + sem_bonus(vid, vno)))
            for s in strongs_of_entity.get(e, (None, []))[1]:
                sw = strong_weight(len(strong_verses(s)))
                if sw:
                    for vno in strong_verses(s):
                        put(vid, vno, min(240, int(sw * 0.8) + cent(vno)))
    # eid → имена → vid
    for name, vs in eid_verses.items():
        vid = vid_of_norm.get(name)
        if vid is None:
            continue
        for vno in vs:
            put(vid, vno, min(245, 170 + cent(vno) + sem_bonus(vid, vno)))
    # gloss → strong-постинги (точный госс: полный вес)
    for n_, keys in keys_of_gloss.items():
        vid = vid_of_norm.get(n_)
        if vid is None:
            continue
        for k in keys:
            estr = estr_of_key.get(k)
            if not estr:
                continue
            vs = strong_verses(estr)
            sw = strong_weight(len(vs))
            if not sw:
                continue
            for vno in vs:
                put(vid, vno, min(240, sw + cent(vno)))
    # контент-слово глосса → strong-постинги (0.75 — слабее точного)
    for n_, keys in keys_of_glossword.items():
        vid = vid_of_norm.get(n_)
        if vid is None:
            continue
        for k in keys:
            estr = estr_of_key.get(k)
            if not estr:
                continue
            vs = strong_verses(estr)
            sw = strong_weight(len(vs))
            if not sw:
                continue
            for vno in vs:
                put(vid, vno, min(240, int(sw * 0.75) + cent(vno)))
    # domain → ключи → strong-постинги
    for n_, keys in keys_of_domain.items():
        vid = vid_of_norm.get(n_)
        if vid is None:
            continue
        rare = sorted(keys, key=lambda k: len(strong_verses(estr_of_key.get(k, ""))) or 0)[:DOMAIN_KEYS_CAP]
        for k in rare:
            estr = estr_of_key.get(k)
            if not estr:
                continue
            vs = strong_verses(estr)
            sw = strong_weight(len(vs))
            if not sw:
                continue
            for vno in vs:
                put(vid, vno, min(240, int(sw * 0.6) + cent(vno)))
    # --- шаг 6.1: ubs-senses-bound — refs_eng + glosses_en → post_topic ---
    # refs_eng: [[book_id, chapter, verse]] в eng-координатах — явные
    # стихи конкретного лексического смысла (самый точный сигнал).
    print("ubs-senses-bound …", flush=True)
    n_ubrefs = 0
    if UBS_BOUND.exists():
        bound = json.loads(UBS_BOUND.read_text(encoding="utf-8"))
        for key, senses in bound.items():
            estr = estr_of_key.get(key) or ""
            svs = strong_verses(estr) if estr else []
            sw = strong_weight(len(svs))
            for sense in senses if isinstance(senses, list) else ():
                vids = set()
                for g in sense.get("glosses_en") or ():
                    ng = norm(g)
                    if ng in vid_of_norm:
                        vids.add(vid_of_norm[ng])
                    for w in ng.split():
                        if len(w) >= 3 and w not in STOP and w in vid_of_norm:
                            vids.add(vid_of_norm[w])
                if not vids:
                    continue
                for b, c, v in sense.get("refs_eng") or ():
                    vno = vno_of.get((int(b), int(c), int(v) or 1))
                    if vno is None:
                        continue
                    for vid in vids:
                        put(vid, vno, min(255, 238 + cent(vno)))
                    n_ubrefs += 1
                if sw:
                    for vno in svs:
                        for vid in vids:
                            put(vid, vno, min(240, sw + cent(vno)))
        print(f"  refs_eng постингов: {n_ubrefs}", flush=True)

    # --- шаг 6.2: инверт-индекс описаний сущностей (build-only!) ---
    # Текст short_description читается только на сборке; в модуль идут
    # числа (term_vid, vno, weight). Слова-дескрипторы сущности несут её
    # топ-стихи: 'calf'/'priest' в описании Аарона → стихи Аарона.
    print("entity descriptions …", flush=True)
    df: dict[str, int] = defaultdict(int)
    desc_words: dict[str, set[str]] = {}
    for e, d in desc_of_entity.items():
        ws = {w for w in norm(d).split() if len(w) >= 3 and w not in STOP}
        desc_words[e] = ws
        for w in ws:
            df[w] += 1
    n_desc = max(1, len(desc_words))
    n_dpost = 0
    for e, ws in desc_words.items():
        for w in ws:
            if df[w] > 150:
                continue
            vid = vid_of_norm.get(w)
            if vid is None:
                continue
            wgt = min(200, int(30 + 140 * math.log((n_desc + 1) / (df[w] + 1)) / math.log(n_desc + 1)))
            for vno in vm.get(e, ())[:25]:
                put(vid, vno, min(240, wgt + cent(vno)))
                n_dpost += 1
    print(f"  desc-постингов: {n_dpost}", flush=True)

    # --- шаг 6.3: заголовки секций BSB из USFM-источника ---
    # В engbsb.sb блок хранит только маркер — текст берём из .usfm:
    # строки '\s1 The Creation'. Диапазон: от первого \v после маркера
    # до следующего s1/s2/ms/d в той же главе.
    print("USFM section headings …", flush=True)
    headings = []  # (book_id, chapter, text, v_start, v_end)
    ch_verses: dict[tuple[int, int], int] = {}  # (b,c) → max verse
    if USFM_DIR.exists():
        for fp in sorted(USFM_DIR.glob("*engbsb.usfm")):
            mcode = re.match(r"\d+-([A-Z0-9]+)engbsb", fp.name)
            if not mcode:
                continue
            bid = bid_of_code.get(mcode.group(1))
            if bid is None:
                continue
            cur_ch = cur_v = None
            pend = None  # индекс heading, ждущего первый стих (сброс на файл)
            for ln in fp.open(encoding="utf-8", errors="replace"):
                ln = ln.strip()
                if ln.startswith("\\c "):
                    cur_ch = int(ln.split()[1].split(".")[0])
                    cur_v = None
                elif ln.startswith("\\v "):
                    cur_v = int(ln.split()[1].split("-")[0].split(".")[0])
                    ch_verses[(bid, cur_ch)] = max(ch_verses.get((bid, cur_ch), 0), cur_v)
                    if pend is not None and headings[pend][3] == 0:
                        headings[pend] = headings[pend][:3] + (cur_v, 0)
                        pend = None
                elif re.match(r"\\(s1|s2|ms)\b", ln):
                    txt = re.sub(r"\\[a-z0-9]+\*?\s*", "", ln[3:]).strip()
                    if txt:
                        headings.append((bid, cur_ch or 0, txt, 0, 0))
                        pend = len(headings) - 1
                elif ln.startswith("\\d"):
                    pend = None
        # v_end: до первого стиха следующего заголовка той же главы
        by_ch: dict[tuple[int, int], list[int]] = defaultdict(list)
        for i, (b, c, _, vs, _) in enumerate(headings):
            by_ch[(b, c)].append(i)
        for idxs in by_ch.values():
            for j, i in enumerate(idxs):
                b, c, txt, vs, _ = headings[i]
                nxt = headings[idxs[j + 1]][3] if j + 1 < len(idxs) else 0
                ve = (nxt - 1) if nxt > vs else ch_verses.get((b, c), vs)
                headings[i] = (b, c, txt, vs, max(vs, ve))
    n_hpost = 0
    for b, c, txt, vs, ve in headings:
        if vs == 0:
            continue
        for w in set(norm(txt).split()):
            if len(w) < 3 or w in STOP:
                continue
            vid = vid_of_norm.get(w)
            if vid is None:
                continue
            for v in range(vs, ve + 1):
                vno = vno_of.get((b, c, v))
                if vno is not None:
                    put(vid, vno, min(240, 160 + cent(vno)))
                    n_hpost += 1
    print(f"  headings: {len(headings)}, постингов: {n_hpost}", flush=True)

    # --- шаг 10.1: тематические словари (Dictionary of Bible Themes,
    # Tyndale OBD, Biblica key terms) — заголовок статьи → её bible-ref
    # маркеры. Независимые от Nave/Torrey источники: чистое покрытие.
    print("theme dictionaries …", flush=True)

    def parse_bbcccvvv(s: str) -> int | None:
        if not s or len(s) != 8 or not s.isdigit():
            return None
        b, c, v = int(s[:2]), int(s[2:5]), int(s[5:8])
        return vno_of.get((b, c, v if v > 0 else 1))

    n_art = n_art_p = 0
    for zp, src in THEME_ZIPS:
        if not zp.exists():
            continue
        w_base = 242 if src == "theme" else 236
        with zipfile.ZipFile(zp) as z:
            for nm in z.namelist():
                if not nm.endswith(".content.json"):
                    continue
                try:
                    items = json.loads(z.read(nm).decode("utf-8"))
                except (json.JSONDecodeError, UnicodeDecodeError):
                    continue
                for it in items:
                    title = re.sub(r"^\d+:\s*", "", it.get("title") or "")
                    title = re.sub(r"\s*\(.*?\)\s*$", "", title).strip()
                    if not title:
                        continue
                    vnos: set[int] = set()
                    for m in re.finditer(
                        r'data-start-ref="(\d{8})"\s+data-end-ref="(\d{8})"',
                        it.get("content") or "",
                    ):
                        v1, v2 = parse_bbcccvvv(m.group(1)), parse_bbcccvvv(m.group(2))
                        if v1 is None:
                            continue
                        if v2 is not None and 0 <= v2 - v1 <= 25:
                            vnos.update(range(v1, v2 + 1))
                        else:
                            vnos.add(v1)
                    if not vnos:
                        continue
                    n_art += 1
                    nt = norm(title)
                    tids = [vid_of_norm[nt]] if nt in vid_of_norm else []
                    for w in nt.split():
                        if len(w) >= 3 and w not in STOP and w in vid_of_norm:
                            tids.append(vid_of_norm[w])
                    for vid in dict.fromkeys(tids):
                        for vno in vnos:
                            put(vid, vno, min(240, w_base + cent(vno)))
                            n_art_p += 1
    print(f"  статей с refs: {n_art}, постингов: {n_art_p}", flush=True)

    # --- шаг 10.1b: курированные key_references сущностей knowledge.sb ---
    print("entity key_references …", flush=True)
    n_kr = 0
    for eid_, md in kn.execute(
        "SELECT id, metadata FROM entities WHERE metadata IS NOT NULL"
    ):
        try:
            m = json.loads(md)
        except (json.JSONDecodeError, TypeError):
            continue
        refs = m.get("key_references") or []
        if not refs:
            continue
        vnos = {v for v in (parse_bbcccvvv(str(r)) for r in refs) if v is not None}
        if not vnos:
            continue
        names = [n_ for n_, eids in eid_of_name.items() if eid_ in eids]
        for n_ in names:
            vid = vid_of_norm.get(n_)
            if vid is None:
                continue
            for vno in vnos:
                put(vid, vno, min(255, 245 + cent(vno)))
                n_kr += 1
    print(f"  key_references постингов: {n_kr}", flush=True)

    # --- шаг 10.2: конкорданция переводов (BSB/KJV/Синодальный/РОБ) ---
    # lex_def corpus-en/corpus-ru: «word (n)» — какие ключи Стронга
    # переводят этим словом → их стихи. Мост KJV-лексики Nave в BSB.
    print("translation concordance …", flush=True)
    conc_words: dict[str, dict[str, int]] = defaultdict(lambda: defaultdict(int))
    for lex_path, dsrc in ((LEX, "corpus-en"), (LEX_RU, "corpus-ru")):
        if not lex_path.exists():
            continue
        lx = sqlite3.connect(f"file:{lex_path}?mode=ro", uri=True)
        for key, d in lx.execute(
            "SELECT key, def FROM lex_def WHERE def_source=?", (dsrc,)
        ):
            if not d:
                continue
            for m in re.finditer(r"([^\W\d_][^\W\d_'\- ]*)\s*\((\d+)\)", d):
                w = norm(m.group(1))
                if len(w) >= 2 and w not in STOP:
                    conc_words[w][key] += int(m.group(2))
        lx.close()
    n_conc_p = 0
    for w, keys in conc_words.items():
        vid = vid_of_norm.get(w)
        if vid is None:
            continue
        for k in keys:
            estr = estr_of_key.get(k)
            if not estr:
                continue
            vs = strong_verses(estr)
            if not vs or len(vs) > STRONG_N_MAX:
                continue
            for vno in vs:
                put(vid, vno, min(240, 180 + cent(vno)))
                n_conc_p += 1
    print(f"  слов конкорданции: {len(conc_words)}, постингов: {n_conc_p}", flush=True)

    # --- шаг 10.2b: лексика KJV (1611) прямо из USFM ---
    # Архаизмы вне BSB (adder, apothecary, bishop, kine, unicorn…) ищутся
    # по фактическим стихам KJV; координаты eng → vno_of, промахи — skip.
    print("KJV lexicon …", flush=True)
    n_kjv_p = 0
    if KJV_DIR.exists():
        for fp in sorted(KJV_DIR.glob("*.usfm")):
            mcode = re.match(r"\d+-([A-Z0-9]+)eng-kjv", fp.name)
            bid = bid_of_code.get(mcode.group(1)) if mcode else None
            if bid is None:
                continue
            ch = 0
            for ln in fp.open(encoding="utf-8", errors="replace"):
                if ln.startswith("\\c "):
                    ch = int(ln.split()[1].split(".")[0])
                elif ln.startswith("\\v "):
                    parts = ln.split(None, 2)
                    if len(parts) < 3 or not parts[1].isdigit():
                        continue
                    vno = vno_of.get((bid, ch, int(parts[1])))
                    if vno is None:
                        continue
                    txt = re.sub(r"\\f.*?\\f\*", " ", parts[2])
                    txt = re.sub(r"\\[a-z0-9]+\*?", " ", txt)
                    txt = re.sub(r'\|strong="[^"]*"', " ", txt)
                    for w in set(norm(txt).split()):
                        if len(w) < 2 or w in STOP:
                            continue
                        vid = vid_of_norm.get(w)
                        if vid is None:
                            continue
                        put(vid, vno, min(240, 170 + cent(vno)))
                        n_kjv_p += 1
    print(f"  KJV постингов: {n_kjv_p}", flush=True)

    # --- шаг 11.4: лексика ASV-1901 (американская орфография: ax, honor,
    # favor, labor, vapor, savior…) — постинги из USX в координатах eng.
    print("ASV lexicon …", flush=True)
    ASV_DIR = DATA / "sources" / "strongs" / "asv-bible" / "usx-english-only"
    n_asv_p = 0
    if ASV_DIR.exists():
        for fp in sorted(ASV_DIR.glob("*.usx")):
            xml = fp.read_text(encoding="utf-8", errors="replace")
            mb = re.search(r'<book code="([A-Z0-9]+)"', xml)
            bid = bid_of_code.get(mb.group(1)) if mb else None
            if bid is None:
                continue
            ch = 0
            # usx-english-only: голый текст между <verse number="N" .../>
            # и следующим маркером; разбиваем по этим маркерам
            parts = re.split(r'(<chapter number="\d+"[^/]*/>|<verse number="\d+"[^/]*/>)', xml)
            cur_vno = None
            for part in parts:
                mc = re.match(r'<chapter number="(\d+)"', part)
                mv = re.match(r'<verse number="(\d+)"', part)
                if mc:
                    ch = int(mc.group(1))
                elif mv:
                    cur_vno = vno_of.get((bid, ch, int(mv.group(1))))
                elif cur_vno is not None:
                    txt = re.sub(r"<note.*?</note>", " ", part, flags=re.S)
                    txt = re.sub(r"<[^>]+>", " ", txt)
                    for w in set(norm(txt).split()):
                        if len(w) < 2 or w in STOP:
                            continue
                        vid = vid_of_norm.get(w)
                        if vid is None:
                            continue
                        put(vid, cur_vno, min(240, 170 + cent(cur_vno)))
                        n_asv_p += 1
    print(f"  ASV постингов: {n_asv_p}", flush=True)

    # --- шаг 11.4: алиасы орфографических вариантов (UK↔US) ---
    # vid варианта (src=var в vocab) наследует постинги базовой формы,
    # чтобы «AX» находил стихи «axe», «HONOR» — «honour» и т.п.
    def variants_of(w: str) -> list[str]:
        out = []
        if w.endswith("our"):
            out.append(w[:-3] + "or")
        if w.endswith("or"):
            out.append(w[:-2] + "our")
        if w.endswith("ise"):
            out.append(w[:-3] + "ize")
        if w.endswith("ize"):
            out.append(w[:-3] + "ise")
        for a, b in (
            ("axe", "ax"), ("shew", "show"), ("judgement", "judgment"),
            ("worshipping", "worshiping"), ("counsellor", "counselor"),
            ("travelling", "traveling"), ("jeweller", "jeweler"),
            ("colours", "colors"), ("colour", "color"),
        ):
            if w == a:
                out.append(b)
            elif w == b:
                out.append(a)
        return out

    n_alias = 0
    for nm, vid in vid_of_norm.items():
        if src_of_vid.get(vid) != "var":
            continue
        for base in variants_of(nm):
            bv = vid_of_norm.get(base)
            if bv is None:
                continue
            for vno, w in topic.get(bv, {}).items():
                if w > topic.get(vid, {}).get(vno, 0):
                    topic.setdefault(vid, {})[vno] = w
                    n_alias += 1
    print(f"  алиас-постингов вариантов: {n_alias}", flush=True)

    # --- шаг 9: release-профиль добавляет открытые топик-индексы ---
    # Nave (PD, eval_topics.tsv уже содержит title→vno) и Torrey (PD,
    # «Book C:V» ссылки). Честный гейт мерится ТОЛЬКО на clean-eval.
    if args.profile == "release":
        print("release profile: +nave +torrey topical channels", flush=True)
        n_nav = 0
        nav = SEM / "eval_topics.tsv"
        if nav.exists():
            for ln in nav.open(encoding="utf-8"):
                t = ln.rstrip("\n").split("\t")
                vid = vid_of_norm.get(norm(t[0]))
                if vid is None or len(t) < 3:
                    continue
                for x in t[2].split(","):
                    put(vid, int(x), 250)
                    n_nav += 1
        print(f"  nave постингов: {n_nav}", flush=True)
        # Torrey: «Psalm 65:4» — имя книги → book_id по books.tsv
        import csv
        name_of = {}
        with BOOKS_TSV.open(encoding="utf-8-sig", newline="") as f:
            for r in csv.DictReader(f, delimiter="\t"):
                if r.get("order_list", "").strip().isdigit():
                    for k in ("name_en", "osis"):
                        if r.get(k):
                            name_of[r[k].strip().lower()] = int(r["order_list"])
        name_of.update({"psalm": name_of.get("psalms", 19),
                        "solomon": name_of.get("song of solomon", 22),
                        "song": name_of.get("song of solomon", 22)})
        n_tor = 0
        tor = TOPICAL / "torrey-bible-topics.json"
        if tor.exists():
            for title, refs in json.loads(tor.read_text(encoding="utf-8")).items():
                vid = vid_of_norm.get(norm(title))
                if vid is None:
                    continue
                for ref in refs:
                    m = re.match(r"^([A-Za-z0-9 ]+?) (\d+):(\d+)$", ref)
                    if not m:
                        continue
                    bid = name_of.get(m.group(1).strip().lower())
                    if bid is None:
                        continue
                    vno = vno_of.get((bid, int(m.group(2)), int(m.group(3))))
                    if vno is not None:
                        put(vid, vno, 250)
                        n_tor += 1
        print(f"  torrey постингов: {n_tor}", flush=True)

    # xref: один шаг от топ-XREF_SRC_TOP стихов — ОТДЕЛЬНЫЙ поток
    # (post_xref), чтобы абляция могла выключать xref-канал независимо
    # от картотеки. Затухание XREF_DECAY от веса стиха-источника.
    # Шаг 11.1: добавлен 2-й шаг от топ-10 с затуханием XREF_DECAY².
    # Замер на чистом eval: 1-hop +0.025, 2-hop +0.044 покрытия золота.
    topic_x = defaultdict(dict)
    for vid, posts in topic.items():
        base = sorted(posts.items(), key=lambda kv: -kv[1])[:XREF_SRC_TOP]
        extra = defaultdict(int)
        hop1 = defaultdict(int)
        for vno, w in base:
            for score, vno2 in adj.get(vno, ()):
                ew = int(w * XREF_DECAY)
                if ew > hop1.get(vno2, 0):
                    hop1[vno2] = ew
        for vno2, ew in hop1.items():
            if ew > extra.get(vno2, 0):
                extra[vno2] = ew
        for vno, w in base[:10]:
            for score, vno2 in adj.get(vno, ()):
                ew = int(w * XREF_DECAY)
                for score2, vno3 in adj.get(vno2, ()):
                    if vno3 in posts or vno3 in hop1:
                        continue
                    ew2 = int(ew * XREF_DECAY)
                    if ew2 > extra.get(vno3, 0):
                        extra[vno3] = ew2
        topic_x[vid] = extra

    # --- запись ---
    def dump(path: Path, tab) -> tuple[int, int]:
        n_t = n_p = 0
        with path.open("w", encoding="utf-8", newline="\n") as f:
            for vid, posts in sorted(tab.items()):
                cap = TOP_N_CORE if src_of_vid.get(vid, "text") != "text" else TOP_N_TOPIC
                top = sorted(posts.items(), key=lambda kv: -kv[1])[:cap]
                if not top:
                    continue
                n_t += 1
                n_p += len(top)
                f.write(f"{vid}\t" + ",".join(f"{v}:{w}" for v, w in sorted(top)) + "\n")
        return n_t, n_p

    out = SEM / "post_topic.tsv"
    nt, np_ = dump(out, topic)
    print(f"post_topic: {nt} терминов, {np_} пар -> {out}", flush=True)
    outx = SEM / "post_xref.tsv"
    ntx, npx = dump(outx, topic_x)
    print(f"post_xref: {ntx} терминов, {npx} пар → {outx}", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
