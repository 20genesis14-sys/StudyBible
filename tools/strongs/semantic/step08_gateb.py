#!/usr/bin/env python3
"""step08_gateb.py — Гейт B: пользовательский бенчмарк семантического поиска.

В отличие от step05_eval.py (recall@50 по справочникам Nave/Torrey XIX века)
меряет ценность топ-10 для живого пользователя на замороженном наборе
eval_user_queries_gateb.json (70 запросов, 35 RU / 35 EN, graded relevance
0/1/2 + misleading-разметка). FTS-канал идёт по russyn.idx (русский перевод,
версификация rsc) — как у реального русскоязычного пользователя; координаты
золота — eng, конвертация rsc→org→eng повторяет рантайм
(crates/studybible-core/src/versification.rs).

Варианты (--variant):
  pre  — поведение рантайма ДО починок 2026-12-17: стоп-лист только
         английский (31 слово), pos_w по сырому индексу токена,
         FTS-подзапросы по служебным словам («что», «где», «не»…).
  post — ПОСЛЕ починок: функциональные слова (STOP ∪ FN_EXTRA, en+ru) не
         извлекаются в термины и не порождают FTS-подзапросов,
         pos_w=1.0 у первого СОДЕРЖАТЕЛЬНОГО токена.
Известное ограничение реплики: баг сортировки top150 (перикопное сглаживание
брало топ-150 из неотсортированного пула) в Python-реплике не воспроизводится
— step05_eval.py всегда сортировал. Дельта pre/post отражает только
fn-фильтрацию.

Метрики: nDCG@10 (graded), MRR (первый rel≥1), hit@5 (rel≥2 в топ-5),
misleading@10 (доля misleading-стихов в топ-10), empty (пустые выдачи),
ms_mean (латентность Python, не рантайма).

Запуск:
  STUDYBIBLE_DATA=/home/ged300/StudyBible-data python3 tools/strongs/semantic/step08_gateb.py
"""

import argparse
import json
import sys
import time
from pathlib import Path

import numpy as np

sys.path.insert(0, str(Path(__file__).resolve().parent))
import step05_eval as base  # noqa: E402

DATA = base.DATA
SEM = base.SEM
MODULE = base.MODULE
GOLD_JSON = Path(__file__).resolve().parent / "eval_user_queries_gateb.json"
OUT = SEM / "report-gateb.json"
VRS_DIR = Path(__file__).resolve().parents[3] / "data" / "versification"

# FN_EXTRA — точная копия списка semantic.rs (en+ru).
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


def is_fn(w: str, boilerplate: bool = True) -> bool:
    if w in base.MATCH_STOP or w in FN_EXTRA:
        return True
    return boilerplate and w in base.BOILERPLATE


# ------------------------------------------------------ versification --
def parse_vrs(path: Path):
    """.vrs → (to_org, from_org): (BOOK,ch,vs) → [(BOOK,ch,vs)]. Строки
    `A = B` — переход «эта версификация → org» (комментарий versification.rs).
    Диапазоны сопоставляются по порядку, лишние — к последнему."""
    def expand(spec: str):
        # 'GEN 31:55' или 'GEN 32:1-32' или 'GEN 32:1-33:5' (не встречается)
        parts = spec.strip().split()
        if len(parts) != 2:
            return None
        book, cv = parts
        if ":" not in cv:
            return None
        ch_s, rest = cv.split(":", 1)
        if "-" in rest:
            v1_s, v2_s = rest.split("-", 1)
            if ":" in v2_s:  # межглавая дальность — не обрабатываем
                return None
        else:
            v1_s, v2_s = rest, rest
        try:
            ch, v1, v2 = int(ch_s), int(v1_s), int(v2_s)
        except ValueError:
            return None
        return [(book, ch, v) for v in range(v1, v2 + 1)]

    to_org, from_org = {}, {}
    for raw in path.read_text(encoding="utf-8").splitlines():
        line = raw.split("#")[0].strip()
        if not line or "=" not in line:
            continue
        if not line[0].isascii() or not (line[0].isupper() or line[0].isdigit()):
            continue
        lhs, rhs = line.split("=", 1)
        l, r = expand(lhs), expand(rhs)
        if not l or not r:
            continue
        for i in range(max(len(l), len(r))):
            a = l[min(i, len(l) - 1)]
            b = r[min(i, len(r) - 1)]
            to_org.setdefault(a, [])
            if b not in to_org[a]:
                to_org[a].append(b)
            from_org.setdefault(b, [])
            if a not in from_org[b]:
                from_org[b].append(a)
    return to_org, from_org


class Vrs:
    """Конвертация src → org → dst, идентичность по умолчанию."""

    def __init__(self, name: str):
        self.to_org, self.from_org = parse_vrs(VRS_DIR / f"{name}.vrs")

    def org_of(self, key):
        return self.to_org.get(key, [key])

    def loc_of(self, key):
        return self.from_org.get(key, [key])


def convert(key, src: Vrs, dst: Vrs):
    out = []
    for org in src.org_of(key):
        out.extend(dst.loc_of(org))
    return out or [key]


# ----------------------------------------------------------- osis gold --
def osis_books():
    """osis-имя → order_list (== book_id в off_verse)."""
    import csv
    out = {}
    with base.BOOKS_TSV.open(encoding="utf-8-sig", newline="") as f:
        for r in csv.DictReader(f, delimiter="\t"):
            if r.get("order_list", "").strip().isdigit() and r.get("osis"):
                out[r["osis"].strip().lower()] = int(r["order_list"])
    return out


def load_gateb(path: Path, vno_of_eng):
    name_of = osis_books()
    d = json.load(path.open(encoding="utf-8"))
    rows = []
    for q in d["queries"]:
        gold, misl = {}, {}
        for p in q["expected_passages"]:
            key = parse_osis(p["osis"], name_of)
            if not key:
                continue
            vno = vno_of_eng.get(key)
            if vno:
                gold[vno] = p["relevance"]
        for m in q.get("misleading_hits", []):
            key = parse_osis(m["osis"], name_of)
            if not key:
                continue
            vno = vno_of_eng.get(key)
            if vno:
                misl[vno] = 0
        rows.append({
            "id": q["id"], "lang": q["language"], "query": q["query"],
            "gold": gold, "misl": misl,
        })
    return d, rows


def parse_osis(s: str, name_of):
    import re
    m = re.match(r"^([A-Za-z0-9]+)\.(\d+)\.(\d+)$", s.strip())
    if not m:
        return None
    bid = name_of.get(m.group(1).lower())
    if bid is None:
        return None
    return (bid, int(m.group(2)), int(m.group(3)))


# ------------------------------------------------------------- engine --
class EngineGateB(base.Engine):
    def __init__(self, module, fts_idx, variant: str, target_vrs: str = "rsc",
                 flags: dict | None = None):
        super().__init__(module, fts_idx)
        self.variant = variant
        self.target_vrs = target_vrs
        # флаги починок 2026-12-18 (абляции): базовые значения включены
        # в base.Engine — здесь переопределяются по варианту.
        flags = flags or {}
        self.f_alias_stem = flags.get("alias_stem", True)
        self.f_boilerplate = flags.get("boilerplate", True)
        self.f_dedup = flags.get("dedup", True)
        self.max_terms = flags.get("max_terms", base.MAX_TERMS)
        self.rsc = Vrs(target_vrs)
        self.eng = Vrs("eng")
        # book code (GEN) → bid; books.code в semantic-vec.sb — верхний
        # регистр, как в fts.

    def is_fn_token(self, w: str) -> bool:
        return is_fn(w, self.f_boilerplate)

    def _is_fn(self, w: str) -> bool:
        return self.is_fn_token(w)

    # ------------------------------------------- match_terms варианты --
    def match_terms(self, nq: str, use_llm: bool = True):
        if self.variant == "pre":
            return super().match_terms(nq, use_llm)
        seen: dict[int, float] = {}
        tmpl: list = []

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
                " ORDER BY prio ASC, vid ASC LIMIT 4", (stem,),
            ).fetchall()

        raw = nq.split()
        has_content = any(not self._is_fn(t) for t in raw)
        ci = 0
        processed: set[str] = set()
        for tok in raw:
            if has_content and self._is_fn(tok):
                continue
            if len(tok) < 2 or len(seen) >= self.max_terms:
                continue
            if self.f_dedup:
                if tok in processed:
                    continue
                processed.add(tok)
            pos_w = 1.0 if ci == 0 else 0.75
            ci += 1
            rows = self.db.execute(
                "SELECT vid FROM term_norm WHERE norm=?", (tok,)).fetchall()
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
                    "SELECT vid FROM term_norm WHERE norm=?", (slot,)).fetchone()
                if row:
                    add(row[0])
            tmpl.append(vec)
        return seen, tmpl

    # ------------------------------------------------- FTS с конверсией --
    def fts_channel(self, query: str, nq: str):
        if self.fts is None:
            return {}
        words_all = nq.split()
        if self.variant in ("post", "routing", "fix1", "fix12", "fix123"):
            has_content = any(not self._is_fn(w) for w in words_all)
            words = [w for w in words_all if not has_content or not self._is_fn(w)]
        else:
            words = words_all
        queries = [(query, 1.0)]
        for w in words[:6]:
            queries.append((w, 0.8))
            if len(w) >= 4:
                queries.append((w + "\x00*", 0.5))
        rr: dict[int, float] = {}
        for fq, wq in queries:
            ws = [base.norm(t) for t in fq.split() if base.norm(t)]
            pref = fq.endswith("\x00*")
            hits = self._fts_hits(ws, pref)
            for rank, (code, ch, vs) in enumerate(hits):
                bid = self.bid_of.get(code)
                if bid is None:
                    continue
                # координаты FTS — версификация перевода (rsc) → eng
                vno = None
                for (bk, c2, v2) in convert((code, ch, vs), self.rsc, self.eng):
                    b2 = self.bid_of.get(bk)
                    if b2 is None:
                        continue
                    cand = self.vno_of_eng.get((b2, c2, v2))
                    if cand is not None:
                        vno = cand
                        break
                if vno is None:
                    continue
                rr[vno] = rr.get(vno, 0.0) + wq / (60.0 + rank)
        return rr


# ------------------------------------------------------------- metric --
def gateb_metrics(per_query, bc_of_vno=None):
    """per_query: список dict(id, gold{vno:rel}, misl{vno:0}, top[vnos]).
    hit@5 — строгое совпадение rel≥2; hit@5_pericope — перикопная
    терпимость ±3 стиха той же главы (калибровка раунда 2)."""
    ndcg, mrr, hit5, hit5p, misl_share, misl_q = [], [], [], [], [], []
    empty = 0
    for row in per_query:
        gold, misl, top = row["gold"], row["misl"], row["top"]
        if not top:
            empty += 1
        top10 = top[:10]
        dcg = sum(
            (2.0 ** gold[v] - 1.0) / np.log2(i + 2)
            for i, v in enumerate(top10) if v in gold
        )
        ideal = sorted(gold.values(), reverse=True)
        idcg = sum(
            (2.0 ** g - 1.0) / np.log2(i + 2)
            for i, g in enumerate(ideal[:10])
        )
        ndcg.append(dcg / idcg if idcg else 0.0)
        rr = 0.0
        for i, v in enumerate(top):
            if gold.get(v, 0) >= 1:
                rr = 1.0 / (i + 1)
                break
        mrr.append(rr)
        hit5.append(any(gold.get(v, 0) >= 2 for v in top[:5]))
        pericope = False
        if bc_of_vno:
            for v in top[:5]:
                b, c, vs = bc_of_vno.get(v, (0, 0, 0))
                for gv, rel in gold.items():
                    gb, gc, gvs = bc_of_vno.get(gv, (0, 0, 0))
                    if rel >= 2 and (b, c) == (gb, gc) and abs(vs - gvs) <= 3:
                        pericope = True
                        break
                if pericope:
                    break
        hit5p.append(pericope)
        if top10:
            misl_share.append(sum(1 for v in top10 if v in misl) / len(top10))
            misl_q.append(any(v in misl for v in top10))
        else:
            misl_share.append(0.0)
            misl_q.append(False)
    n = max(len(per_query), 1)
    return {
        "queries": len(per_query),
        "nDCG@10": round(float(sum(ndcg) / n), 4),
        "MRR": round(float(sum(mrr) / n), 4),
        "hit@5": round(float(sum(hit5) / n), 4),
        "hit@5_pericope": round(float(sum(hit5p) / n), 4),
        "misl@10": round(float(sum(misl_share) / n), 4),
        "misl_queries": round(float(sum(misl_q) / n), 4),
        "empty": empty,
    }


# Веса финального слияния по типу запроса — точная копия query routing
# semantic.rs (этап 4, 2026-12-18). Короткий lookup (1–2 содержательных
# слова) → картотека T; развёрнутый вопрос (≥4) → эмбеддинг D; 3 слова —
# прежние веса. Априорные (spec аудита), не калиброваны по Гейту B.
W_DEFAULT = (0.20, 0.10, 0.20, 0.45, 0.05)


def route_weights(query: str):
    n_content = sum(1 for t in base.norm(query).split() if not is_fn(t))
    if n_content <= 2:
        return (0.10, 0.10, 0.15, 0.60, 0.05)
    if n_content >= 4:
        return (0.35, 0.10, 0.20, 0.30, 0.05)
    return W_DEFAULT


def run_gateb(eng, rows, cfg):
    """eng — один движок ИЛИ dict lang→engine (fix3: EN-запросы идут по
    engbsb.idx в версификации eng напрямую, как у живого англоязычного
    пользователя; RU — russyn.idx с конверсией rsc→org→eng)."""
    out, ms = [], []
    eng_of = eng if isinstance(eng, dict) else None
    single = None if eng_of else eng
    routing = (single or next(iter(eng_of.values()))).variant == "routing"
    for row in rows:
        e = eng_of.get(row["lang"]) if eng_of else single
        if e is None:
            e = next(iter(eng_of.values()))
        w = route_weights(row["query"]) if routing else W_DEFAULT
        base.W_D, base.W_A, base.W_F, base.W_T, base.W_X = w
        scored, _pool = e.ranked(row["query"], cfg)
        ms.append(e.last_ms)
        out.append({**row, "top": [v for _, v in scored]})
    base.W_D, base.W_A, base.W_F, base.W_T, base.W_X = W_DEFAULT
    eng_any = eng["ru"] if isinstance(eng, dict) else eng
    m = gateb_metrics(out, eng_any.bc_of_vno)
    m["ms_mean"] = round(sum(ms) / max(len(ms), 1), 1)
    return m, out


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--variant", default="both",
                    help="pre|post|routing|both или список через запятую")
    ap.add_argument("--fts", default=str(DATA / "modules" / "russyn.idx"))
    ap.add_argument("--module", default=str(MODULE),
                    help="semantic-vec модуль (для замера копии с RU-алиасами)")
    ap.add_argument("--per-query", action="store_true", help="печатать разбор по запросам")
    ap.add_argument("--max-terms", type=int, default=base.MAX_TERMS,
                    help="бюджет терминов match_terms (эксперимент 12→16)")
    args = ap.parse_args()

    cfg = base.CONFIGS["fused"]
    d, rows = load_gateb(GOLD_JSON, {})
    # vno_of_eng нужен для золота — поднимем из первого движка
    # Варианты починок 2026-12-18 (абляции поверх замороженного post):
    #   post   — эталон заморозки: ВСЕ починки выключены;
    #   fix1   — стем-fallback term_alias + дедупликация norm-токенов;
    #   fix12  — fix1 + метатекстовый boilerplate-стоплист;
    #   fix123 — fix12 + честный FTS для EN (engbsb.idx, версификация
    #            eng напрямую — методологическая правка harness).
    FIX_FLAGS = {
        "post": {"alias_stem": False, "boilerplate": False, "dedup": False},
        "fix1": {"alias_stem": True, "boilerplate": False, "dedup": True},
        "fix12": {"alias_stem": True, "boilerplate": True, "dedup": True},
        "fix123": {"alias_stem": True, "boilerplate": True, "dedup": True},
    }
    variants = ["pre", "post"] if args.variant == "both" else args.variant.split(",")
    engines = {}
    eng_ru = Path(args.fts)
    eng_en = DATA / "modules" / "engbsb.idx"
    for v in variants:
        if v == "pre":
            engines[v] = EngineGateB(Path(args.module), eng_ru, v, "rsc",
                                     {"alias_stem": False, "boilerplate": False,
                                      "dedup": False})
            continue
        flags = dict(FIX_FLAGS.get(v, FIX_FLAGS["post"]))
        flags["max_terms"] = args.max_terms
        if v == "fix123" and eng_en.exists():
            # per-lang: RU как раньше, EN — честный английский канал
            engines[v] = {
                "ru": EngineGateB(Path(args.module), eng_ru, v, "rsc", flags),
                "en": EngineGateB(Path(args.module), eng_en, v, "eng", flags),
            }
        else:
            engines[v] = EngineGateB(Path(args.module), eng_ru, v, "rsc", flags)
    first = engines[variants[0]]
    vno_of_eng = (first["ru"] if isinstance(first, dict) else first).vno_of_eng
    d, rows = load_gateb(GOLD_JSON, vno_of_eng)
    n_ru = sum(1 for r in rows if r["lang"] == "ru")
    print(f"gate B: {len(rows)} запросов (ru {n_ru} / en {len(rows)-n_ru}), "
          f"frozen={d.get('frozen')}, fts={args.fts}")

    report = {"gold": str(GOLD_JSON), "module": str(MODULE), "fts": args.fts,
              "frozen": d.get("frozen"), "variants": {}}
    results = {}
    for v in variants:
        eng = engines[v]
        m, per = run_gateb(eng, rows, cfg)
        results[v] = (m, per)
        eng_any = eng["ru"] if isinstance(eng, dict) else eng
        report["variants"][v] = {"metrics": m, "per_query": [
            {"id": r["id"], "query": r["query"],
             "top10_eng": [list(eng_any.bc_of_vno.get(x, (0, 0, 0))) for x in r["top"][:10]],
             "gold_hit10": [int(x in r["gold"]) for x in r["top"][:10]]}
            for r in per]}
        print(f"{v:4s} | nDCG@10={m['nDCG@10']:.3f} MRR={m['MRR']:.3f} "
              f"hit@5={m['hit@5']:.3f} hit@5p={m['hit@5_pericope']:.3f} misl@10={m['misl@10']:.3f} "
              f"misl_q={m['misl_queries']:.3f} empty={m['empty']} ms={m['ms_mean']}")
    if "pre" in results and "post" in results:
        a, b = results["pre"][0], results["post"][0]
        print("delta | " + " ".join(
            f"{k}={b[k]-a[k]:+.3f}" for k in ("nDCG@10", "MRR", "hit@5", "misl@10")))
        report["delta_post_pre"] = {k: round(b[k] - a[k], 4) for k in
                                    ("nDCG@10", "MRR", "hit@5", "misl@10", "misl_queries")}
    if args.per_query:
        for v in variants:
            print(f"--- {v}")
            for r in results[v][1]:
                gh = sum(1 for x in r["top"][:10] if x in r["gold"])
                mh = sum(1 for x in r["top"][:10] if x in r["misl"])
                print(f"  {r['id']:10s} g{gh} m{mh} | {r['query']}")
    OUT.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
    print(f"-> {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
