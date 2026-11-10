#!/usr/bin/env py
"""step02_encode.py: офлайн-энкодинг учителем multilingual-e5-large.

Вход : work/strongs/semantic/{corpus.tsv,vocab.tsv,tmpl.tsv}
Выход: work/strongs/semantic/{verse_emb.npy,term_emb.npy,tmpl_emb.npy}
       (fp32, L2-нормализованные; строки соответствуют строкам tsv)

Префиксы e5: стихи/термины — "passage: ", шаблоны — "query: ".
Термин — часть запроса в рантайме (SIF-среднее), поэтому асимметрия
query↔passage держится штатной для e5.

Запуск: venv\Scripts\python step02_encode.py [--limit N] [--batch 32]
"""

import argparse
import sys
import time
from pathlib import Path

import numpy as np

SEM = Path(r"C:\StudyBible-data\work\strongs\semantic")
MODEL = "intfloat/multilingual-e5-large"


def encode_texts(model, tokenizer, texts, prefix, batch_size, max_len):
    import torch

    out = np.empty((len(texts), model.config.hidden_size), dtype=np.float32)
    t0 = time.time()
    with torch.no_grad():
        for i in range(0, len(texts), batch_size):
            chunk = [prefix + t for t in texts[i : i + batch_size]]
            enc = tokenizer(
                chunk,
                padding=True,
                truncation=True,
                max_length=max_len,
                return_tensors="pt",
            )
            emb = model(**enc).last_hidden_state
            # mean pooling по маске внимания, затем L2
            mask = enc["attention_mask"].unsqueeze(-1).to(emb.dtype)
            emb = (emb * mask).sum(1) / mask.sum(1).clamp(min=1e-9)
            emb = torch.nn.functional.normalize(emb, p=2, dim=1)
            out[i : i + len(chunk)] = emb.numpy()
            if (i // batch_size) % 20 == 0:
                done = i + len(chunk)
                rate = done / max(time.time() - t0, 1e-9)
                print(f"  {done}/{len(texts)} ({rate:.0f} текстов/с)", flush=True)
    print(f"  блок готов за {time.time() - t0:.0f} с")
    return out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--limit", type=int, default=0, help="первые N строк (отладка)")
    ap.add_argument("--batch", type=int, default=24)
    ap.add_argument("--max-len", type=int, default=128)
    args = ap.parse_args()

    import torch
    from transformers import AutoModel, AutoTokenizer

    torch.set_num_threads(torch.get_num_threads())  # все ядра
    print("threads:", torch.get_num_threads())
    tok = AutoTokenizer.from_pretrained(MODEL)
    model = AutoModel.from_pretrained(MODEL)
    model.eval()

    # корпус: verse-векторы (passage)
    rows = [l.rstrip("\n").split("\t") for l in (SEM / "corpus.tsv").open(encoding="utf-8")]
    if args.limit:
        rows = rows[: args.limit]
    texts = [
        " ".join(x for x in (r[4], r[5]) if x) or (r[4] or r[5])
        for r in rows
    ]
    print(f"verses: {len(texts)}")
    v = encode_texts(model, tok, texts, "passage: ", args.batch, args.max_len)
    np.save(SEM / "verse_emb.npy", v)

    # словарь: term-векторы (passage: терм — хранимая единица запроса)
    trows = [l.rstrip("\n").split("\t") for l in (SEM / "vocab.tsv").open(encoding="utf-8")]
    if args.limit:
        trows = trows[: args.limit]
    print(f"terms: {len(trows)}")
    t = encode_texts(model, tok, [r[1] for r in trows], "passage: ", max(64, args.batch), 32)
    np.save(SEM / "term_emb.npy", t)

    # шаблоны (query: шаблон — обрабатывается как запрос)
    prow = [l.rstrip("\n").split("\t") for l in (SEM / "tmpl.tsv").open(encoding="utf-8")]
    skel = []
    for pat, lang in [(r[1], r[2]) for r in prow]:
        sk = pat.replace("{X}", " ").strip()
        skel.append(sk)
    print(f"templates: {len(skel)}")
    p = encode_texts(model, tok, skel, "query: ", args.batch, args.max_len)
    np.save(SEM / "tmpl_emb.npy", p)
    print("done")
    return 0


if __name__ == "__main__":
    sys.exit(main())
