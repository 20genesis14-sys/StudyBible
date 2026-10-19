"""Синтез step-ru: структурированные современные русские словарные значения (Plan v1.2, Шаг 2).

Заполняет lex_def (lang='ru', def_source='step-ru') на ВСЕ 22 743 ключа lex:
- Для ключей с >= 2 привязанными значениями UBS в ubs-senses-bound.json формирует
  многозначную статью с нумерованными пунктами 1) [Домен] глоссы (в пер.: ...); 2) ...,
  используя переведённые домены UBS, словарь английских -> русских глосс и
  корпусные переводы ключа в стихах refs_eng каждого значения по 4 русским слоям
  (ru_rlob, ru_rob, russyn, rusb) с учётом реальной версификации каждого слоя (R2-01, NM-01).
- Для остальных ключей сохраняет компактный формат {gloss} (— {sense_label}) +
  Семантическая область: {domain}.

def_source='step-ru', def_license='CC BY 4.0', conf=8, review='auto'.
Идемпотентно: сначала удаляет свои строки, затем пересчитывает.
"""
from __future__ import annotations

import collections
import json
import re
import sqlite3
import sys
from pathlib import Path

DATA = Path("D:/StudyBible-data")
REPO = Path(__file__).resolve().parents[3]
LEX_DIR = DATA / "work" / "strongs" / "lexicon"
LEX_SB = LEX_DIR / "strongs-step-ru.sb"
EN_SB = LEX_DIR / "strongs-step.sb"
BOUND_JSON = LEX_DIR / "ubs-senses-bound.json"
VERSE_MAP_JSON = DATA / "work" / "strongs" / "measure" / "verse_map.json"
LAYERS_DIR = DATA / "work" / "strongs" / "layers"
MODULES_DIR = DATA / "modules"

sys.path.insert(0, str(REPO / "tools" / "strongs" / "lexicon"))
sys.path.insert(0, str(REPO / "tools" / "strongs" / "lexicon_ru"))
sys.path.insert(0, str(REPO / "tools" / "strongs" / "pipeline"))
import common as C  # noqa: E402
from sns_labels_ru import SNS_LABELS_RU  # noqa: E402
from build_ru_layers import AUX_RU_WORDS, build_rsc_to_eng, norm_ru, tokenize_module  # noqa: E402

ROW_CONF = 8

# Краткие русские имена книг (Синодальный) для дифференциатора «— стихи: …»
RU_BOOK = {
    1: "Быт", 2: "Исх", 3: "Лев", 4: "Чис", 5: "Втор", 6: "Нав", 7: "Суд",
    8: "Руфь", 9: "1 Цар", 10: "2 Цар", 11: "3 Цар", 12: "4 Цар",
    13: "1 Пар", 14: "2 Пар", 15: "Езд", 16: "Неем", 17: "Эсф", 18: "Иов",
    19: "Пс", 20: "Притч", 21: "Еккл", 22: "Песн", 23: "Ис", 24: "Иер",
    25: "Плач", 26: "Иез", 27: "Дан", 28: "Ос", 29: "Иоил", 30: "Амос",
    31: "Авд", 32: "Иона", 33: "Мих", 34: "Наум", 35: "Авв", 36: "Соф",
    37: "Агг", 38: "Зах", 39: "Мал", 40: "Мф", 41: "Мк", 42: "Лк",
    43: "Ин", 44: "Деян", 45: "Рим", 46: "1 Кор", 47: "2 Кор", 48: "Гал",
    49: "Еф", 50: "Флп", 51: "Кол", 52: "1 Фес", 53: "2 Фес", 54: "1 Тим",
    55: "2 Тим", 56: "Тит", 57: "Флм", 58: "Евр", 59: "Иак", 60: "1 Пет",
    61: "2 Пет", 62: "1 Ин", 63: "2 Ин", 64: "3 Ин", 65: "Иуд", 66: "Откр",
}


def fmt_refs_ru(refs: list, limit: int = 3) -> str:
    """refs_eng [(b,c,v),...] -> 'Иов 15:10; Иов 31:25' (RU-сокращения книг)."""
    out = []
    for r in refs[:limit]:
        try:
            b, c, v = int(r[0]), int(r[1]), int(r[2])
        except (TypeError, ValueError, IndexError):
            continue
        nm = RU_BOOK.get(b, f"кн{b}")
        out.append(f"{nm} {c}:{v}" if v else f"{nm} {c} (вступ.)")
    return "; ".join(out)


def en_def_snippet(defs_en: list, limit: int = 48) -> str:
    """Короткий читаемый фрагмент первого EN-определения — последний
    дифференциатор строк, когда совпали домен, глоссы и стихи."""
    d = (defs_en or [""])[0] if defs_en else ""
    d = re.sub(r"^\[[^\]]*\]\s*", "", d)
    d = re.sub(r"\{[A-Za-z]:(.*?)(?:<[^>]*>)?\}", r"\1", d)
    d = re.sub(r"[◄►=]", " ", d)
    d = re.sub(r"\s+", " ", d).strip(" -—;,.")
    return d[:limit].rstrip()


def ru_part(sense_label: str) -> str:
    """'love → любовь; любви' -> 'любовь; любви' (русская часть метки)."""
    if sense_label and "→" in sense_label:
        return sense_label.split("→", 1)[1].strip()
    return (sense_label or "").strip()


def build_en2ru_gloss_map(
    en_db: sqlite3.Connection, ru_db: sqlite3.Connection
) -> tuple[dict[str, collections.Counter], dict[tuple[str, str], collections.Counter]]:
    """Строит карту en_gloss -> Counter(ru_lemma) и доменно-зависимую карту (en_gloss, dom_ru) -> Counter(ru_lemma)."""
    en2ru: dict[str, collections.Counter] = collections.defaultdict(collections.Counter)
    en2ru_dom: dict[tuple[str, str], collections.Counter] = collections.defaultdict(collections.Counter)
    ru_rows = {
        k: (g, d)
        for k, g, d in ru_db.execute("SELECT key, gloss, sense_domain FROM lex").fetchall()
    }
    for k, eg in en_db.execute("SELECT key, gloss FROM lex"):
        if k not in ru_rows or not eg:
            continue
        rg_raw, rdom_raw = ru_rows[k]
        if not rg_raw:
            continue
        rg = re.sub(r"\s*\(в Син\.:[^)]*\)", "", rg_raw).strip()
        # Берём только словарную часть (до ';'), отсекая корпусные словоформы после ';'
        rg_head = rg.split(";")[0].strip()
        if not rg_head:
            continue
        rdoms = [d.strip() for d in (rdom_raw or "").split(";") if d.strip()]
        eg_clean = re.sub(r"\([^)]*\)", "", eg).strip().lower()
        en2ru[eg_clean][rg_head] += 2
        for dm in rdoms:
            en2ru_dom[(eg_clean, dm)][rg_head] += 3
        for part in re.split(r"[;/,:]", eg_clean):
            p = part.strip()
            if p:
                en2ru[p][rg_head] += 1
                for dm in rdoms:
                    en2ru_dom[(p, dm)][rg_head] += 2
                p_no_to = re.sub(r"^to\s+", "", p).strip()
                if p_no_to and p_no_to != p:
                    en2ru[p_no_to][rg_head] += 1
                    for dm in rdoms:
                        en2ru_dom[(p_no_to, dm)][rg_head] += 2
    for ek, rv in SNS_LABELS_RU.items():
        ek_c = ek.strip().lower()
        rv_c = rv.split(";")[0].strip()
        if ek_c and rv_c:
            en2ru[ek_c][rv_c] += 5
            ek_no_to = re.sub(r"^to\s+", "", ek_c).strip()
            if ek_no_to != ek_c:
                en2ru[ek_no_to][rv_c] += 4
    return en2ru, en2ru_dom


def load_verse_ru_index() -> dict[tuple[int, int, int, str], collections.Counter]:
    """Строит индекс (book_id, eng_ch, eng_v, code_or_base) -> Counter(ru_word) по 4 русским слоям (R2-01, NM-01)."""
    vmap = json.loads(VERSE_MAP_JSON.read_text(encoding="utf-8"))
    rsc_to_eng = build_rsc_to_eng(vmap)

    verse_ru: dict[tuple[int, int, int, str], collections.Counter] = collections.defaultdict(collections.Counter)

    layer_specs = [
        (MODULES_DIR / "ru_rlob.sb", LAYERS_DIR / "ru_rlob-strongs.sb", 2, "eng"),
        (MODULES_DIR / "ru_rob.sb", LAYERS_DIR / "ru_rob-strongs.sb", 2, "ref_or_rsc"),
        (MODULES_DIR / "russyn.sb", LAYERS_DIR / "russyn-strongs.sb", 1, "ref_or_rsc"),
        (LAYERS_DIR / "rusb.sb", LAYERS_DIR / "rusb-strongs.sb", 1, "rsc_only"),
    ]

    ref_rx = re.compile(r"^[A-Za-z0-9]+\.(\d+)\.(\d+)#")

    for mod_sb, lay_sb, weight, mode in layer_specs:
        if not mod_sb.exists() or not lay_sb.exists():
            continue
        _meta, verses = tokenize_module(mod_sb)
        con = sqlite3.connect(lay_sb)
        for bid, ch, v, widx, ref, strong, conf, flags in con.execute(
            "SELECT book_id, chapter, verse, word, ref, strong, conf, flags FROM links"
        ):
            if conf < 8 or "head" not in (flags or ""):
                continue
            ws = verses.get((bid, ch, v), ([], []))[0]
            if widx >= len(ws):
                continue
            wn = norm_ru(ws[widx])
            if len(wn) < 2 or wn in AUX_RU_WORDS:
                continue

            eng_targets: list[tuple[int, int, int]] = []
            if mode == "eng":
                eng_targets = [(bid, ch, v)]
            elif mode == "ref_or_rsc" and ref:
                tok0 = ref.split()[0]
                m = ref_rx.match(tok0)
                if m:
                    # NM-01: book_id инвариантен между rsc и eng, берём bid из столбца book_id
                    eng_targets = [(bid, int(m.group(1)), int(m.group(2)))]
            if not eng_targets:
                base_targets = rsc_to_eng.get((bid, ch, v), [(bid, ch, v)])
                for eb, ec, ev in base_targets:
                    eng_targets.append((eb, ec, ev))
                    if eb == 19 and ev == 1:
                        eng_targets.append((19, ec, 0))

            codes = [c for c in (strong or "").split() if not c.startswith("H9")]
            if not codes:
                continue
            for eb, ec, ev in eng_targets:
                for code in codes:
                    verse_ru[(eb, ec, ev, code)][wn] += weight
                    cl = C.classic(code)
                    if cl and cl != code:
                        verse_ru[(eb, ec, ev, cl)][wn] += weight
        con.close()

    return verse_ru


def compose_single(gloss: str, sense_label: str, domain: str) -> str:
    """Компактная статья для однозначного ключа."""
    parts = [gloss]
    if sense_label:
        rs = ru_part(sense_label)
        if rs and rs != gloss:
            parts.append(rs)
    text = " — ".join(p for p in parts if p)
    if domain:
        text += "\nСемантическая область: " + domain
    return text


def compose_multi(
    key: str,
    en_gloss_self: str,
    gloss: str,
    sense_label: str,
    domain: str,
    senses: list[dict],
    en2ru: dict[str, collections.Counter],
    en2ru_dom: dict[tuple[str, str], collections.Counter],
    verse_ru: dict[tuple[int, int, int, str], collections.Counter],
    single_kid_base: str | None,
) -> str:
    """Формирует многозначную русскую статью step-ru по привязанным значениям UBS."""
    self_rg_head = re.sub(r"\s*\(в Син\.:[^)]*\)", "", gloss or "").split(";")[0].strip()
    self_eg_parts = {
        re.sub(r"^to\s+", "", p.strip().lower()).strip()
        for p in re.split(r"[;/,:]", re.sub(r"\([^)]*\)", "", en_gloss_self or ""))
        if p.strip()
    }
    self_eg_parts.add(re.sub(r"\([^)]*\)", "", en_gloss_self or "").strip().lower())

    # (dom_tag, defs_en-key, ru_gls, corp_ctr, refs_eng)
    grouped: list[tuple[str, tuple, list[str], collections.Counter[str], list]] = []

    for s in senses:
        doms_ru = [d for d in (s.get("doms_ru") or []) if d]
        dom_tag = "; ".join(doms_ru[:2]) if doms_ru else ""

        # 1) Доменно-уточнённый перевод английских глосс значения (с приоритетом собственной глоссы ключа)
        ru_gls: list[str] = []
        for g_en in s.get("glosses_en") or []:
            gc = g_en.strip().lower()
            gc_no_to = re.sub(r"^to\s+", "", gc).strip()
            best = ""
            if self_rg_head and (gc in self_eg_parts or gc_no_to in self_eg_parts):
                best = self_rg_head
            if not best:
                for dm in doms_ru:
                    cand_d = en2ru_dom.get((gc, dm)) or en2ru_dom.get((gc_no_to, dm))
                    if cand_d:
                        best = cand_d.most_common(1)[0][0]
                        break
            if not best:
                cand = en2ru.get(gc) or en2ru.get(gc_no_to)
                if cand:
                    best = cand.most_common(1)[0][0]
            if best and best not in ru_gls:
                ru_gls.append(best)

        # 2) Корпусные русские переводы ключа именно в стихах refs_eng этого значения
        corp_ctr: collections.Counter[str] = collections.Counter()
        for b, c, v in s.get("refs_eng") or []:
            bcv_k = (int(b), int(c), int(v), key)
            if bcv_k in verse_ru:
                corp_ctr.update(verse_ru[bcv_k])
            elif single_kid_base and (int(b), int(c), int(v), single_kid_base) in verse_ru:
                corp_ctr.update(verse_ru[(int(b), int(c), int(v), single_kid_base)])

        # Сливаем только истинные дубликаты: одинаковый домен + идентичные
        # англ. определения (одно значение дошло до ключа разными путями).
        defs_t = tuple(s.get("defs_en") or [])
        merged = False
        for prev_dom, prev_defs, prev_gls, prev_ctr, prev_refs in grouped:
            if prev_dom == dom_tag and prev_defs == defs_t:
                if not prev_gls and ru_gls:
                    prev_gls.extend(ru_gls[:3])
                prev_ctr.update(corp_ctr)
                prev_refs += s.get("refs_eng") or []
                merged = True
                break
        if not merged:
            grouped.append((dom_tag, defs_t, ru_gls[:3], corp_ctr, list(s.get("refs_eng") or [])))

    rows: list[list] = []  # [line, refs_eng, defs_en]
    for dom_tag, defs_t, ru_gls, corp_ctr, refs_eng in grouped:
        top_corp = [
            w
            for w, _ in corp_ctr.most_common(4)
            if not re.search(r"ипостас|триипост|единосущ", w, re.I)
        ][:3]

        body_parts: list[str] = []
        if ru_gls:
            body_parts.append("; ".join(ru_gls[:3]))
        if top_corp:
            corp_str = ", ".join(top_corp)
            if not ru_gls:
                body_parts.append(corp_str)
            elif corp_str.lower() not in "; ".join(ru_gls[:3]).lower():
                body_parts.append(f"(в пер.: {corp_str})")
        if not body_parts:
            body_parts.append(self_rg_head or gloss)

        body = " ".join(body_parts).strip()
        line = f"[{dom_tag}] {body}" if dom_tag else body
        rows.append([line, list(refs_eng), list(defs_t)])

    # Дифференциация одинаковых строк: ВСЕ члены коллидирующей группы
    # получают различитель. Уровни: стихи -> фрагмент EN-определения ->
    # «вариант N». Строки не отбрасываются молча.
    by_norm: dict[str, list[int]] = collections.defaultdict(list)
    for i, r in enumerate(rows):
        by_norm[r[0].lower()].append(i)
    for idxs in by_norm.values():
        if len(idxs) < 2:
            continue
        for i in idxs:
            rs = fmt_refs_ru(rows[i][1])
            if rs:
                rows[i][0] += " — стихи: " + rs
        sub: dict[str, list[int]] = collections.defaultdict(list)
        for i in idxs:
            sub[rows[i][0].lower()].append(i)
        for jidxs in sub.values():
            if len(jidxs) < 2:
                continue
            for j in jidxs:
                frag = en_def_snippet(rows[j][2])
                if frag:
                    rows[j][0] += " — ⟨" + frag + "⟩"
            sub2: dict[str, list[int]] = collections.defaultdict(list)
            for j in jidxs:
                sub2[rows[j][0].lower()].append(j)
            for kidxs in sub2.values():
                if len(kidxs) > 1:
                    for n, k in enumerate(kidxs, 1):
                        rows[k][0] += f" — вариант {n}"

    items = [r[0] for r in rows]

    if len(items) < 2:
        return compose_single(gloss, sense_label, domain)

    header = gloss
    if sense_label:
        rs = ru_part(sense_label)
        if rs and rs != gloss:
            header = f"{gloss} — {rs}"

    numbered = "\n".join(f"{i}) {it}" for i, it in enumerate(items, 1))
    text = f"{header}\n{numbered}"
    if domain:
        text += "\nСемантическая область: " + domain
    return text


def main() -> None:
    con = sqlite3.connect(LEX_SB)
    en_con = sqlite3.connect(EN_SB)

    bound: dict[str, list[dict]] = {}
    if BOUND_JSON.exists():
        bound = json.loads(BOUND_JSON.read_text(encoding="utf-8"))

    en2ru, en2ru_dom = build_en2ru_gloss_map(en_con, con)
    verse_ru = load_verse_ru_index()
    en_gloss_map = dict(en_con.execute("SELECT key, gloss FROM lex").fetchall())

    kids_count: collections.Counter[str] = collections.Counter()
    base_of_map: dict[str, str] = {}
    for k, b in con.execute("SELECT key, base FROM lex"):
        base_of_map[k] = b or ""
        if b:
            kids_count[b] += 1

    con.execute("DELETE FROM lex_def WHERE def_source='step-ru'")
    rows = []
    multi_cnt = 0
    for k, g, s, d in con.execute("SELECT key, gloss, sense_label, sense_domain FROM lex"):
        senses = bound.get(k, [])
        if len(senses) >= 2:
            b = base_of_map.get(k, "")
            single_base = b if kids_count.get(b, 0) == 1 else None
            txt = compose_multi(
                k, en_gloss_map.get(k, ""), g, s, d, senses, en2ru, en2ru_dom, verse_ru, single_base
            )
            if "\n1) " in txt:
                multi_cnt += 1
        else:
            txt = compose_single(g, s, d)
        rows.append((k, "ru", txt, "step-ru", "CC BY 4.0", ROW_CONF, "", "auto"))

    con.executemany(
        "INSERT INTO lex_def(key, lang, def, def_source, def_license, conf, flags, review)"
        " VALUES(?,?,?,?,?,?,?,?)",
        rows,
    )
    con.commit()

    n_lex = con.execute("SELECT count(*) FROM lex").fetchone()[0]
    n_step = con.execute("SELECT count(*) FROM lex_def WHERE def_source='step-ru'").fetchone()[0]
    orphan = con.execute(
        "SELECT count(*) FROM lex_def d WHERE d.def_source='step-ru'"
        " AND NOT EXISTS (SELECT 1 FROM lex l WHERE l.key=d.key)"
    ).fetchone()[0]
    con.close()
    en_con.close()
    print(f"synthesize_step_ru: rows={len(rows)} multi={multi_cnt} lex={n_lex} step-ru={n_step} orphan={orphan}")
    assert n_step == n_lex == len(rows), "покрытие step-ru != число ключей lex"
    assert orphan == 0, "сироты step-ru"


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
