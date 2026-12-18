#!/usr/bin/env py
"""step05_eval.py — замороженный eval WP3 (Nave + Torrey, абляции, сплит).

Репликация apps/studybible-flutter/rust/src/api/semantic.rs один-в-один
(ресинхрон 2026-10-24: рантайм ушёл вперёд в шагах 9-10):
norm(for_search-порт) → match_terms (фраза → слово exact → +stem топ-2
×0.5 | stem ×0.6 LIMIT 4 ORDER BY prio → prefix cap2; pos_w 1.0/0.75;
STOP-лист; tmpl prefix/suffix+slot) → кандидаты:
  A     = post_sem по терминам и ВСЕМ соседям C (expand_sem), w8·sif/255, /max
  T     = post_topic по своим терминам + топ-3 соседа C ×0.3, /max
  X     = post_xref только по своим терминам, /max (отдельный канал)
  FTS   = engbsb.idx: запросы full=1.0, word=0.8, word*=0.5 (len≥4),
          MATCH '"w" AND …' ORDER BY rank LIMIT 150; RRF wq/(60+rank)·60, cap1
  D     = косинус SIF-среднего vec_term (+150·vec_tmpl), qv L2-нормирован
pool-сорт 0.25·a+0.25·f+0.2·t+0.05·x → top-800 →
score = 0.15·(d·0.5+0.5) + 0.10·a + 0.25·f + 0.45·t + 0.05·x
+ кластерное сглаживание перикоп: ≥2 кандидата топ-150 в окне ±3 той же
главы → +0.04 (выключенный канал = вклад 0, веса НЕ перенормируются).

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

import os
import argparse
import json
import re
import sqlite3
import sys
import time
import unicodedata
from pathlib import Path

import numpy as np

DATA = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"
MODULE = SEM / "semantic-vec.sb"
FTS_IDX = DATA / "modules" / "engbsb.idx"
GOLD_NAVE = SEM / "eval_topics.tsv"
GOLD_TORREY = DATA / "sources" / "topical" / "torrey-bible-topics.json"
BOOKS_TSV = Path(__file__).resolve().parents[3] / "data" / "profiles" / "books.tsv"
OUT = SEM / "report-eval-v02.json"

MAX_TERMS = 12
MAX_CANDIDATES = 800

# финальные веса слияния (semantic.rs search_ranked, шаги 9-10):
# D + A + FTS + картотека + xref(отдельный канал) — картотека главный.
W_D, W_A, W_F, W_T, W_X = 0.20, 0.10, 0.20, 0.45, 0.05
# веса предсорта пула (fused_candidates)
P_A, P_F, P_T, P_X = 0.25, 0.25, 0.20, 0.05
# кластерное сглаживание перикоп (шаг 9): ≥2 кандидата топ-150 в окне
# ±3 той же главы → +0.04 кандидату между ними.
SMOOTH_BONUS = 0.04
# Метатекстовая обвязка вопросов (semantic.rs BOILERPLATE, починки
# 2026-12-18): слова, которыми спрашивают ПРО текст, а не тему.
# Грамматический класс обвязки (метасуществительные + глаголы обращения),
# не тематика конкретного бенчмарка. Используется только через is_fn.
# Исключены после ревью 2026-12-18: завет/завета/завете (завет Бога —
# тема, см. RU-BT-004), единственное слово/word («Слово», слово Божье —
# тема). Раунд 2 разбора: множественные слова/words — метатекстовая рамка;
# fallback is_fn сохраняет одиночный тематический запрос.
BOILERPLATE = set("""
scripture scriptures passage passages verse verses chapter chapters bible
biblical testament text texts place places words find show tell give list read
search quote locate say says said advise advises advised
библия библии библию библией библейские библейский библейская библейское
библейских места место мест местах тексты текст
текстов текстах слова слов стихи стих стихов стихе пассаж отрывок отрывки
глава главы писание писании писания найди найти покажи
показать расскажи назови перечисли говорится сказано написано описано
рассказано упоминается перечислены описан описывает
""".split())

# STOP-слова match_terms (semantic.rs): не термины даже при длине ≥3.
MATCH_STOP = {
    "a", "an", "and", "any", "as", "at", "be", "but", "by", "for",
    "from", "her", "his", "in", "into", "is", "it", "not", "of", "on",
    "or", "that", "the", "their", "this", "to", "unto", "upon", "who",
    "whom", "with",
}

# FN_EXTRA — точная копия списка semantic.rs (en+ru). Держится в step05,
# чтобы базовое зеркало и step08 использовали один источник.
FN_EXTRA = set("""
he we you my me was are have do no so if all shall i they she your yours our
ours him them us its were been being am has had does did would could should
must can shalt wilt hath doth dost art ye thee thou thy thine mine might
happen happens nor yet than then when where which what whose why how here there now ever never
always often still even only just also very too some such same own other
others another each either neither both few many more most much less least
every everything everyone something someone anything anyone nothing none
nobody everybody somebody anybody about above across after again against
along among around before behind below beneath beside besides between beyond
down during off out over through throughout till under until up within
without therefore thus hence thence whence wherein whereby wherefore howbeit
nevertheless nonetheless notwithstanding else rather whether while whilst
though although because since unless except lest yea nay per via vs etc ie eg
не что и в на с по за к у от до из для как но же ли или если то это этот эта
эти все всё мы вы они он она оно я ты его её их мой твой свой кто чем где
когда уже ещё только тоже также да нет при над под про без со во об обо ото
бы ведь вот вон там здесь тут теперь всегда никогда иногда очень лишь хотя
чтобы чтоб какой какая какие который которая которые которому сам сама сами много
мало после могут можно нужно
""".split())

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
        # term_alias — топический тезаурус (шаг 12); может отсутствовать
        # в старых модулях.
        try:
            self.alias = {
                n: t.split()
                for n, t in self.db.execute(
                    "SELECT norm, terms FROM term_alias")
            }
        except sqlite3.Error:
            self.alias = {}
        # postings: ленивый фетч по vid (SQL подготовленные)
        self.vno_of_eng = {
            (b, c, v): n
            for n, b, c, v in self.db.execute(
                "SELECT verse_no, book_id, chapter, verse FROM off_verse"
            )
        }
        # vno → (book, chapter, verse) — для перикопного сглаживания ±3
        self.bc_of_vno = {
            n: (b, c, v) for (b, c, v), n in self.vno_of_eng.items()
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
        # починки разбора запросов 2026-12-18 — флаги реплики рантайма:
        # alias_stem — fallback расширения term_alias по стему токена
        # (только кириллица ≥4 букв); boilerplate — метатекстовая обвязка
        # в is_fn (вешается в step08); dedup — повторы norm-токенов не
        # перепрогоняются и не плодятся при alias-расширении; max_terms —
        # бюджет терминов (рантайм 12).
        self.f_alias_stem = True
        self.f_boilerplate = True
        self.f_dedup = True
        self.max_terms = MAX_TERMS
        # стем-ключи term_alias (semantic.rs search_ranked): stem →
        # ключи словаря алиасов (до 2 на стем, порядок таблицы).
        self.alias_stem: dict[str, list[str]] = {}
        if self.alias and self.st_ru is not None:
            for k in self.alias:
                cyr = any("а" <= c <= "я" or c == "ё" for c in k)
                st = (self.st_ru if cyr else self.st_en).stemWord(k)
                keys = self.alias_stem.setdefault(st, [])
                if k not in keys and len(keys) < 2:
                    keys.append(k)
        # FTS-кэш перевода
        self.fts = None
        if fts_idx.exists():
            self.fts = sqlite3.connect(f"file:{fts_idx}?mode=ro", uri=True)

    def _deq(self, blob: bytes) -> np.ndarray:
        scale = np.frombuffer(blob[:4], "<f4")[0] / 127.0
        return np.frombuffer(blob[4 : 4 + self.dim], np.int8).astype(np.float32) * scale

    def is_fn_token(self, w: str) -> bool:
        """Функциональное/рамочное слово запроса (точная форма, как is_fn
        semantic.rs): MATCH_STOP ∪ FN_EXTRA ∪ BOILERPLATE."""
        return (
            w in MATCH_STOP
            or w in FN_EXTRA
            or (self.f_boilerplate and w in BOILERPLATE)
        )

    # ---------------------------------------------------- match_terms --
    def match_terms(self, nq: str, use_llm: bool = True):
        seen: dict[int, float] = {}
        tmpl: list[np.ndarray] = []

        def add(vid: int, factor: float = 1.0):
            if vid in seen or len(seen) >= self.max_terms:
                return
            if not use_llm and vid in self.llm_vids:
                return
            seen[vid] = (self.sif.get(vid, 200) + 1) * factor

        for (vid,) in self.db.execute("SELECT vid FROM term_norm WHERE norm=?", (nq,)):
            add(vid)

        def stem_rows(tok: str):
            cyr = any("а" <= ch <= "я" or ch == "ё" for ch in tok)
            stem = (self.st_ru if cyr else self.st_en).stemWord(tok)
            return self.db.execute(
                "SELECT vid FROM term_stem WHERE stem=?"
                " ORDER BY prio ASC, vid ASC LIMIT 4",
                (stem,),
            ).fetchall()

        # слова: точное → (+стем топ-2 ×0.5) | стем ×0.6 LIMIT 4 →
        # префикс; pos_w: первое слово 1.0, остальные 0.75 (semantic.rs)
        processed: set[str] = set()
        for ti, tok in enumerate(nq.split()):
            if tok in MATCH_STOP or len(seen) >= self.max_terms:
                continue
            if self.f_dedup:
                if tok in processed:
                    continue
                processed.add(tok)
            if len(tok) < 2:
                continue
            pos_w = 1.0 if ti == 0 else 0.75
            rows = self.db.execute(
                "SELECT vid FROM term_norm WHERE norm=?", (tok,)
            ).fetchall()
            if rows:
                for (v,) in rows:
                    add(v, pos_w)
                if len(tok) >= 3 and self.st_en is not None:
                    for (v,) in stem_rows(tok)[:2]:
                        add(v, 0.5 * pos_w)
                continue
            if len(tok) >= 3 and self.st_en is not None:
                hit = False
                for (v,) in stem_rows(tok):
                    hit = True
                    add(v, 0.6 * pos_w)
                if hit:
                    continue
            if len(tok) >= 3:
                for (v,) in self.db.execute(
                    "SELECT vid FROM term_norm WHERE norm LIKE ? LIMIT 2",
                    (tok + "%",),
                ):
                    add(v, pos_w)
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
            # FTS5 prefix syntax — `"w"*`: звезда после закрывающей кавычки.
            # Старая форма `"w*"` была exact-match (звезда внутри фразы),
            # поэтому реплика занижала prefix-канал боевого SearchIndex.
            q += "*"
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
        # term_alias (шаг 12): канонические слова вставляются сразу
        # после своего токена — термины и FTS видят их, как
        # semantic.rs::search_ranked.
        if self.alias:
            toks: list[str] = []
            out_norms: set[str] = set()

            def push(w: str):
                if self.f_dedup and w in out_norms:
                    return
                out_norms.add(w)
                toks.append(w)

            # Раунд 2: функциональные/рамочные токены не запускают
            # alias-экспансию («места» → стем-коллизия «месть» →
            # vengeance/revenge/avenge). Сам токен остаётся в потоке —
            # запрос из одного такого слова не пустеет.
            for t in nq.split():
                push(t)
                if self.is_fn_token(t):
                    continue
                keys = []
                if t in self.alias:
                    keys = [t]
                elif self.f_alias_stem and self.st_ru is not None:
                    cyr = any("а" <= c <= "я" or c == "ё" for c in t)
                    if cyr and len(t) >= 4:
                        keys = self.alias_stem.get(
                            self.st_ru.stemWord(t), [])
                for k in keys:
                    for w in self.alias.get(k, ()):
                        push(w)
            nq = " ".join(toks)
        t0 = time.perf_counter()
        terms, tmpls = self.match_terms(nq, use_llm)
        own = set(terms)
        # соседи C собираем один раз (A их использует все, T — топ-3)
        nb_all: list[tuple[int, float]] = []
        if use_a or use_t:
            for vid, sif in terms.items():
                nb_all += self._neighbors(vid, sif, own, use_llm)
            nb_all.sort(key=lambda p: -p[1])
        # A
        a_score: dict[int, float] = {}
        if use_a:
            for vid, sif in terms.items():
                for vno, w8 in self._pairs("post_sem", vid):
                    a_score[vno] = a_score.get(vno, 0.0) + w8 * sif / 255.0
            for nv, nsif in nb_all:
                for vno, w8 in self._pairs("post_sem", nv):
                    a_score[vno] = a_score.get(vno, 0.0) + w8 * nsif / 255.0
            mx = max(a_score.values(), default=0.0)
            if mx:
                a_score = {v: s / mx for v, s in a_score.items()}
        # T: свои термины + топ-3 соседа ×0.3 (semantic.rs)
        t_score: dict[int, float] = {}
        if use_t:
            for vid, sif in terms.items():
                for vno, w8 in self._pairs("post_topic", vid):
                    t_score[vno] = t_score.get(vno, 0.0) + w8 * sif / 255.0
            for nv, nw in nb_all[:3]:
                for vno, w8 in self._pairs("post_topic", nv):
                    t_score[vno] = t_score.get(vno, 0.0) + w8 * nw * 0.3 / 255.0
            mx = max(t_score.values(), default=0.0)
            if mx:
                t_score = {v: s / mx for v, s in t_score.items()}
        # X: отдельный канал со своей нормировкой (шаг 5.4)
        x_score: dict[int, float] = {}
        if use_x:
            for vid, sif in terms.items():
                for vno, w8 in self._pairs("post_xref", vid):
                    x_score[vno] = x_score.get(vno, 0.0) + w8 * sif / 255.0
            mx = max(x_score.values(), default=0.0)
            if mx:
                x_score = {v: s / mx for v, s in x_score.items()}
        # F
        f_score = self.fts_channel(nq, nq) if use_f else {}
        f_score = {v: min(s * 60.0, 1.0) for v, s in f_score.items()}
        # pool: (a, f, t, x)
        pool: dict[int, tuple[float, float, float, float]] = {}
        for v, s in a_score.items():
            e = pool.setdefault(v, [0.0, 0.0, 0.0, 0.0]); e[0] = s
        for v, s in f_score.items():
            e = pool.setdefault(v, [0.0, 0.0, 0.0, 0.0]); e[1] = s
        for v, s in t_score.items():
            e = pool.setdefault(v, [0.0, 0.0, 0.0, 0.0]); e[2] = s
        for v, s in x_score.items():
            e = pool.setdefault(v, [0.0, 0.0, 0.0, 0.0]); e[3] = s
        cands = sorted(
            pool,
            key=lambda v: -(
                P_A * pool[v][0] + P_F * pool[v][1]
                + P_T * pool[v][2] + P_X * pool[v][3]
            ),
        )[:MAX_CANDIDATES]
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
                n2 = float(np.linalg.norm(qv))
                if n2 > 0:
                    qv /= n2  # runtime: qv L2-нормирован (semantic.rs)
        scored = []
        if cands:
            vnos = np.array(cands)
            if qv is not None and use_d:
                d = self.V[vnos] @ qv
            else:
                d = np.zeros(len(vnos))
            for i, v in enumerate(vnos):
                a, f, t, x = pool[v]
                s = (W_D * (d[i] * 0.5 + 0.5) + W_A * a
                     + W_F * f + W_T * t + W_X * x)
                scored.append((float(s), int(v)))
            scored.sort(key=lambda z: -z[0])
            # кластерное сглаживание перикоп (шаг 9): окно ±3 той же
            # главы, ≥2 кандидата из топ-150 → +0.04; затем пересортировка
            if scored:
                top150 = {v for _, v in scored[:150]}
                for i, (s, v) in enumerate(scored):
                    b, c, _vs = self.bc_of_vno.get(v, (0, 0, 0))
                    nbr = 0
                    for dv in (1, 2, 3):
                        for cand in (v - dv, v + dv):
                            if cand in top150 and \
                                    self.bc_of_vno.get(cand, (0, 0, 0))[:2] == (b, c):
                                nbr += 1
                    if nbr >= 2:
                        scored[i] = (s + SMOOTH_BONUS, v)
                scored.sort(key=lambda z: -z[0])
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
        "final": [W_D, W_A, W_F, W_T, W_X], "pool": [P_A, P_F, P_T, P_X]}}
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
