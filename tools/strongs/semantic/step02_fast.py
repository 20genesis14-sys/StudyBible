#!/usr/bin/env py
"""step02_fast.py: быстрый энкодинг e5-large для CPU (динамический int8).

Тот же учитель, те же префиксы query:/passage:, тот же mean pooling +
L2, что и step02_encode.py. Отличия — только скорость:
- torch.ao.quantization.quantize_dynamic на Linear-слоях (int8, CPU),
- батчи собираются по сортировке длин (паддинг минимален),
- max_len: 96 стихи / 32 термины / 64 шаблоны.

Динамический int8 меняет числовку пренебрежимо (гейт recall@50 —
проверка качества). Выход: verse_emb.npy / term_emb.npy / tmpl_emb.npy.

Запуск: venv\Scripts\python step02_fast.py [--threads 14]
"""

import argparse
import sys
import time
from pathlib import Path

import numpy as np

SEM = Path(r"C:\StudyBible-data\work\strongs\semantic")
MODEL = "intfloat/multilingual-e5-large"


def encode(model, tokenizer, texts, prefix, batch_size, max_len, label):
    import torch

    # сортировка по длине: минимальный паддинг, обратная расстановка
    order = sorted(range(len(texts)), key=lambda i: len(texts[i]))
    out = np.empty((len(texts), model.config.hidden_size or 1024), dtype=np.float32)
    t0 = time.time()
    with torch.no_grad():
        for s in range(0, len(order), batch_size):
            idx = order[s : s + batch_size]
            chunk = [prefix + texts[i] for i in idx]
            enc = tokenizer(
                chunk,
                padding=True,
                truncation=True,
                max_length=max_len,
                return_tensors="pt",
            )
            emb = model(**enc).last_hidden_state
            mask = enc["attention_mask"].unsqueeze(-1).to(emb.dtype)
            emb = (emb * mask).sum(1) / mask.sum(1).clamp(min=1e-9)
            emb = torch.nn.functional.normalize(emb, p=2, dim=1)
            out[idx] = emb.numpy()
            done = s + len(idx)
            if (done // batch_size) % 40 == 0:
                rate = done / max(time.time() - t0, 1e-9)
                eta = (len(texts) - done) / max(rate, 0.5)
                print(
                    f"  [{label}] {done}/{len(texts)} ({rate:.1f}/с, ETA {eta/60:.0f} мин)",
                    flush=True,
                )
    print(f"  [{label}] готово за {(time.time() - t0) / 60:.1f} мин", flush=True)
    return out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--threads", type=int, default=14)
    ap.add_argument("--batch", type=int, default=32)
    ap.add_argument("--verse-len", type=int, default=128)
    ap.add_argument(
        "--terms-file",
        default="vocab.tsv",
        help="файл терминов (для обогащённого словаря: vocab_enr.tsv)",
    )
    ap.add_argument(
        "--terms-col",
        type=int,
        default=1,
        help="колонка текста для кодирования (1=term; в vocab_enr.tsv — 6=enc_text)",
    )
    ap.add_argument(
        "--skip-verses",
        action="store_true",
        help="перекодировать только термины и шаблоны (verse_emb.npy не трогать)",
    )
    args = ap.parse_args()

    import torch
    from transformers import AutoModel, AutoTokenizer

    torch.set_num_threads(args.threads)
    print("threads:", torch.get_num_threads(), flush=True)
    tok = AutoTokenizer.from_pretrained(MODEL)
    model = AutoModel.from_pretrained(MODEL)
    model.eval()
    print("int8 dynamic quantization ...", flush=True)
    qmodel = torch.ao.quantization.quantize_dynamic(
        model, {torch.nn.Linear}, dtype=torch.qint8
    )
    qmodel.eval()

    rows = [l.rstrip("\n").split("\t") for l in (SEM / "corpus.tsv").open(encoding="utf-8")]
    # EN и RU кодируются раздельно (по max_len токенов каждый — раньше
    # склейка с truncation 96 резала русскую половину длинных стихов);
    # вектор стиха = нормированная сумма нормированных языковых векторов.
    en_idx = [i for i, r in enumerate(rows) if r[4]]
    ru_idx = [i for i, r in enumerate(rows) if len(r) > 5 and r[5]]
    if args.skip_verses:
        print(f"verses: пропущены (--skip-verses), {len(rows)} строк в корпусе", flush=True)
    else:
        print(f"verses: {len(rows)} (en {len(en_idx)}, ru {len(ru_idx)})", flush=True)
        hid = qmodel.config.hidden_size or 1024
        ve = np.zeros((len(rows), hid), dtype=np.float32)
        vr = np.zeros((len(rows), hid), dtype=np.float32)
        if en_idx:
            ve[en_idx] = encode(
                qmodel, tok, [rows[i][4] for i in en_idx],
                "passage: ", args.batch, args.verse_len, "verses-en",
            )
        if ru_idx:
            vr[ru_idx] = encode(
                qmodel, tok, [rows[i][5] for i in ru_idx],
                "passage: ", args.batch, args.verse_len, "verses-ru",
            )
        s = ve + vr  # подвекторы уже L2-нормированы в encode()
        v = s / np.clip(np.linalg.norm(s, axis=1, keepdims=True), 1e-9, None)
        np.save(SEM / "verse_emb.npy", v)

    # термины кодируются префиксом "query: ": в рантайме вектор запроса
    # строится из векторов терминов (SIF-среднее), т.е. термины живут в
    # запросном направлении асимметрии e5 — это и даёт разборчивость.
    trows = [
        l.rstrip("\n").split("\t")
        for l in (SEM / args.terms_file).open(encoding="utf-8")
    ]
    print(f"terms: {len(trows)} ({args.terms_file}, col {args.terms_col})", flush=True)
    t = encode(
        qmodel,
        tok,
        [
            (r[args.terms_col] if len(r) > args.terms_col and r[args.terms_col] else r[1])
            for r in trows
        ],
        "query: ",
        64,
        32,
        "terms",
    )
    np.save(SEM / "term_emb.npy", t)

    prow = [l.rstrip("\n").split("\t") for l in (SEM / "tmpl.tsv").open(encoding="utf-8")]
    skel = [r[1].replace("{X}", " ").strip() for r in prow]
    print(f"templates: {len(skel)}", flush=True)
    p = encode(qmodel, tok, skel, "query: ", 32, 64, "tmpl")
    np.save(SEM / "tmpl_emb.npy", p)
    print("done", flush=True)
    return 0


if __name__ == "__main__":
    sys.exit(main())
