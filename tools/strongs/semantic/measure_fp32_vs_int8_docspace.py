#!/usr/bin/env python3
"""measure_fp32_vs_int8_docspace.py — замер ревью harrier-int8 (раунд 1, находка 4).

Косинус fp32 sentence-transformers матрицы корпуса (переиспользована в production-индексе)
против int8 ONNX document-encoding тех же стихов. Результат раунда 1:
mean 0.99994, min 0.99989, n=500 — docs/strongs/artifacts/harrier-int8/fp32-vs-int8-docspace.json.

Запускать venv-onnx python зонда (numpy+onnxruntime+tokenizers):
  venv-onnx/bin/python tools/strongs/semantic/measure_fp32_vs_int8_docspace.py \
      --out docs/strongs/artifacts/harrier-int8/fp32-vs-int8-docspace.json
"""

import argparse
import json
import sys
import time
from pathlib import Path

import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer

DATA = Path("/home/ged300/StudyBible-data")
DEFAULT_CORPUS = DATA / "work" / "strongs" / "semantic" / "corpus.tsv"
PROBE_VECTORS = (
    Path.home() / "StudyBible/.worktrees/mito-lane-9f04959082/.empryo/tmp/embedding-probe/vectors"
)
SEM = DATA / "work" / "strongs" / "semantic"
MAX_LEN = 128


def read_corpus(path: Path):
    rows = []
    with path.open(encoding="utf-8") as fh:
        for line in fh:
            parts = line.rstrip("\n").split("\t")
            if len(parts) < 6:
                continue
            vno, book, chapter, verse = map(int, parts[:4])
            en_text, ru_text = parts[4], parts[5]
            text = " ".join(x for x in (en_text, ru_text) if x) or (en_text or ru_text)
            rows.append({"vno": vno, "book": book, "chapter": chapter, "verse": verse, "text": text})
    return rows


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--matrix", type=Path, default=PROBE_VECTORS / "harrier-270m-ba04cfd68c5ca7d4-corpus.npy")
    ap.add_argument("--model-dir", type=Path, default=SEM)
    ap.add_argument("--n", type=int, default=500)
    ap.add_argument("--batch", type=int, default=32)
    ap.add_argument("--seed", type=int, default=42)
    ap.add_argument("--out", type=Path, default=None)
    args = ap.parse_args()

    corpus = read_corpus(DEFAULT_CORPUS)
    v = np.load(args.matrix)
    tok = Tokenizer.from_file(str(args.model_dir / "tokenizer.json"))
    tok.enable_truncation(max_length=MAX_LEN)
    so = ort.SessionOptions()
    so.intra_op_num_threads = 4
    sess = ort.InferenceSession(
        str(args.model_dir / "model_quantized.onnx"), sess_options=so, providers=["CPUExecutionProvider"]
    )

    rng = np.random.default_rng(args.seed)
    idx = np.sort(rng.choice(len(corpus), args.n, replace=False))
    cos = []
    t0 = time.perf_counter()
    for start in range(0, len(idx), args.batch):
        rows = idx[start : start + args.batch]
        texts = [corpus[i]["text"] for i in rows]
        enc = tok.encode_batch(texts, add_special_tokens=True)
        maxlen = min(max(len(e.ids) for e in enc), MAX_LEN)
        ids = np.zeros((len(enc), maxlen), dtype=np.int64)
        mask = np.zeros((len(enc), maxlen), dtype=np.int64)
        for i, e in enumerate(enc):
            t = e.ids[:maxlen]
            ids[i, : len(t)] = t
            mask[i, : len(t)] = 1
        out = sess.run(None, {"input_ids": ids, "attention_mask": mask})[0].astype(np.float32)
        out = out / np.clip(np.linalg.norm(out, axis=1, keepdims=True), 1e-9, None)
        fp = v[rows]
        fp = fp / np.clip(np.linalg.norm(fp, axis=1, keepdims=True), 1e-9, None)
        cos.extend((out * fp).sum(axis=1).tolist())

    res = {
        "n": len(cos),
        "mean": float(np.mean(cos)),
        "min": float(np.min(cos)),
        "p05": float(np.percentile(cos, 5)),
        "median": float(np.median(cos)),
        "seconds": round(time.perf_counter() - t0, 1),
        "seed": args.seed,
        "what": "cosine between fp32 sentence-transformers matrix rows (reused in production index) "
        "and int8 ONNX document encodings of the same random verses",
        "corpus_fingerprint_note": "matrix harrier-270m-ba04cfd68c5ca7d4-corpus.npy encoded by sentence-transformers "
        "microsoft/harrier-oss-v1-270m fp32; int8 side = onnx-community model_quantized.onnx, "
        "no document prefix, max_length 128",
    }
    line = json.dumps(res)
    print(line)
    if args.out:
        args.out.write_text(line + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())
