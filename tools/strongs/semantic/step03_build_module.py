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
- post_sem(term_vid, verse_no INTEGER, w INTEGER)  — A: term → топ-N
    стихов с int-весом 0..255 (дедуп по стиху)
- expand_sem(term_vid, nb_vid, w INTEGER)          — C: топ-K соседей
- sif_w(term_vid, w INTEGER)                       — SIF-веса a/(a+p)
- off_verse(verse_no INTEGER PRIMARY KEY, book_id, chapter, verse)
- meta: encoder id/dim, версия, лицензии

Размерность итоговых векторов: PCA 1024→DIM (DIM=256), квантование
int8 с per-vector scale.
"""

import argparse
import sqlite3
import struct
import sys
from pathlib import Path

import numpy as np

SEM = Path(r"D:\StudyBible-data\work\strongs\semantic")
OUT = SEM / "semantic-vec.sb"

TOP_N = 20          # A: стихов на термин
W_MIN = 0.30        # A: порог веса (доля от максимума терма)
TOP_K = 50          # C: соседей на термин
SIF_A = 3e-4        # SIF: a в a/(a+p)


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
    args = ap.parse_args()
    dim = args.dim

    corpus = [l.rstrip("\n").split("\t") for l in (SEM / "corpus.tsv").open(encoding="utf-8")]
    vocab = [l.rstrip("\n").split("\t") for l in (SEM / "vocab.tsv").open(encoding="utf-8")]
    tmpl = [l.rstrip("\n").split("\t") for l in (SEM / "tmpl.tsv").open(encoding="utf-8")]
    V = np.load(SEM / "verse_emb.npy")
    T = np.load(SEM / "term_emb.npy")
    P = np.load(SEM / "tmpl_emb.npy")
    assert len(V) == len(corpus) and len(T) == len(vocab) and len(P) == len(tmpl)

    # --- PCA на векторах стихов (обучена на корпусе, применена ко всем) ---
    mean = V.mean(axis=0)
    X = V - mean
    cov = (X.T @ X) / max(len(X) - 1, 1)
    evals, evecs = np.linalg.eigh(cov)
    W = evecs[:, -dim:].astype(np.float32)  # топ-dim компонент
    pv = (V - mean) @ W
    pt = (T - mean) @ W
    pp = (P - mean) @ W

    # SIF: вычесть доминантную компоненту (первый сингулярный вектор)
    # по объединённой матрице — стандарт для SIF-представлений.
    Z = pv - pv.mean(axis=0)
    _, _, vt = np.linalg.svd(Z, full_matrices=False)
    u1 = vt[0]
    pv = pv - np.outer(Z @ u1, u1)

    # нормировка перед квантованием (косинус не меняется)
    pv /= np.clip(np.linalg.norm(pv, axis=1, keepdims=True), 1e-9, None)
    pt /= np.clip(np.linalg.norm(pt, axis=1, keepdims=True), 1e-9, None)
    pp /= np.clip(np.linalg.norm(pp, axis=1, keepdims=True), 1e-9, None)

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
        CREATE TABLE post_sem(term_vid INTEGER, verse_no INTEGER, w INTEGER,
            PRIMARY KEY(term_vid, verse_no));
        CREATE TABLE expand_sem(term_vid INTEGER, nb_vid INTEGER, w INTEGER,
            PRIMARY KEY(term_vid, nb_vid));
        CREATE TABLE sif_w(term_vid INTEGER PRIMARY KEY, w INTEGER);
        CREATE INDEX post_verse ON post_sem(verse_no);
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
    # vec_term + sif
    qt = quantize(pt)
    freqs = np.array([max(int(r[4]), 0) for r in vocab], dtype=np.float64)
    corpus_size = 31_000
    p = freqs / max(freqs.sum() or 1.0, 1.0)
    sif = np.round(SIF_A / (SIF_A + p) * 255.0).astype(int)  # 0..255
    db.executemany(
        "INSERT INTO vec_term VALUES (?,?,?,?,?)",
        [(i, r[1], r[2], r[3], qt[i]) for i, r in enumerate(vocab)],
    )
    db.executemany(
        "INSERT INTO sif_w VALUES (?,?)",
        [(i + 1, int(s)) for i, s in enumerate(sif)],
    )
    # vec_tmpl
    qp = quantize(pp)
    db.executemany(
        "INSERT INTO vec_tmpl VALUES (?,?,?,?)",
        [(i, r[1], r[2], qp[i]) for i, r in enumerate(tmpl)],
    )

    # --- A: term → топ-N стихов ---
    print("building A postings ...")
    TT = pt / np.clip(np.linalg.norm(pt, axis=1, keepdims=True), 1e-9, None)
    VV = pv / np.clip(np.linalg.norm(pv, axis=1, keepdims=True), 1e-9, None)
    posts = []
    # чанками, чтобы не держать 40k×31k float32 (4.8 ГБ)
    CH = 512
    for s in range(0, len(TT), CH):
        sims = TT[s : s + CH] @ VV.T
        top = np.argpartition(-sims, TOP_N, axis=1)[:, :TOP_N]
        for i in range(sims.shape[0]):
            ti = s + i
            vs = top[i]
            ws = sims[i, vs]
            order = np.argsort(-ws)
            best = {}
            for j in order:
                w = float(ws[j])
                if w < W_MIN:
                    break
                vno = int(vs[j])
                if vno not in best:
                    best[vno] = int(round(w * 255.0))
            for vno, w in best.items():
                posts.append((ti + 1, vno, w))
    db.executemany("INSERT OR IGNORE INTO post_sem VALUES (?,?,?)", posts)
    print(f"  postings: {len(posts)}")

    # --- C: term → топ-K соседей ---
    print("building C expansion ...")
    expands = []
    for s in range(0, len(TT), CH):
        sims = TT[s : s + CH] @ TT.T
        for i in range(sims.shape[0]):
            sims[i, s + i] = -2.0  # сам с собой
        top = np.argpartition(-sims, TOP_K, axis=1)[:, :TOP_K]
        for i in range(sims.shape[0]):
            ti = s + i
            for j in top[i]:
                w = float(sims[i, j])
                if w >= 0.60:
                    expands.append((ti + 1, int(j) + 1, int(round(w * 255.0))))
    db.executemany("INSERT OR IGNORE INTO expand_sem VALUES (?,?,?)", expands)
    print(f"  expansion: {len(expands)}")

    meta = {
        "format_version": "1",
        "id": "semantic-vec",
        "title": "Semantic vectors (offline e5; ADR 0032)",
        "language": "en",
        "direction": "ltr",
        "versification": "eng",
        "name_profile": "en",
        "book_order": "syn",
        "version": "0.1.0",
        "license": "CC BY 4.0 / MIT (encoder)",
        "attribution": "Vectors derived from BSB (public domain) and Russian "
        "Synodal texts; encoder intfloat/multilingual-e5-large (MIT), "
        "offline build-time only",
        "source": "engbsb+russyn+strongs+knowledge",
        "kind": "layer",
        "features": "x-semantic",
        "required": "",
        "content_hash": "",
        "semantic_encoder": "intfloat/multilingual-e5-large",
        "semantic_dim": str(dim),
        "semantic_topn": str(TOP_N),
        "semantic_topk": str(TOP_K),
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
