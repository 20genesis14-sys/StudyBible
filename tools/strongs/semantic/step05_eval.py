#!/usr/bin/env py
"""step05_eval.py — замороженный eval WP3 (Nave + Torrey, абляции, сплит).

Репликация apps/studybible-flutter/rust/src/api/semantic.rs один-в-один:
norm(for_search-порт) → match_terms (фраза → слово exact → stem ×0.6 cap8
→ prefix cap2; tmpl prefix/suffix+slot) → кандидаты:
  A     = post_sem по терминам и соседям C (expand_sem), w8·sif/255, /max
  T     = post_topic + post_xref только по своим терминам, /max
  FTS   = engbsb.idx: запросы full=1.0, word=0.8, word*=0.5 (len≥4),
          MATCH '"w" AND …' ORDER BY rank LIMIT 150; RRF wq/(60+rank)·60, cap1
  D     = косинус SIF-среднего vec_term (+150·vec_tmpl) к vec_verse
pool-сорт 0.25·a+0.25·f+0.2·t → top-800 →
score = 0.35·(d·0.5+0.5) + 0.15·a + 0.35·f + 0.15·t  (по включённым каналам;
выключенный канал = его вклад 0, веса НЕ перенормируются).

Конфиги-абляции: fused | fused-nollm | lex | lex+d | lex+d+a |
topic | topic-nollm | xref(off) | sem. Конфиг `*-nollm` выключает
термины vec_term.source='llm' из match_terms и expand_sem-соседей —
замер «без llm-постингов» на том же модуле (гейт шага C).
Золото: eval_topics.tsv (Nave, срез 5≤n≤50) + torrey-bible-topics.json
(тот же срез). Сплит 70/30 заморожен: sorted titles, i%10<7 → tune.
Метрики: recall@50, P@10, nDCG@10, MRR, hit@50, pool-coverage
(доля золотых стихов, вообще попавших в пул кандидатов = достижимость),
пустые ответы, латентность Python-мс.

Выход: work/strongs/semantic/report-eval-v02.json + таблица в stdout.
"""

import argparse
import json
import re
import sqlite3
import sys
import time
import unicodedata
from pathlib import Path

import numpy as np

DATA = Path(r"D:\StudyBible-data")
SEM = DATA / "work" / "strongs" / "semantic"
MODULE = SEM / "semantic-vec.sb"
FTS_IDX = DATA / "modules" / "engbsb.idx"
GOLD_NAVE = SEM / "eval_topics.tsv"
GOLD_TORREY = DATA / "sources" / "topical" / "torrey-bible-topics.json"
BOOKS_TSV = Path(r"D:\StudyBible\data\profiles\books.tsv")
OUT = SEM / "report-eval-v02.json"

MAX_TERMS = 12
MAX_CANDIDATES = 800

# финальные веса слияния (semantic.rs search_ranked)
W_D, W_A, W_F, W_T = 0.35, 0.15, 0.35, 0.15
# веса предсорта пула (fused_candidates)
P_A, P_F, P_T = 0.25, 0.25, 0.20

CONFIGS = {
    # имя → (fts, a, d, topic, xref, llm)
    "fused": (True, True, True, True, True, True),
    "fused-nollm": (True, True, True, True, True, False),
    "lex": (True, False, False, False, False, True),
    "lex+d": (True, False, True, False, False, True),
    "lex+d+a": (True, True, True, False, False, True),
    "topic": (True, True, True, True, False, True),
    "topic-nollm": (True, True, True, True, False, False),
    "sem": (False, True, True, True, True, True),
}

# ---------------------------------------------------------------- norm --
# порт norm() semantic.rs = for_search: NFD → е→е → дореформ. буквы →
# финальные формы иврита → макаф → финальное сигма → снятие combining →
# пунктуация в пробел → схлопывание. Порт из step01_corpus.py (тот же код).
_OLD_RU = {"ѣ": "е", "і": "и", "ѳ": "ф", "ѵ": "и"}
_HEB_FINAL = str.maketrans("ךםןףץ", "כמנפצ")


def norm(s: str) -> str:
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


# ---------------------------------------------------------------- data --
class Engine:
    """Модуль + FTS-кэш; векторные данные подняты в numpy для скорости."""

    def __init__(self, module: Path, fts_idx: Path, dim: int = 256):
        self.db = sqlite3.connect(f"file:{module}?mode=ro", uri=True)
        self.db.execute("PRAGMA query_only=ON")
        self.dim = dim
        # verse vectors: матрица (max_vid+1) × dim
        rows = self.db.execute("SELECT vid, blob FROM vec_verse").fetchall()
        nv = max(v for v, _ in rows) + 1
        self.V = np.zeros((nv, dim), np.float32)
        for vid, blob in rows:
            self.V[vid] = self._deq(blob)
        # term vectors
        rows = self.db.execute("SELECT vid, blob FROM vec_term").fetchall()
        nt = max(v for v, _ in rows) + 1
        self.T = np.zeros((nt, dim), np.float32)
        for vid, blob in rows:
            self.T[vid] = self._deq(blob)
        # шаблоны: prefix/suffix + вектор
        self.tmpls = []
        for vid, prefix, suffix, blob in self.db.execute(
            "SELECT m.vid, m.prefix, m.suffix, t.blob"
            " FROM tmpl_match m JOIN vec_tmpl t ON t.vid = m.vid"
        ):
            self.tmpls.append((prefix, suffix, self._deq(blob)))
        self.sif = dict(self.db.execute("SELECT term_vid, w FROM sif_w"))
        # llm-термины (vec_term.source='llm') — для абляции «без llm»
        self.llm_vids = {
            v for v, in self.db.execute(
                "SELECT vid FROM vec_term WHERE source='llm'")
        }
        # postings: ленивый фетч по vid (SQL подготовленные)
        self.vno_of_eng = {
            (b, c, v): n
            for n, b, c, v in self.db.execute(
                "SELECT verse_no, book_id, chapter, verse FROM off_verse"
            )
        }
        # книга code → bid (для FTS-маппинга)
        self.bid_of = dict(self.db.execute("SELECT code, book_id FROM books"))
        # стеммеры
        try:
            import snowballstemmer

            self.st_en = snowballstemmer.stemmer("english")
            self.st_ru = snowballstemmer.stemmer("russian")
        except ImportError:
            self.st_en = self.st_ru = None
        # FTS-кэш перевода
        self.fts = None
        if fts_idx.exists():
            self.fts = sqlite3.connect(f"file:{fts_idx}?mode=ro", uri=True)

    def _deq(self, blob: bytes) -> np.ndarray:
        scale = np.frombuffer(blob[:4], "<f4")[0] / 127.0
        return np.frombuffer(blob[4 : 4 + self.dim], np.int8).astype(np.float32) * scale

    # ---------------------------------------------------- match_terms --
    def match_terms(self, nq: str, use_llm: bool = True):
        seen: dict[int, float] = {}
        tmpl: list[np.ndarray] = []

        def add(vid: int, factor: float = 1.0):
            if vid in seen or len(seen) >= MAX_TERMS:
                return
            if not use_llm and vid in self.llm_vids:
                return
            seen[vid] = (self.sif.get(vid, 200) + 1) * factor

        for (vid,) in self.db.execute("SELECT vid FROM term_norm WHERE norm=?", (nq,)):
            add(vid)
        for tok in nq.split():
            if len(tok) < 3 or len(seen) >= MAX_TERMS:
                continue
            rows = self.db.execute(
                "SELECT vid FROM term_norm WHERE norm=?", (tok,)
            ).fetchall()
            if rows:
                for (v,) in rows:
                    add(v)
                continue
            hit = False
            if self.st_en is not None:
                cyr = any("а" <= ch <= "я" or ch == "ё" for ch in tok)
                stem = (self.st_ru if cyr else self.st_en).stemWord(tok)
                for (v,) in self.db.execute(
                    "SELECT vid FROM term_stem WHERE stem=? LIMIT 8", (stem,)
                ):
                    hit = True
                    add(v, 0.6)
            if hit:
                continue
            for (v,) in self.db.execute(
                "SELECT vid FROM term_norm WHERE norm LIKE ? LIMIT 2", (tok + "%",)
            ):
                add(v)
        # шаблоны
        for prefix, suffix, vec in self.tmpls:
            if prefix and not nq.startswith(prefix):
                continue
            if suffix and not nq.endswith(suffix):
                continue
            slot = nq[len(prefix):]
            if suffix:
                slot = slot[: len(slot) - len(suffix)]
            slot = slot.strip()
            if slot:
                row = self.db.execute(
                    "SELECT vid FROM term_norm WHERE norm=?", (slot,)
                ).fetchone()
                if row:
                    add(row[0])
            tmpl.append(vec)
        return seen, tmpl

    # ----------------------------------------------------- postings --
    def _pairs(self, table: str, vid: int):
        row = self.db.execute(f"SELECT blob FROM {table} WHERE term_vid=?", (vid,)).fetchone()
        if not row:
            return ()
        blob, pos, prev, out = row[0], 0, 0, []
        while pos < len(blob):
            val = shift = 0
            while True:
                b = blob[pos]
                pos += 1
                val |= (b & 0x7F) << shift
                if not (b & 0x80):
                    break
                shift += 7
            prev += val
            out.append((prev, blob[pos]))
            pos += 1
        return out

    def _neighbors(self, vid: int, sif: float, own: set[int], use_llm: bool):
        return [
            (nv, w8 * sif / 255.0)
            for nv, w8 in self._pairs("expand_sem", vid)
            if nv not in own and (use_llm or nv not in self.llm_vids)
        ]

    # ---------------------------------------------------------- FTS --
    def _fts_hits(self, words: list[str], prefix_last: bool):
        """fts MATCH '"w" AND …' ORDER BY rank LIMIT 150 — как search.rs."""
        if self.fts is None or not words:
            return []
        q = " AND ".join(f'"{w}"' for w in words)
        if prefix_last:
            q = q[: -1] + '*"'
        try:
            return self.fts.execute(
                "SELECT book, chapter, verse FROM fts WHERE fts MATCH ?"
                " ORDER BY rank LIMIT 150",
                (q,),
            ).fetchall()
        except sqlite3.Error:
            return []

    def fts_channel(self, query: str, nq: str):
        """RRF-карта vno → вес; None если FTS недоступен."""
        if self.fts is None:
            return {}
        queries = [(query, 1.0)]
        for w in nq.split()[:6]:
            queries.append((w, 0.8))
            if len(w) >= 4:
                queries.append((w + "\x00*", 0.5))  # маркер префикса
        rr: dict[int, float] = {}
        for fq, wq in queries:
            words = [norm(t) for t in fq.split() if norm(t)]
            pref = fq.endswith("\x00*")
            if pref:
                words[-1] = words[-1]
            hits = self._fts_hits(words, pref)
            for rank, (code, ch, vs) in enumerate(hits):
                bid = self.bid_of.get(code)
                if bid is None:
                    continue
                vno = self.vno_of_eng.get((bid, ch, vs))
                if vno is None:
                    continue
                rr[vno] = rr.get(vno, 0.0) + wq / (60.0 + rank)
        return rr

    # --------------------------------------------------------- ranked --
    def ranked(self, query: str, cfg: tuple[bool, ...]):
        use_f, use_a, use_d, use_t, use_x, use_llm = cfg
        nq = norm(query)
        if not nq:
            return [], set()
        t0 = time.perf_counter()
        terms, tmpls = self.match_terms(nq, use_llm)
        own = set(terms)
        # A
        a_score: dict[int, float] = {}
        if use_a:
            for vid, sif in terms.items():
                for vno, w8 in self._pairs("post_sem", vid):
                    a_score[vno] = a_score.get(vno, 0.0) + w8 * sif / 255.0
                for nv, nsif in self._neighbors(vid, sif, own, use_llm):
                    for vno, w8 in self._pairs("post_sem", nv):
                        a_score[vno] = a_score.get(vno, 0.0) + w8 * nsif / 255.0
            mx = max(a_score.values(), default=0.0)
            if mx:
                a_score = {v: s / mx for v, s in a_score.items()}
        # T (+X)
        t_score: dict[int, float] = {}
        if use_t or use_x:
            tabs = (["post_topic"] if use_t else []) + (
                ["post_xref"] if use_x else []
            )
            for vid, sif in terms.items():
                for tab in tabs:
                    for vno, w8 in self._pairs(tab, vid):
                        t_score[vno] = t_score.get(vno, 0.0) + w8 * sif / 255.0
            mx = max(t_score.values(), default=0.0)
            if mx:
                t_score = {v: s / mx for v, s in t_score.items()}
        # F
        f_score = self.fts_channel(query, nq) if use_f else {}
        f_score = {v: min(s * 60.0, 1.0) for v, s in f_score.items()}
        # pool
        pool: dict[int, tuple[float, float, float]] = {}
        for v, s in a_score.items():
            pool.setdefault(v, (0.0, 0.0, 0.0))
            pool[v] = (s, pool[v][1], pool[v][2])
        for v, s in f_score.items():
            pool.setdefault(v, (0.0, 0.0, 0.0))
            pool[v] = (pool[v][0], s, pool[v][2])
        for v, s in t_score.items():
            pool.setdefault(v, (0.0, 0.0, 0.0))
            pool[v] = (pool[v][0], pool[v][1], s)
        cands = sorted(pool, key=lambda v: -(P_A * pool[v][0] + P_F * pool[v][1] + P_T * pool[v][2]))[
            :MAX_CANDIDATES
        ]
        # D
        qv = None
        if use_d and (terms or tmpls):
            acc = np.zeros(self.dim, np.float32)
            tot = 0.0
            for vid, w in terms.items():
                if vid < len(self.T):
                    acc += w * self.T[vid]
                    tot += w
            for tv in tmpls:
                acc += 150.0 * tv
                tot += 150.0
            if tot > 0:
                qv = acc / tot
        scored = []
        if cands:
            vnos = np.array(cands)
            if qv is not None and use_d:
                # как runtime: dot(SIF-среднее, единичный v) — qv НЕ
                # нормируется (cosine()=dot по L2-нормированным векторам;
                # нормировка qv — отдельная калибровка WP3, см. ledger)
                d = self.V[vnos] @ qv
            else:
                d = np.zeros(len(vnos))
            for i, v in enumerate(vnos):
                a, f, t = pool[v]
                s = W_D * (d[i] * 0.5 + 0.5) + W_A * a + W_F * f + W_T * t
                scored.append((float(s), int(v)))
            scored.sort(key=lambda x: -x[0])
        self.last_ms = (time.perf_counter() - t0) * 1000
        return scored, set(pool)


# ---------------------------------------------------------------- gold --
def books_by_name() -> dict[str, int]:
    import csv

    out = {}
    with BOOKS_TSV.open(encoding="utf-8-sig", newline="") as f:
        for r in csv.DictReader(f, delimiter="\t"):
            if r.get("order_list", "").strip().isdigit():
                for k in ("name_en", "osis"):
                    if r.get(k):
                        out[r[k].strip().lower()] = int(r["order_list"])
    out.update({"psalm": out.get("psalms", 19), "solomon": out.get("song of solomon", 22),
                "song": out.get("song of solomon", 22)})
    return out


def gold_nave(path: Path, vno_ok: set[int]) -> list[tuple[str, list[int]]]:
    out = []
    for line in path.open(encoding="utf-8"):
        t, n, lst = line.rstrip("\n").split("\t")
        vs = [int(x) for x in lst.split(",") if int(x) in vno_ok]
        if vs:
            out.append((t, vs))
    return out


def gold_torrey(path: Path, name_of: dict[str, int], eng_of_vno: dict[int, tuple]):
    out = []
    data = json.load(path.open(encoding="utf-8"))
    for title, refs in data.items():
        vs = set()
        for ref in refs:
            m = re.match(r"^([A-Za-z0-9 ]+?) (\d+):(\d+)$", ref)
            if not m:
                continue
            bid = name_of.get(m.group(1).strip().lower())
            if bid is None:
                continue
            vno = eng_of_vno.get((bid, int(m.group(2)), int(m.group(3))))
            if vno:
                vs.add(vno)
        if vs:
            out.append((title, sorted(vs)))
    return out


def split7030(topics: list) -> tuple[list, list]:
    srt = sorted(topics, key=lambda t: t[0].lower())
    return [t for i, t in enumerate(srt) if i % 10 < 7], [
        t for i, t in enumerate(srt) if i % 10 >= 7
    ]


# --------------------------------------------------------------- metric --
def metrics(rows: list[tuple[str, list[int], list[int], set[int]]]):
    """rows: (title, gold, top_vnos, pool)"""
    rec50, p10, ndcg, mrr, hit50, cov = [], [], [], [], 0, []
    empty = 0
    for _t, gold, top, pool in rows:
        if not top:
            empty += 1
        g = set(gold)
        top50 = top[:50]
        rec50.append(len(g & set(top50)) / len(g))
        top10 = top[:10]
        p10.append(len(g & set(top10)) / 10)
        dcg = sum(1.0 / np.log2(i + 2) for i, v in enumerate(top10) if v in g)
        idcg = sum(1.0 / np.log2(i + 2) for i in range(min(len(g), 10)))
        ndcg.append(dcg / idcg if idcg else 0.0)
        rr = next((1.0 / (i + 1) for i, v in enumerate(top) if v in g), 0.0)
        mrr.append(rr)
        hit50 += bool(g & set(top50))
        cov.extend(v in pool for v in g)
    n = max(len(rows), 1)
    return {
        "topics": len(rows),
        "recall@50": round(sum(rec50) / n, 4),
        "p@10": round(sum(p10) / n, 4),
        "ndcg@10": round(sum(ndcg) / n, 4),
        "mrr": round(sum(mrr) / n, 4),
        "hit@50": round(hit50 / n, 4),
        "pool_cov": round(sum(cov) / max(len(cov), 1), 4),
        "empty": empty,
    }


def run(eng: Engine, topics, cfg, filt=None):
    rows, ms = [], []
    for title, gold in topics:
        if filt and not filt(len(gold)):
            continue
        scored, pool = eng.ranked(title, cfg)
        ms.append(eng.last_ms)
        rows.append((title, gold, [v for _, v in scored], pool))
    m = metrics(rows)
    m["ms_mean"] = round(sum(ms) / max(len(ms), 1), 1)
    return m


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--only", help="одна конфигурация (fused|lex|…)")
    ap.add_argument("--source", choices=["nave", "torrey", "both"], default="both")
    ap.add_argument("--all-sizes", action="store_true", help="без среза 5≤n≤50")
    args = ap.parse_args()

    eng = Engine(MODULE, FTS_IDX)
    vno_ok = set(eng.vno_of_eng.values())
    eng_of_vno = eng.vno_of_eng

    evals = {}
    if args.source in ("nave", "both"):
        if not GOLD_NAVE.exists():
            print("нет eval_topics.tsv — сначала step04_gold.py", file=sys.stderr)
        else:
            g = gold_nave(GOLD_NAVE, vno_ok)
            if not args.all_sizes:
                g = [(t, v) for t, v in g if 5 <= len(v) <= 50]
            tune, hold = split7030(g)
            evals["nave"] = (tune, hold)
            print(f"nave: {len(g)} тем (tune {len(tune)}, holdout {len(hold)})")
    if args.source in ("torrey", "both"):
        g = gold_torrey(GOLD_TORREY, books_by_name(), eng_of_vno)
        if not args.all_sizes:
            g = [(t, v) for t, v in g if 5 <= len(v) <= 50]
        tune, hold = split7030(g)
        evals["torrey"] = (tune, hold)
        print(f"torrey: {len(g)} тем (tune {len(tune)}, holdout {len(hold)})")

    report = {"configs": {}, "module": str(MODULE), "weights": {
        "final": [W_D, W_A, W_F, W_T], "pool": [P_A, P_F, P_T]}}
    for name, cfg in CONFIGS.items():
        if args.only and name != args.only:
            continue
        cre = {}
        for src, (tune, hold) in evals.items():
            cre[src] = {
                "tune": run(eng, tune, cfg),
                "holdout": run(eng, hold, cfg),
            }
        report["configs"][name] = cre
        line = f"{name:9s}"
        for src in evals:
            r = cre[src]["tune"]
            line += f" | {src} tune r50={r['recall@50']:.3f} p10={r['p@10']:.3f} cov={r['pool_cov']:.3f}"
        print(line, flush=True)

    OUT.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"-> {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
