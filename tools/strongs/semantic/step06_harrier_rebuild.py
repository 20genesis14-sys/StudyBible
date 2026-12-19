#!/usr/bin/env python3
"""step06_harrier_rebuild.py — пересборка semantic-vec на harrier-270m int8 ONNX.

Заменяет все embedding-производные e5: vec_verse, vec_term, vec_tmpl,
post_sem и expand_sem. Словарь, стемы, алиасы и картотека post_topic/post_xref
сохраняются из базового модуля — они не зависят от e5.
"""

import argparse
import os
import shutil
import sqlite3
import struct
import sys
import time
from pathlib import Path

import numpy as np

DATA = Path(os.environ.get("STUDYBIBLE_DATA", "/home/ged300/StudyBible-data"))
SEM = DATA / "work" / "strongs" / "semantic"
PROBE = Path(
    "/home/ged300/StudyBible/.worktrees/mito-lane-9f04959082/.empryo/tmp/embedding-probe"
)
DEFAULT_VERSE_EMB = PROBE / "vectors" / "harrier-270m-ba04cfd68c5ca7d4-corpus.npy"
QPREFIX = "Instruct: Given a web search query, retrieve relevant passages that answer the query\nQuery: "
DIM = 640
TOP_N = 20
TOP_N_CORE = 35
W_MIN = 0.30
NB_MIN = 0.60
K_STORE = 12


def quantize_row(row: np.ndarray) -> bytes:
    m = float(np.max(np.abs(row))) or 1.0
    q = np.clip(np.round(row / m * 127.0), -127, 127).astype(np.int8)
    return struct.pack("<f", m) + q.tobytes()


def read_corpus(path: Path) -> list[list[str]]:
    return [line.rstrip("\n").split("\t") for line in path.open(encoding="utf-8")]


def vrow(line: str) -> tuple[str, str, str, int]:
    r = line.rstrip("\n").split("\t")
    if r and not r[0].isdigit():
        r = ["0"] + r
    term = r[1] if len(r) > 1 else ""
    lang = r[2] if len(r) > 2 else ""
    src = r[3] if len(r) > 3 else ""
    freq = int(r[4]) if len(r) > 4 and r[4].isdigit() else 0
    return term, lang, src, freq


def read_vocab(path: Path) -> list[tuple[str, str, str, int]]:
    return [vrow(line) for line in path.open(encoding="utf-8")]


def read_tmpl(path: Path) -> list[list[str]]:
    return [line.rstrip("\n").split("\t") for line in path.open(encoding="utf-8")]


def onnx_session(model: Path, threads: int):
    import onnxruntime as ort
    from tokenizers import Tokenizer

    tok = Tokenizer.from_file(str(model.parent / "tokenizer.json"))
    tok.enable_truncation(max_length=128)
    opts = ort.SessionOptions()
    opts.intra_op_num_threads = threads
    opts.inter_op_num_threads = 1
    sess = ort.InferenceSession(str(model), sess_options=opts, providers=["CPUExecutionProvider"])
    return sess, tok


def encode_onnx(sess, tok, texts: list[str], batch_size: int, label: str) -> np.ndarray:
    order = np.argsort([len(t) for t in texts], kind="stable")
    sorted_texts = [texts[i] for i in order]
    chunks = []
    t0 = time.perf_counter()
    for start in range(0, len(sorted_texts), batch_size):
        batch = sorted_texts[start : start + batch_size]
        enc = tok.encode_batch(batch, add_special_tokens=True)
        maxlen = max(len(e.ids) for e in enc)
        ids = np.zeros((len(enc), maxlen), dtype=np.int64)
        mask = np.zeros((len(enc), maxlen), dtype=np.int64)
        for i, e in enumerate(enc):
            ids[i, : len(e.ids)] = e.ids
            mask[i, : len(e.ids)] = 1
        out = sess.run(None, {"input_ids": ids, "attention_mask": mask})[0]
        chunks.append(out.astype(np.float32))
        done = min(start + len(batch), len(sorted_texts))
        if done == len(sorted_texts) or done % 4096 < batch_size:
            rate = done / max(time.perf_counter() - t0, 1e-9)
            print(f"  {label} {done}/{len(sorted_texts)} ({rate:.2f}/s)", flush=True)
    emb_sorted = np.concatenate(chunks)
    emb = np.empty_like(emb_sorted)
    emb[order] = emb_sorted
    emb /= np.clip(np.linalg.norm(emb, axis=1, keepdims=True), 1e-9, None)
    print(f"  {label}: {time.perf_counter() - t0:.1f}s", flush=True)
    return emb.astype(np.float32)


def wv(buf: bytearray, n: int) -> None:
    while True:
        b = n & 0x7F
        n >>= 7
        if n:
            buf.append(b | 0x80)
        else:
            buf.append(b)
            return


def rebuild_postings(T: np.ndarray, V: np.ndarray, vocab) -> list[tuple[int, int, bytes]]:
    print("rebuild post_sem", flush=True)
    posts = []
    chunk = 128
    tt = T / np.clip(np.linalg.norm(T, axis=1, keepdims=True), 1e-9, None)
    vv = V / np.clip(np.linalg.norm(V, axis=1, keepdims=True), 1e-9, None)
    for s in range(0, len(tt), chunk):
        sims = tt[s : s + chunk] @ vv.T
        capmax = min(TOP_N_CORE, sims.shape[1])
        top = np.argpartition(-sims, capmax - 1, axis=1)[:, :capmax]
        for i in range(sims.shape[0]):
            ti = s + i
            vs = top[i]
            ws = sims[i, vs]
            order = np.argsort(-ws)
            cap = TOP_N if vocab[ti][2] == "text" else TOP_N_CORE
            best = {}
            for j in order[:cap]:
                w = float(ws[j])
                if w < W_MIN:
                    break
                best[int(vs[j])] = int(round(w * 255.0))
            if not best:
                continue
            buf = bytearray()
            prev = 0
            for vno in sorted(best):
                wv(buf, vno - prev)
                buf.append(best[vno])
                prev = vno
            posts.append((ti + 1, len(best), bytes(buf)))
        if (s // chunk) % 100 == 0:
            print(f"  post_sem {s}/{len(tt)}", flush=True)
    print(f"  post_sem: {len(posts)} terms, {sum(p[1] for p in posts)} pairs", flush=True)
    return posts


def rebuild_expansion(T: np.ndarray) -> list[tuple[int, int, bytes]]:
    print("rebuild expand_sem", flush=True)
    expands = []
    chunk = 128
    tt = T / np.clip(np.linalg.norm(T, axis=1, keepdims=True), 1e-9, None)
    for s in range(0, len(tt), chunk):
        sims = tt[s : s + chunk] @ tt.T
        for i in range(sims.shape[0]):
            sims[i, s + i] = -2.0
        top = np.argpartition(-sims, K_STORE, axis=1)[:, :K_STORE]
        for i in range(sims.shape[0]):
            ti = s + i
            cand = []
            for j in top[i]:
                w = float(sims[i, j])
                if w >= NB_MIN:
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
        if (s // chunk) % 100 == 0:
            print(f"  expand_sem {s}/{len(tt)}", flush=True)
    print(f"  expand_sem: {len(expands)} terms, {sum(e[1] for e in expands)} pairs", flush=True)
    return expands


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", type=Path, default=SEM / "semantic-vec.sb")
    ap.add_argument("--output", type=Path, default=SEM / "semantic-vec-harrier-full.sb")
    ap.add_argument("--verse-emb", type=Path, default=DEFAULT_VERSE_EMB)
    ap.add_argument("--model", type=Path, default=SEM / "model_quantized.onnx")
    ap.add_argument("--batch-size", type=int, default=64)
    ap.add_argument("--threads", type=int, default=8)
    ap.add_argument("--encode-verses", action="store_true", help="не использовать npy зонда, пересчитать корпус ONNX")
    ap.add_argument("--skip-derived", action="store_true")
    args = ap.parse_args()

    corpus = read_corpus(SEM / "corpus.tsv")
    vocab = read_vocab(SEM / "vocab.tsv")
    tmpl = read_tmpl(SEM / "tmpl.tsv")
    print(f"corpus={len(corpus)} vocab={len(vocab)} tmpl={len(tmpl)}", flush=True)

    if args.output != args.base:
        if not args.output.exists():
            shutil.copyfile(args.base, args.output)
    db = sqlite3.connect(args.output)
    counts = {
        name: db.execute(f"SELECT COUNT(*) FROM {name}").fetchone()[0]
        for name in ("vec_verse", "vec_term", "vec_tmpl")
    }
    expected = {"vec_verse": len(corpus), "vec_term": len(vocab), "vec_tmpl": len(tmpl)}
    if counts != expected:
        db.close()
        raise SystemExit(f"base table counts {counts}, expected {expected}")

    sess = tok = None
    if args.encode_verses or not args.verse_emb.exists():
        if not args.encode_verses:
            print(f"verse emb {args.verse_emb} missing — encode corpus", flush=True)
        sess, tok = onnx_session(args.model, args.threads)
        verse_texts = [
            " ".join(x for x in (r[4] if len(r) > 4 else "", r[5] if len(r) > 5 else "") if x)
            for r in corpus
        ]
        V = encode_onnx(sess, tok, verse_texts, args.batch_size, "verses")
    else:
        V = np.load(args.verse_emb).astype(np.float32)
        print(f"verse emb reused: {args.verse_emb}", flush=True)
    if V.shape != (len(corpus), DIM):
        raise SystemExit(f"verse emb shape {V.shape}, expected {(len(corpus), DIM)}")

    if sess is None:
        sess, tok = onnx_session(args.model, args.threads)
    # Термины и шаблоны — запросная сторона асимметричной модели: именно в
    # этой геометрии они используются для постингов и expansion.
    T = encode_onnx(sess, tok, [QPREFIX + r[0] for r in vocab], args.batch_size, "terms")
    P = encode_onnx(sess, tok, [QPREFIX + r[1] for r in tmpl], args.batch_size, "templates")

    print("update vec_* blobs", flush=True)
    db.execute("BEGIN")
    for s in range(0, len(corpus), 2000):
        db.executemany(
            "UPDATE vec_verse SET blob=? WHERE vid=?",
            [(quantize_row(V[i]), i) for i in range(s, min(s + 2000, len(corpus)))],
        )
    for s in range(0, len(vocab), 2000):
        db.executemany(
            "UPDATE vec_term SET blob=? WHERE vid=?",
            [(quantize_row(T[i]), i + 1) for i in range(s, min(s + 2000, len(vocab)))],
        )
    db.executemany(
        "UPDATE vec_tmpl SET blob=? WHERE vid=?",
        [(quantize_row(P[i]), i + 1) for i in range(len(tmpl))],
    )
    db.commit()

    if not args.skip_derived:
        posts = rebuild_postings(T, V, vocab)
        expands = rebuild_expansion(T)
        db.execute("BEGIN")
        db.execute("DELETE FROM post_sem")
        db.executemany("INSERT INTO post_sem VALUES (?,?,?)", posts)
        db.execute("DELETE FROM expand_sem")
        db.executemany("INSERT INTO expand_sem VALUES (?,?,?)", expands)
        db.commit()

    meta = {
        "title": "Semantic vectors (harrier-270m int8 ONNX; ADR 0032)",
        "attribution": "Vectors derived from BSB (public domain) and Russian Synodal texts; topic postings from STEPBible step-orig-idx (CC BY 4.0), xrefs-consensus (CC BY 4.0) and knowledge.sb facts; encoder microsoft/harrier-oss-v1-270m / onnx-community int8 ONNX (MIT), offline build-time plus local query-time inference — no licensed source text is shipped",
        "semantic_encoder": "onnx-community/harrier-oss-v1-270m-ONNX/model_quantized.onnx",
        "semantic_dim": str(DIM),
        "semantic_query_encoder": "harrier-270m-int8-onnx-runtime",
        "semantic_document_vectors": "harrier-270m document embeddings; production build reuses the probe fp32 sentence-transformers matrix (validated: mean cosine 0.99994, min 0.99989 vs int8 ONNX doc encoding, 500 verses — docs/strongs/artifacts/harrier-int8/fp32-vs-int8-docspace.json)",
        "semantic_term_vectors": "harrier-270m query-side embeddings, direct ONNX",
        "semantic_topn": str(TOP_N),
        "semantic_topk": str(K_STORE),
    }
    db.executemany("INSERT OR REPLACE INTO meta VALUES (?,?)", meta.items())
    db.commit()
    db.execute("VACUUM")
    db.close()
    print(f"-> {args.output} ({args.output.stat().st_size / 1024 / 1024:.1f} MiB)", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
