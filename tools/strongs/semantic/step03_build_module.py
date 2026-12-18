#!/usr/bin/env py
"""step03_build_module.py: сборка semantic-vec.sb (ADR 0032).

Вход : work/strongs/semantic/{corpus.tsv,vocab.tsv,tmpl.tsv,
                            verse_emb.npy,term_emb.npy,tmpl_emb.npy}
Выход: work/strongs/semantic/semantic-vec.sb
       kind='layer', features='x-semantic', required=''

Таблицы:
- vec_verse(vid INTEGER PRIMARY KEY, book_id, chapter, verse, blob)
    int8-вектор + fp32 scale (первый байт-блок: scale f32le + int8 dims)
- vec_term(vid, term, lang, source, blob)   — то же
- vec_tmpl(vid, pattern, lang, blob)
- post_sem(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB) — A:
    термин → топ-N стихов; blob = n × (varint Δverse_no, int8 вес 0..255)
- expand_sem(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB) — C:
    топ-K соседей (по возрастанию vid); blob = n × (varint Δvid, int8 вес)
- off_verse(verse_no INTEGER PRIMARY KEY, book_id, chapter, verse)
- meta: encoder id/dim, версия, лицензии

Размерность итоговых векторов: PCA 1024→DIM (DIM=256), квантование
int8 с per-vector scale.
"""

import os
import argparse
import re
import sqlite3
import struct
import unicodedata
import sys
from collections import defaultdict
from pathlib import Path

import numpy as np

_RE_PUNCT = re.compile(r"[^\w\s]", re.UNICODE)
_RE_WS = re.compile(r"\s+")

SEM = Path(os.environ.get("STUDYBIBLE_DATA", r"C:\StudyBible-data")) / "work" / "strongs" / "semantic"
OUT = SEM / "semantic-vec.sb"

TOP_N = 20          # A: стихов на термин (src='text')
TOP_N_CORE = 35     # A: стихов на термин ядра (name/gloss/ubs/phrase)
W_MIN = 0.30        # A: порог веса (косинус)
NB_MIN = 0.60       # C: порог веса соседа
SIF_A = 3e-4        # SIF: a в a/(a+p)
DROPD = 3           # PCA: отбросить топ-D главных компонент (all-but-the-top)


def quantize(mat: np.ndarray) -> list[bytes]:
    """int8 c per-vector scale: blob = scale(f32le) + int8[DIM]."""
    out = []
    for row in mat:
        m = float(np.max(np.abs(row))) or 1.0
        q = np.clip(np.round(row / m * 127.0), -127, 127).astype(np.int8)
        out.append(struct.pack("<f", m) + q.tobytes())
    return out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--dim", type=int, default=256)
    ap.add_argument("--drop-d", type=int, default=3)
    args = ap.parse_args()
    dim = args.dim
    dropd = args.drop_d

    corpus = [l.rstrip("\n").split("\t") for l in (SEM / "corpus.tsv").open(encoding="utf-8")]
    # vocab-строки читаются ПОЗИЦИОННО (строка i = term_emb[i], vid=i+1).
    # Терпимый разбор: поле vid может отсутствовать (строки-продолжения
    # терминов с переносом в UBS-глоссах), поля после термина — по именам.
    def vrow(l: str) -> tuple[str, str, str, int]:
        r = l.rstrip(chr(10)).split(chr(9))
        if r and not r[0].isdigit():  # строка-продолжение: [term,lang,src,freq]
            r = ["0"] + r
        term = r[1] if len(r) > 1 else ""
        lang = r[2] if len(r) > 2 else ""
        src = r[3] if len(r) > 3 else ""
        freq = int(r[4]) if len(r) > 4 and r[4].isdigit() else 0
        return term, lang, src, freq

    vocab = [vrow(l) for l in (SEM / "vocab.tsv").open(encoding="utf-8")]
    tmpl = [l.rstrip("\n").split("\t") for l in (SEM / "tmpl.tsv").open(encoding="utf-8")]
    V = np.load(SEM / "verse_emb.npy")
    T = np.load(SEM / "term_emb.npy")
    P = np.load(SEM / "tmpl_emb.npy")
    # Термины Шага 10 (тематические словари/конкорданции, step02c) не
    # кодировались трансформером: T короче vocab. Их векторы синтезируются
    # ниже как mean(pv[vnos]) из собственных post_topic — без GPU.
    n_old = len(T)
    assert len(V) == len(corpus) and n_old <= len(vocab) and len(P) == len(tmpl), (
        f"V={len(V)} corpus={len(corpus)} T={n_old} vocab={len(vocab)} "
        f"P={len(P)} tmpl={len(tmpl)}"
    )
    print(f"  vocab {len(vocab)} = энкодер {n_old} + синтез {len(vocab) - n_old}")

    # --- PCA на векторах стихов (обучена на корпусе, применена ко всем);
    # топ-DROPD главных компонент отбрасываются (all-but-the-top):
    # в них живёт анизотропия e5 — «пустые» стихи-списки имён без
    # удаления этих направлений забивают выдачу любой темы. ---
    mean = V.mean(axis=0)
    X = V - mean
    cov = (X.T @ X) / max(len(X) - 1, 1)
    evals, evecs = np.linalg.eigh(cov)
    Wv = evecs[:, -(dim + dropd) : -dropd if dropd else None].astype(np.float32)
    pv = (V - mean) @ Wv
    pv /= np.clip(np.linalg.norm(pv, axis=1, keepdims=True), 1e-9, None)

    # --- шаг 7: парная проекция терминов W_t (Ridge на парах
    # «термин↔релевантный стих» из post_topic весом ≥200 — только
    # внутренние данные проекта: knowledge/senses/headings, НЕ золото
    # Nave/Torrey). passage:- и query:-векторы e5 живут в разных
    # конусах; общий (V,mean,Wv) центр искажал геометрию запроса.
    # Решаем в исходных 1024-dim: минимизируем ‖Tc@W - PV‖²+λ‖W‖². ---
    mean_t = T.mean(axis=0)
    Tc = T - mean_t
    pairs_v, pairs_t = [], []
    pt_path = SEM / "post_topic.tsv"
    if pt_path.exists():
        for ln in pt_path.open(encoding="utf-8"):
            vid_s, posts_s = ln.rstrip("\n").split("\t")
            vid = int(vid_s)
            if vid > n_old:  # синтезируемые термины не участвуют в Ridge
                continue
            for p in posts_s.split(","):
                vno_s, w_s = p.split(":")
                if int(w_s) >= 200:
                    pairs_t.append(vid - 1)
                    pairs_v.append(int(vno_s))
        print(f"  paired-projection: {len(pairs_t)} пар (post_topic w>=200)")
    if pairs_t:
        # Накопление нормальных уравнений чанками (A^T A, A^T B):
        # A=Tc[pairs_t] — до ~350k×1024, держать целиком не нужно.
        AtA = np.zeros((Tc.shape[1], Tc.shape[1]), dtype=np.float64)
        AtB = np.zeros((Tc.shape[1], dim), dtype=np.float64)
        CH = 50_000
        for i in range(0, len(pairs_t), CH):
            A = np.asarray(Tc[pairs_t[i:i + CH]], dtype=np.float64)
            B = pv[pairs_v[i:i + CH]].astype(np.float64)
            AtA += A.T @ A
            AtB += A.T @ B
        lam = 50.0
        Wt = np.linalg.solve(
            AtA + lam * np.eye(Tc.shape[1]), AtB
        ).astype(np.float32)
        pt_raw = 0.7 * (Tc @ Wt) + 0.3 * (Tc @ Wv)
    else:
        Wt = Wv
        pt_raw = Tc @ Wv
    pt = pt_raw / np.clip(np.linalg.norm(pt_raw, axis=1, keepdims=True), 1e-9, None)
    pp_raw = 0.7 * ((P - mean_t) @ Wt) + 0.3 * ((P - mean_t) @ Wv)
    pp = pp_raw / np.clip(np.linalg.norm(pp_raw, axis=1, keepdims=True), 1e-9, None)

    # --- шаг 10.3: синтез векторов терминов без строки в term_emb ---
    # vid > n_old: вектор = L2-нормированное среднее pv[vnos] постингов
    # термина (weight ≥200; если таких нет — все). Семантически это
    # «центроид стихов термина» — согласован с пространством стихов,
    # поэтому D-косинус и post_sem для них работают как для обычных.
    if len(vocab) > n_old:
        vnos_of: dict[int, list[int]] = defaultdict(list)
        vnos_hi: dict[int, list[int]] = defaultdict(list)
        for ln in (SEM / "post_topic.tsv").open(encoding="utf-8"):
            vid_s, posts_s = ln.rstrip("\n").split("\t")
            vid = int(vid_s)
            if vid <= n_old:
                continue
            for p in posts_s.split(","):
                vno_s, w_s = p.split(":")
                vnos_of[vid].append(int(vno_s))
                if int(w_s) >= 200:
                    vnos_hi[vid].append(int(vno_s))
        synth = np.zeros((len(vocab) - n_old, dim), dtype=np.float32)
        n_empty = 0
        for vid in range(n_old + 1, len(vocab) + 1):
            vs = vnos_hi.get(vid) or vnos_of.get(vid) or []
            if not vs:
                n_empty += 1
                continue
            m = pv[vs].mean(axis=0)
            n = float(np.linalg.norm(m))
            if n > 0:
                synth[vid - n_old - 1] = m / n
        pt = np.vstack([pt, synth])
        print(f"  синтез векторов: {len(synth)} (пустых: {n_empty})")

    # SIF-вычитание первой компоненты не требуется: доминирующие
    # направления уже отброшены на шаге PCA (DROPD).

    # --- модуль ---
    if OUT.exists():
        OUT.unlink()
    db = sqlite3.connect(OUT)
    db.execute("PRAGMA application_id = 0x53424D31")
    db.executescript(
        """
        CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT);
        CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT, ord INTEGER, title TEXT);
        CREATE TABLE book_headers(book_id INTEGER, marker TEXT, text TEXT);
        CREATE TABLE blocks(book_id INTEGER, chapter INTEGER, seq INTEGER, marker TEXT);
        CREATE TABLE spans(book_id INTEGER, chapter INTEGER, block INTEGER, seq INTEGER,
            kind TEXT, num INTEGER, verse INTEGER, start INTEGER, len INTEGER,
            style TEXT, attrs TEXT, caller TEXT, text TEXT);
        CREATE TABLE verses(book_id INTEGER, chapter INTEGER, verse INTEGER, text TEXT);
        CREATE TABLE off_verse(verse_no INTEGER PRIMARY KEY, book_id INTEGER,
            chapter INTEGER, verse INTEGER);
        CREATE TABLE vec_verse(vid INTEGER PRIMARY KEY, book_id INTEGER, chapter INTEGER,
            verse INTEGER, blob BLOB);
        CREATE TABLE vec_term(vid INTEGER PRIMARY KEY, term TEXT, lang TEXT, source TEXT,
            blob BLOB);
        CREATE TABLE vec_tmpl(vid INTEGER PRIMARY KEY, pattern TEXT, lang TEXT, blob BLOB);
        CREATE TABLE post_sem(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB);
        CREATE TABLE post_topic(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB);
        CREATE TABLE post_xref(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB);
        CREATE TABLE expand_sem(term_vid INTEGER PRIMARY KEY, n INTEGER, blob BLOB);
        CREATE TABLE sif_w(term_vid INTEGER PRIMARY KEY, w INTEGER);
        CREATE TABLE term_alias(norm TEXT PRIMARY KEY, terms TEXT);
        CREATE TABLE term_norm(norm TEXT, vid INTEGER,
            PRIMARY KEY(norm, vid));
        CREATE TABLE term_stem(stem TEXT, prio INTEGER, vid INTEGER,
            PRIMARY KEY(stem, prio, vid));
        CREATE TABLE tmpl_match(vid INTEGER PRIMARY KEY, prefix TEXT, suffix TEXT,
            lang TEXT);
        """
    )

    # книги (каталог из engbsb — тот же book_id-пространство)
    en = sqlite3.connect(f"file:{SEM.parent.parent.parent / 'modules' / 'engbsb.sb'}?mode=ro", uri=True)
    db.executemany("INSERT INTO books VALUES (?,?,?,?)", en.execute("SELECT book_id, code, ord, title FROM books"))

    # off_verse + vec_verse
    qv = quantize(pv)
    db.executemany(
        "INSERT INTO off_verse VALUES (?,?,?,?)",
        [(i, int(r[1]), int(r[2]), int(r[3])) for i, r in enumerate(corpus)],
    )
    db.executemany(
        "INSERT INTO vec_verse VALUES (?,?,?,?,?)",
        [(i, int(r[1]), int(r[2]), int(r[3]), qv[i]) for i, r in enumerate(corpus)],
    )
    # vec_term + sif — vid строго 1-based: term_norm/sif_w/post_sem/
    # expand_sem/tmpl_match все пишут i+1 (был 0-based — рассинхрон,
    # рантайм читал вектор соседнего термина).
    qt = quantize(pt)
    freqs = np.array([max(r[3], 0) for r in vocab], dtype=np.float64)
    corpus_size = len(corpus)
    p = freqs / max(freqs.sum() or 1.0, 1.0)
    sif = np.round(SIF_A / (SIF_A + p) * 255.0).astype(int)  # 0..255
    db.executemany(
        "INSERT INTO vec_term VALUES (?,?,?,?,?)",
        [(i + 1, r[0], r[1], r[2], qt[i]) for i, r in enumerate(vocab)],
    )
    db.executemany(
        "INSERT INTO sif_w VALUES (?,?)",
        [(i + 1, int(s)) for i, s in enumerate(sif)],
    )
    # vec_tmpl — тот же 1-based (tmpl_match.vid = i+1)
    qp = quantize(pp)
    db.executemany(
        "INSERT INTO vec_tmpl VALUES (?,?,?,?)",
        [(i + 1, r[1], r[2], qp[i]) for i, r in enumerate(tmpl)],
    )

    # --- A: term → топ-N стихов (блоб: Δverse_no varint + int8 вес) ---
    print("building A postings ...")
    TT = pt / np.clip(np.linalg.norm(pt, axis=1, keepdims=True), 1e-9, None)
    VV = pv / np.clip(np.linalg.norm(pv, axis=1, keepdims=True), 1e-9, None)

    def wv(buf: bytearray, n: int) -> None:
        while True:
            b = n & 0x7F
            n >>= 7
            if n:
                buf.append(b | 0x80)
            else:
                buf.append(b)
                return

    posts = []
    CH = 1024
    for s in range(0, len(TT), CH):
        sims = TT[s : s + CH] @ VV.T
        top = np.argpartition(-sims, TOP_N_CORE, axis=1)[:, :TOP_N_CORE]
        for i in range(sims.shape[0]):
            ti = s + i
            vs = top[i]
            ws = sims[i, vs]
            order = np.argsort(-ws)
            # ядру (name/gloss/ubs/phrase) — TOP_N_CORE постингов,
            # text-словам — TOP_N (шаг 8: размер под контролем <60 МБ)
            cap = TOP_N if vocab[ti][2] == "text" else TOP_N_CORE
            best = {}
            for j in order[:cap]:
                w = float(ws[j])
                if w < W_MIN:
                    break
                vno = int(vs[j])
                if vno not in best:
                    best[vno] = int(round(w * 255.0))
            if not best:
                continue
            buf = bytearray()
            prev = 0
            for vno in sorted(best):
                wv(buf, vno - prev)
                buf.append(best[vno])
                prev = vno
            posts.append((ti + 1, len(best), bytes(buf)))
    db.executemany("INSERT OR REPLACE INTO post_sem VALUES (?,?,?)", posts)
    n_pairs = sum(p[1] for p in posts)
    print(f"  postings: {len(posts)} терминов, {n_pairs} пар")

    # --- картотека: post_topic/post_xref из step03b_cardcat.py ---
    def load_postings(path: Path, table: str) -> None:
        if not path.exists():
            return
        tposts = []
        for line in path.open(encoding="utf-8"):
            vid, rest = line.rstrip("\n").split("\t")
            pairs = sorted(
                (int(x.split(":")[0]), int(x.split(":")[1])) for x in rest.split(",")
            )
            buf = bytearray()
            prev = 0
            for vno, w in pairs:
                wv(buf, vno - prev)
                buf.append(min(w, 255))
                prev = vno
            tposts.append((int(vid), len(pairs), bytes(buf)))
        db.executemany(f"INSERT OR REPLACE INTO {table} VALUES (?,?,?)", tposts)
        print(f"  {table}: {len(tposts)} терминов, {sum(p[1] for p in tposts)} пар")

    load_postings(SEM / "post_topic.tsv", "post_topic")
    load_postings(SEM / "post_xref.tsv", "post_xref")

    # --- C: term → топ-12 соседей (блоб: Δvid varint + int8 вес) ---
    print("building C expansion ...")
    K_STORE = 12  # рантайм берёт топ-12; больше не храним
    expands = []
    for s in range(0, len(TT), CH):
        sims = TT[s : s + CH] @ TT.T
        for i in range(sims.shape[0]):
            sims[i, s + i] = -2.0  # сам с собой
        top = np.argpartition(-sims, K_STORE, axis=1)[:, :K_STORE]
        for i in range(sims.shape[0]):
            ti = s + i
            cand = []
            for j in top[i]:
                w = float(sims[i, j])
                if w >= 0.60:
                    cand.append((int(j) + 1, int(round(w * 255.0))))
            if not cand:
                continue
            buf = bytearray()
            prev = 0
            for vid, w in sorted(cand):
                wv(buf, vid - prev)
                buf.append(w)
                prev = vid
            expands.append((ti + 1, len(cand), bytes(buf)))
    db.executemany("INSERT OR REPLACE INTO expand_sem VALUES (?,?,?)", expands)
    n_nb = sum(e[1] for e in expands)
    print(f"  expansion: {len(expands)} терминов, {n_nb} соседей")

    # term_norm: нормализованный ключ словаря (lower, ё→е, пунктуация в
    # пробел, схлопывание) — поиск запроса в рантайме.
    _OLD_RU = {"ѣ": "е", "і": "и", "ѳ": "ф", "ѵ": "и"}
    _HEB_FINAL = str.maketrans("ךםןףץ", "כמנפצ")

    def norm(s: str) -> str:
        # точный порт Rust norm() = for_search + обвязка (как в step01/
        # stem_dump): NFD → ё→е → дореформ. → финальные иврит/сигма →
        # макаф → снятие combining → пунктуация в пробел → схлопывание.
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
    db.executemany(
        "INSERT OR IGNORE INTO term_norm VALUES (?,?)",
        [(norm(r[0]), i + 1) for i, r in enumerate(vocab) if norm(r[0])],
    )
    # term_alias — топический тезаурус (step03d): слово → канонические
    # слова словаря; рантайм расширяет ими токены запроса.
    ta = SEM / "term_alias.tsv"
    if ta.exists():
        n_ta = 0
        for ln in ta.open(encoding="utf-8"):
            r = ln.rstrip("\n").split("\t")
            if len(r) == 2 and r[0] and r[1]:
                db.execute("INSERT OR REPLACE INTO term_alias VALUES (?,?)", r)
                n_ta += 1
        print(f"  term_alias: {n_ta} записей")
    # term_stem — второй уровень матчинга: стем КАЖДОГО слова термина →
    # vid (запросное слово-промах → его стем → термины, содержащие слово
    # с этим стемом: 'aliens'→'alien', 'steal'→'to steal'). Точное
    # совпадение остаётся первым уровнем — коллизии стемов не вытесняют.
    # Стеммер обязан совпадать с рантаймом (rust-stemmers): python
    # snowballstemmer расходится на ~40 словах (исключения Porter2),
    # поэтому первичный источник — stems_rust.tsv из
    # `cargo run --bin stem_dump < vocab.tsv`.
    rust_map = {}
    st_path = SEM / "stems_rust.tsv"
    if st_path.exists():
        for line in st_path.open(encoding="utf-8"):
            w, st_ = line.rstrip(chr(10)).split(chr(9))
            rust_map[w] = st_
    st_en = st_ru = None
    if not rust_map:
        try:
            import snowballstemmer

            st_en = snowballstemmer.stemmer("english")
            st_ru = snowballstemmer.stemmer("russian")
            print("  term_stem: stems_rust.tsv нет — fallback на snowballstemmer"
                  " (расходится с рантаймом на ~40 словах!)")
        except ImportError:
            print("  term_stem: ни stems_rust.tsv, ни snowballstemmer — пропуск")

    def stem(w: str) -> str:
        if w in rust_map:
            return rust_map[w]
        cyr = any("а" <= ch <= "я" or ch == "ё" for ch in w)
        if cyr:
            return st_ru.stemWord(w) if st_ru else w
        return st_en.stemWord(w) if st_en else w

    if rust_map or st_en:
        # Шаг 10.4: «мёртвые» термины (нет ни одного постинга — например,
        # 5 703 ключа Септуагинты с flags='not-in-text') уходят в конец
        # сортировки term_stem, чтобы не вытеснять живые однокоренные.
        live = set()
        for ln in (SEM / "post_topic.tsv").open(encoding="utf-8"):
            live.add(int(ln.split("\t", 1)[0]))
        stem_rows = set()
        n_dead = 0
        for i, r in enumerate(vocab):
            prio = len(norm(r[0]).split())
            if (i + 1) not in live:
                prio += 100
                n_dead += 1
            for w in norm(r[0]).split():
                if len(w) >= 3:
                    stem_rows.add((stem(w), prio, i + 1))
        print(f"  term_stem: мёртвых терминов (prio+100): {n_dead}")
        db.executemany("INSERT OR IGNORE INTO term_stem VALUES (?,?,?)", sorted(stem_rows))
        print(f"  term_stem: {len(stem_rows)} пар (source: "
              f"{'rust-stemmers' if rust_map else 'snowballstemmer'})")
    # tmpl_match: нормализованные префикс/суффикс шаблона вокруг {X}
    tmatch = []
    for i, r in enumerate(tmpl):
        pat = r[1]
        if "{X}" not in pat:
            continue
        prefix, suffix = pat.split("{X}", 1)
        tmatch.append((i + 1, norm(prefix), norm(suffix), r[2]))
    db.executemany("INSERT INTO tmpl_match VALUES (?,?,?,?)", tmatch)

    meta = {
        "format_version": "1",
        "id": "semantic-vec",
        "title": "Semantic vectors (offline e5; ADR 0032)",
        "language": "en",
        "direction": "ltr",
        "versification": "eng",
        "name_profile": "en",
        "book_order": "syn",
        "version": "0.2.0",
        "license": "CC BY 4.0 / MIT (encoder)",
        "attribution": "Vectors derived from BSB (public domain) and Russian "
        "Synodal texts; topic postings from STEPBible step-orig-idx "
        "(CC BY 4.0), xrefs-consensus (CC BY 4.0) and knowledge.sb facts; "
        "encoder intfloat/multilingual-e5-large (MIT), offline build-time "
        "only — no licensed source text is shipped",
        "source": "engbsb+russyn+strongs+knowledge+step-orig-idx+xrefs",
        "kind": "layer",
        "features": "x-semantic",
        "required": "",
        "content_hash": "",
        "corpus_size": str(corpus_size),
        "semantic_encoder": "intfloat/multilingual-e5-large",
        "semantic_dim": str(dim),
        "semantic_topn": str(TOP_N),
        "semantic_topk": str(K_STORE),
        "semantic_sif_a": repr(SIF_A),
    }
    db.executemany("INSERT INTO meta VALUES (?,?)", meta.items())
    db.commit()
    db.execute("ANALYZE")
    db.commit()
    db.close()
    print(f"wrote {OUT} ({OUT.stat().st_size / 2**20:.1f} MB raw)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
