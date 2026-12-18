#!/usr/bin/env python3
"""step09_ru_alias.py — кросс-языковые RU-алиасы для term_alias (этап 3 гейта B).

Проблема (замер Гейта B, report-gateb.json): словарь semantic-vec
англоцентричен — английский термин 'anxiety' несёт в post_topic все
золотые стихи (Matt.6.34, Phil.4.6, 1Pet.5.7), а бытовое русское
«тревога» — только один. Русские слова синодального текста («забота»)
покрывают церковную лексику, но не современные формулировки.

Метод — data-driven, без ручных списков и без подгонки под eval:
версная ко-occurrence постингов post_topic внутри самого модуля.
Для каждого RU-термина (кириллица, n_post ≥ MIN_POSTS) ищем EN-термины
(ASCII), чьи постинги чаще всего встречаются в тех же стихах; косинусная
близость ≥ MIN_COS при ≥ MIN_COOC совместных стихах → топ-3 цели
записываются в term_alias. Проекция label_ru→label_en из concepts.tsv
(та же идея, предписанная аудитом) покрывает только 133/8022 концепта
и используется как дополнительный источник: совпадающие цели
усиливают уверенность, уникальные дописываются.

Выход — НОВЫЙ модуль semantic-vec-rualias.sb (оригинал не трогаем,
ограничение владельца): полная копия semantic-vec.sb, в которой таблица
term_alias дополнена RU-строками. Пересборка индекса не нужна: рантайм
читает term_alias напрямую (semantic.rs::search_ranked шаг 12).

Запуск:
  STUDYBIBLE_DATA=/home/ged300/StudyBible-data python3 tools/strongs/semantic/step09_ru_alias.py
"""

import json
import shutil
import sqlite3
import sys
from pathlib import Path

import numpy as np
import scipy.sparse as sp

sys.path.insert(0, str(Path(__file__).resolve().parent))
import step05_eval as base  # noqa: E402

SEM = base.SEM
MODULE = base.MODULE
OUT_MODULE = SEM / "semantic-vec-rualias.sb"
REPORT = SEM / "report-ru-alias.json"

MIN_POSTS = 10      # минимум постингов у RU-термина
MIN_POSTS_EN = 30   # минимум постингов у EN-цели (массовость = каноничность)
MIN_COOC = 4        # минимум совместных стихов
MIN_COS = 0.30      # косинусная близость постинг-множеств
TOP_K = 3           # целей на RU-термин
MAX_ALIAS_TERMS = 6 # слов в строке алиаса (как в английских: 1-3 слова)


def is_cyr(s: str) -> bool:
    return any("а" <= c <= "я" or c == "ё" for c in s)


def decode_pairs(blob: bytes):
    pos, prev, out = 0, 0, []
    while pos < len(blob):
        val = shift = 0
        while True:
            b = blob[pos]
            pos += 1
            val |= (b & 0x7F) << shift
            if not b & 0x80:
                break
            shift += 7
        prev += val
        out.append((prev, blob[pos]))
        pos += 1
    return out


def main() -> int:
    db = sqlite3.connect(f"file:{MODULE}?mode=ro", uri=True)
    # термины: vid → (term, norm)
    terms = {}
    for vid, term in db.execute("SELECT vid, term FROM vec_term"):
        terms[vid] = term
    norms = {}
    for norm, vid in db.execute("SELECT norm, vid FROM term_norm"):
        norms.setdefault(vid, norm)
    print(f"терминов {len(terms)}")

    # постинги post_topic → разреженная матрица terms × verses
    rows, cols = [], []
    vid_list = []
    vid_row = {}
    for vid, blob in db.execute("SELECT term_vid, blob FROM post_topic"):
        ps = decode_pairs(blob)
        if not ps:
            continue
        vid_row[vid] = len(vid_list)
        vid_list.append((vid, [v for v, _w in ps]))
    nv = max(v for _vid, ps in vid_list for v in ps) + 1
    for r, (_vid, ps) in enumerate(vid_list):
        rows.extend([r] * len(ps))
        cols.extend(ps)
    M = sp.csr_matrix(
        (np.ones(len(rows), np.float32), (rows, cols)),
        shape=(len(vid_list), nv),
    )
    print(f"матрица {M.shape}, nnz={M.nnz}")

    n_posts = np.asarray(M.sum(axis=1)).ravel()
    ru_rows, en_rows = [], []
    for r, (vid, _ps) in enumerate(vid_list):
        t = terms.get(vid, "")
        if is_cyr(t):
            if n_posts[r] >= MIN_POSTS:
                ru_rows.append(r)
        elif t.isascii() and t.replace(" ", "").isalpha():
            if n_posts[r] >= MIN_POSTS_EN:
                en_rows.append(r)
    print(f"ru-кандидатов {len(ru_rows)}, en-целей {len(en_rows)}")

    MR = M[ru_rows]
    ME = M[en_rows]
    CO = (MR @ ME.T).tocsr()  # co-occurrence counts
    # косинус: co / sqrt(n_ru * n_en)
    nru = n_posts[ru_rows]
    nen = n_posts[en_rows]

    aliases: dict[str, list[str]] = {}
    stats = {"ru_in": 0, "aliased": 0, "targets": 0}
    cx = CO.tocoo()
    best: dict[int, list[tuple[float, int, int]]] = {}
    for i, j, co in zip(cx.row, cx.col, cx.data):
        cos = co / np.sqrt(nru[i] * nen[j])
        if co >= MIN_COOC and cos >= MIN_COS:
            best.setdefault(i, []).append((float(cos), int(co), j))
    for i, lst in best.items():
        lst.sort(reverse=True)
        r = ru_rows[i]
        vid, _ps = vid_list[r]
        norm_ru = norms.get(vid)
        if not norm_ru or not is_cyr(norm_ru):
            continue
        stats["ru_in"] += 1
        targets: list[str] = []
        for _cos, _co, j in lst[:TOP_K]:
            ev = vid_list[en_rows[j]][0]
            et = terms.get(ev, "")
            # нормализованная форма должна существовать в term_norm —
            # иначе подстановка бесполезна
            enorm = norms.get(ev)
            if enorm and enorm not in targets:
                targets.append(enorm)
        if targets:
            key = " ".join(targets).split()
            # алиас-строка — слова через пробел; рантайм смотрит каждое
            # слово в term_norm отдельно (как английские алиасы шага 12)
            words = []
            for w in key:
                if w not in words:
                    words.append(w)
            aliases[norm_ru] = words[:MAX_ALIAS_TERMS]
            stats["aliased"] += 1
            stats["targets"] += len(targets)

    # concepts.tsv: label_ru → label_en (дополнительный курированный
    # источник; покрытие мало, но точность высокая)
    import csv
    con_n = 0
    cpath = SEM / "concepts.tsv"
    if cpath.exists():
        norm_index = {}
        for vid, nm in norms.items():
            norm_index.setdefault(nm, vid)
        for row in csv.DictReader(cpath.open(encoding="utf-8"), delimiter="\t"):
            lr, le = row["label_ru"].strip().lower(), row["label_en"].strip().lower()
            if not lr or not le or not is_cyr(lr):
                continue
            lr_n = base.norm(lr)
            le_n = base.norm(le)
            if not lr_n or not le_n or le_n not in norm_index:
                continue
            cur = aliases.get(lr_n, [])
            add = [w for w in le_n.split() if w not in cur]
            if add:
                aliases[lr_n] = (cur + add)[:MAX_ALIAS_TERMS]
                con_n += 1
    print(f"алиасов {len(aliases)} (concepts дополнил {con_n}), "
          f"ru с достаточной статистикой {stats['ru_in']}")

    # записываем в КОПИЮ модуля
    if not OUT_MODULE.exists():
        print(f"копия модуля → {OUT_MODULE}")
        shutil.copyfile(MODULE, OUT_MODULE)
    out = sqlite3.connect(str(OUT_MODULE))
    before = out.execute("SELECT count(*) FROM term_alias").fetchone()[0]
    ins = 0
    with out:
        for norm_ru, words in aliases.items():
            row = out.execute(
                "SELECT terms FROM term_alias WHERE norm=?", (norm_ru,)
            ).fetchone()
            val = " ".join(words)
            if row is None:
                out.execute(
                    "INSERT INTO term_alias(norm, terms) VALUES (?,?)",
                    (norm_ru, val),
                )
                ins += 1
            elif row[0] != val:
                # RU-ключи не пересекаются с английскими алиасами;
                # конфликт — перезаписываем свежей статистикой
                out.execute(
                    "UPDATE term_alias SET terms=? WHERE norm=?",
                    (val, norm_ru),
                )
                ins += 1
    after = out.execute("SELECT count(*) FROM term_alias").fetchone()[0]
    out.close()
    print(f"term_alias {before} → {after} (вставлено/обновлено {ins})")

    sample = dict(list(aliases.items())[:20])
    REPORT.write_text(json.dumps({
        "aliases": len(aliases), "inserted": ins,
        "params": {"MIN_POSTS": MIN_POSTS, "MIN_POSTS_EN": MIN_POSTS_EN,
                   "MIN_COOC": MIN_COOC, "MIN_COS": MIN_COS, "TOP_K": TOP_K},
        "sample": sample,
        "module_out": str(OUT_MODULE),
    }, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"-> {REPORT}")
    for k, v in list(aliases.items())[:15]:
        print(f"  {k} → {' '.join(v)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
