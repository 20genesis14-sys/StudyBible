"""Точная привязка значений UBS (SDBH и SDGNT) к ключам dStrong (Plan v1.2, Шаг 1).

Решает две системные проблемы лексикона:
1. Утечка базовых значений (H0411-проблема): привязывает каждое значение
   LEXMeaning в SDBH и SDGNT не ко всем кодам StrongCodes статьи и не к
   разделяемому непаддированному base, а непосредственно к конкретным ключам
   lex.key (dStrong), которые реально встречаются в стихах LEXReferences
   этого значения (с раздельным подсчётом голосов для арамейских A#### и
   ивритских H#### баз, порогом 15 %, защитой редких гапакс-подключей и
   контролируемым фолбэком).
2. Сохранение многозначности (H3524-проблема): сохраняет для каждого lex.key
   все привязанные к нему значения LEXMeaning в структурированный артефакт
   work/strongs/lexicon/ubs-senses-bound.json (для многозначного синтеза
   step-ru) и собирает полный список доменов в lex.sense_domain.

Также обновляет ubs-sdbh/ubs-sdgnt, lex.sense_domain и таблицу entries в
strongs-step.sb, а также ubs-sdbh/ubs-sdgnt и lex.sense_domain в
strongs-step-ru.sb.
"""
from __future__ import annotations

import collections
import json
import re
import sqlite3
import sys
import unicodedata
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(REPO / "tools" / "strongs" / "lexicon_ru"))
import common as C  # noqa: E402
from ubs_domains_ru import DOMAIN_EN_TO_RU  # noqa: E402

UBSH_PATH = C.SRC / "ubs-dictionaries" / "dictionaries" / "hebrew" / "JSON" / "UBSHebrewDic-v0.9.3-en.JSON"
UBSG_PATH = C.SRC / "ubs-dictionaries" / "dictionaries" / "greek" / "JSON" / "UBSGreekNTDic-v1.1-en.JSON"
ORIG_SB = C.DATA / "work" / "strongs" / "orig" / "step-orig.sb"
EN_SB = C.WORK / "strongs-step.sb"
RU_SB = C.WORK / "strongs-step-ru.sb"
BOUND_JSON = C.WORK / "ubs-senses-bound.json"
REPORT_MD = C.WORK / "report-ubs-bind.md"

SHORT_WHITELIST = {"go", "do", "be", "ox", "no"}
STOP_WORDS = {"the", "and", "for", "with", "from", "into", "unto", "upon", "out", "one", "someone", "something"}


def translate_domain_hdr(en_hdr: str) -> str:
    parts = [p.strip() for p in en_hdr.split(";") if p.strip()]
    out = []
    for p in parts:
        ru = DOMAIN_EN_TO_RU.get(p, p)
        if ru and ru not in out:
            out.append(ru)
    return "; ".join(out)


def gloss_tokens(text: str) -> set[str]:
    """Токены глоссы со стеммингом (NM-02: 'what' НЕ входит в стоп-слова)."""
    out: set[str] = set()
    for w in re.findall(r"[a-z]+", (text or "").lower()):
        if w in STOP_WORDS:
            continue
        if len(w) >= 3 or w in SHORT_WHITELIST:
            out.add(w)
            if len(w) >= 4 and w.endswith("s"):
                out.add(w[:-1])
            if len(w) >= 5:
                out.add(w[:5])
    return out


def load_orig_indices():
    """Строит индексы вхождений dStrong по масоретским стихам (TAHOT) и НЗ (step-orig)."""
    mas2eng: dict[tuple[int, int, int], set[tuple[int, int, int]]] = collections.defaultdict(set)
    v_mas: dict[tuple[int, int, int], set[str]] = collections.defaultdict(set)
    ds_verses_h: dict[str, set[tuple[int, int, int]]] = collections.defaultdict(set)

    step_dir = C.STEP / "Translators Amalgamated OT+NT"
    for path in sorted(step_dir.glob("TAHOT*")):
        for line in open(path, encoding="utf-8-sig"):
            m = C.meas.REF.match(line)
            if not m or m.group(1) not in C.STEPAB:
                continue
            cols = line.split("\t")
            if len(cols) < 5:
                continue
            codes = {x for x in re.findall(r"H\d{4,5}[A-Za-z]?", cols[4]) if not re.match(r"^H9\d{3}", x)}
            if not codes:
                continue
            bnum = C.STEPAB[m.group(1)]
            ech, ev = int(m.group(2)), int(m.group(3))
            _, sc, sv = C.parse_src_bcv(bnum, ech, ev, m.group(4))
            mas2eng[(bnum, sc, sv)].add((bnum, ech, ev))
            v_mas[(bnum, sc, sv)] |= codes
            for ds in codes:
                ds_verses_h[ds].add((bnum, sc, sv))

    v_nt: dict[tuple[int, int, int], set[str]] = collections.defaultdict(set)
    ds_verses_g: dict[str, set[tuple[int, int, int]]] = collections.defaultdict(set)
    st = sqlite3.connect(ORIG_SB)
    for bid, ch, v, s in st.execute(
        "SELECT book_id, chapter, verse, strong FROM tokens WHERE strong IS NOT NULL AND book_id >= 40"
    ):
        for x in re.findall(r"G\d{4,5}[A-Za-z]?", s):
            if re.match(r"^G9\d{3}", x):
                continue
            v_nt[(bid, ch, v)].add(x)
            ds_verses_g[x].add((bid, ch, v))
    st.close()

    ds_total = {k: len(vs) for k, vs in ds_verses_h.items()}
    for k, vs in ds_verses_g.items():
        ds_total[k] = len(vs)
    return mas2eng, v_mas, v_nt, ds_total


def norm_lemma(s: str) -> str:
    """NFD + снятие диакритики (евр. огласовки и греч. акценты) + casefold."""
    return "".join(
        ch for ch in unicodedata.normalize("NFD", s or "") if not unicodedata.combining(ch)
    ).casefold().strip()


def bind_ubs_corpus(
    raw_entries: list[dict],
    pref: str,
    v_tokens: dict[tuple[int, int, int], set[str]],
    mas2eng: dict[tuple[int, int, int], set[tuple[int, int, int]]] | None,
    ds_total: dict[str, int],
    all_keys: list[str],
    lmap: dict,
    core: dict,
    lemma2keys: dict[str, list[str]] | None = None,
    lex_lemma: dict[str, str] | None = None,
    lex_source: dict[str, str] | None = None,
    overrides: dict[str, str] | None = None,
):
    def base_of(k: str) -> str:
        return (lmap.get(k) or {}).get("base") or C.classic(k) or k

    def k_gloss(k: str) -> str:
        return (((lmap.get(k) or {}).get("gloss") or ((core.get(k) or {}).get("glosses") or [""])[0]) or "").lower()

    kids_of: dict[str, list[str]] = collections.defaultdict(list)
    for k in all_keys:
        if k.startswith(pref):
            kids_of[base_of(k)].append(k)

    bound_by_key: dict[str, list[dict]] = collections.defaultdict(list)
    stats = collections.Counter()
    unbound_examples: list[tuple[str, list[str], list[str]]] = []

    # Пред-проход: для безкодовых статей вида «alternative form of {L:X}»
    # строим карту норм.лемма -> леммы-цели (для variant-разрешения ниже;
    # транзитивно: цель может быть такой же вариантной записью).
    alt_targets: dict[str, list[str]] = collections.defaultdict(list)
    for e0 in raw_entries:
        if e0.get("StrongCodes"):
            continue
        for bf0 in e0.get("BaseForms") or []:
            for m0 in bf0.get("LEXMeanings") or []:
                for s0 in m0.get("LEXSenses") or []:
                    if s0.get("LanguageCode") != "en":
                        continue
                    d0 = s0.get("DefinitionShort") or s0.get("DefinitionLong") or ""
                    if "alternative form" not in d0.lower():
                        continue
                    for t in re.findall(r"\{L:([^}<]+?)(?:<[^>]*>)?\}", d0):
                        alt_targets[norm_lemma(e0.get("Lemma", ""))].append(t)

    def resolve_variant(nlem: str, seen: set[str]) -> set[str]:
        """норм.лемма -> lex-ключи: прямо по lemma2keys или транзитивно
        через цепочку 'alternative form of'."""
        ks = {k for k in (lemma2keys or {}).get(nlem, []) if k.startswith(pref)}
        if ks:
            return ks
        out: set[str] = set()
        for t in alt_targets.get(nlem, []):
            nt = norm_lemma(t)
            if nt and nt not in seen:
                seen.add(nt)
                out |= resolve_variant(nt, seen)
        return out

    for e in raw_entries:
        aram_bases: set[str] = set()
        heb_bases: set[str] = set()
        for sc in e.get("StrongCodes") or []:
            if not sc:
                continue
            if sc[0] in ("H", "A", "G"):
                s_norm = pref + sc[1:]
            elif sc[0].isdigit():
                s_norm = pref + sc
            else:
                s_norm = sc
            cl = C.classic(s_norm)
            if not cl:
                continue
            if pref == "H" and sc[0] == "A":
                aram_bases.add(cl)
            else:
                heb_bases.add(cl)
        ebases = aram_bases | heb_bases

        for bf in e.get("BaseForms") or []:
            for m in bf.get("LEXMeanings") or []:
                senses = [s for s in (m.get("LEXSenses") or []) if s.get("LanguageCode") == "en"]
                if not senses:
                    continue
                m_doms: list[str] = []
                for src_d in (m.get("LEXDomains") or []) + (m.get("LEXSubDomains") or []):
                    dn = (src_d.get("Domain") or "").strip()
                    if dn and dn not in m_doms:
                        m_doms.append(dn)
                m_doms_ru = [DOMAIN_EN_TO_RU.get(d, d) for d in m_doms]

                m_defs: list[str] = []
                m_glosses: list[str] = []
                for s in senses:
                    d = s.get("DefinitionShort") or s.get("DefinitionLong") or ""
                    gls = [
                        g.strip()
                        for g in (s.get("Glosses") or [])
                        if g and g.strip() and not g.strip().startswith("[")
                    ]
                    for g in gls:
                        if g not in m_glosses:
                            m_glosses.append(g)
                    gl_str = "; ".join(gls)
                    if d or gl_str:
                        body = (d + (" — " + gl_str if gl_str else "")).strip(" —")
                        pref_d = ("[%s] " % "; ".join(m_doms)) if m_doms else ""
                        dfull = pref_d + body
                        if dfull not in m_defs:
                            m_defs.append(dfull)
                if not m_defs:
                    continue

                # Заглушечные определения ("NO DATA YET" и т.п.) не привязываем
                # автоматически: текст-заполнитель не должен попадать в lex_def.
                # Исключение — ручной вердикт из ubs-bind-overrides.json:
                # он замещает все автоматические стражи, а фрагменты заглушки
                # вырезаются из def при записи.
                ph_override = ""
                if "NO DATA" in " ".join(m_defs).upper():
                    ph_override = (overrides or {}).get(m.get("LEXID") or "")
                    if not ph_override:
                        stats["unbound"] += 1
                        stats["placeholder"] += 1
                        unbound_examples.append(
                            (e.get("Lemma", ""), list(e.get("StrongCodes") or []),
                             m_glosses[:3], m.get("LEXID", ""), "placeholder",
                             m_defs[:2], len(m.get("LEXReferences") or []), [])
                        )
                        continue

                # Глоссы-заглушки вида "[Glosses - en]" не несут сигнала для стражей.
                m_gtoks = gloss_tokens(
                    " ".join(g for g in m_glosses if not g.strip().startswith("["))
                )
                refs = m.get("LEXReferences") or []

                unamb: collections.Counter[str] = collections.Counter()
                unamb_vset: dict[str, set[tuple[int, int, int]]] = collections.defaultdict(set)
                ambig_verses: list[tuple[tuple[int, int, int], set[str]]] = []
                eng_refs_by_ds: dict[str, set[tuple[int, int, int]]] = collections.defaultdict(set)
                all_eng_refs: set[tuple[int, int, int]] = set()

                for r in refs:
                    mr = re.match(r"^(\d{3})(\d{3})(\d{3})", r)
                    if not mr:
                        continue
                    bnum, ch, v = int(mr.group(1)), int(mr.group(2)), int(mr.group(3))
                    bcv = (bnum, ch, v)
                    ebcvs = mas2eng.get(bcv, {bcv}) if mas2eng is not None else {bcv}
                    all_eng_refs |= ebcvs
                    sv = {
                        ds
                        for ds in v_tokens.get(bcv, ())
                        if base_of(ds) in ebases or (C.classic(ds) or "") in ebases
                    }
                    if len(sv) == 1:
                        ds0 = next(iter(sv))
                        unamb[ds0] += 1
                        unamb_vset[ds0].add(bcv)
                        eng_refs_by_ds[ds0] |= ebcvs
                    elif len(sv) > 1:
                        ambig_verses.append((bcv, sv))

                winners: set[str] = set()
                bind_kind = ""

                if unamb:
                    bind_kind = "verse_hit"
                    aram_u = {d: c for d, c in unamb.items() if base_of(d) in aram_bases}
                    heb_u = {d: c for d, c in unamb.items() if base_of(d) not in aram_bases}
                    for grp in (aram_u, heb_u):
                        if not grp:
                            continue
                        lang_tot = sum(grp.values())
                        base_votes: collections.Counter[str] = collections.Counter()
                        for d, c in grp.items():
                            base_votes[base_of(d)] += c
                        grp_winners: set[str] = set()
                        for d, c in grp.items():
                            b = base_of(d)
                            dtoks = gloss_tokens(k_gloss(d))
                            cond_a = len(grp) == 1
                            cond_b = bool(dtoks & m_gtoks)
                            cond_c = c >= 0.15 * lang_tot
                            cond_d = (base_votes[b] >= 0.15 * lang_tot) and (
                                c >= 2 or len(unamb_vset[d]) >= 0.50 * max(1, ds_total.get(d, 1))
                            )
                            if cond_a or cond_b or cond_c or cond_d:
                                grp_winners.add(d)
                        if not grp_winners:
                            best_d = max(grp, key=lambda d: (grp[d], d))
                            grp_winners.add(best_d)
                        winners |= grp_winners

                    for bcv, sv in ambig_verses:
                        ebcvs = mas2eng.get(bcv, {bcv}) if mas2eng is not None else {bcv}
                        hit_w = sv & winners
                        if hit_w:
                            for d in hit_w:
                                eng_refs_by_ds[d] |= ebcvs
                        else:
                            best_d = max(
                                sv,
                                key=lambda d: (len(gloss_tokens(k_gloss(d)) & m_gtoks), unamb[d], d),
                            )
                            winners.add(best_d)
                            eng_refs_by_ds[best_d] |= ebcvs
                elif ambig_verses:
                    bind_kind = "ambig_only"
                    cand_all = set().union(*(sv for _, sv in ambig_verses))
                    matched_g = {d for d in cand_all if gloss_tokens(k_gloss(d)) & m_gtoks}
                    if matched_g:
                        winners = matched_g
                    elif len({base_of(d) for d in cand_all}) == 1:
                        winners = cand_all
                    else:
                        best_d = sorted(cand_all)[0]
                        winners = {best_d}
                    for bcv, sv in ambig_verses:
                        ebcvs = mas2eng.get(bcv, {bcv}) if mas2eng is not None else {bcv}
                        for d in sv & winners:
                            eng_refs_by_ds[d] |= ebcvs
                else:
                    # Правило 3 (fallback_no_verse_hit)
                    for grp_bases in (aram_bases, heb_bases):
                        if not grp_bases:
                            continue
                        grp_keys = [k for b in grp_bases for k in kids_of.get(b, [])]
                        if not grp_keys:
                            continue
                        matched_g = [k for k in grp_keys if gloss_tokens(k_gloss(k)) & m_gtoks]
                        if matched_g:
                            winners.update(matched_g)
                            bind_kind = "fallback"
                        elif len(grp_bases) == 1:
                            b0 = next(iter(grp_bases))
                            ks = kids_of.get(b0, [])
                            if len(ks) == 1:
                                winners.add(ks[0])
                                bind_kind = "fallback"
                            elif ks:
                                head_k = next((k for k in ks if k.endswith("G") or k.endswith("A")), ks[0])
                                winners.add(head_k)
                                bind_kind = "fallback"

                if not winners:
                    unb_reason = ""
                    unb_cands: list[str] = []
                    if ebases:
                        # code_only: UBS приписывает значение этим кодам, но нет
                        # стишковых свидетельств. Привязываем только если кандидат
                        # проходит леммный страж (та же лексема) и страж глосс;
                        # иначе значение уходит в code_ambiguous на ручной разбор.
                        head_keys: list[str] = []
                        for b in sorted(ebases):
                            ks = kids_of.get(b, [])
                            if not ks:
                                continue
                            head = next(
                                (k for k in ks
                                 if re.fullmatch(r"[HG]\d{4,5}", k) and C.classic(k) == b),
                                None,
                            )
                            head_keys.append(head or ks[0])
                        if not head_keys:
                            unb_reason = "codes_no_lex"
                        else:
                            en_lem = norm_lemma(e.get("Lemma", ""))
                            if en_lem:
                                pool = [
                                    k for k in head_keys
                                    if norm_lemma((lex_lemma or {}).get(k, "")) == en_lem
                                ]
                            else:
                                pool = head_keys
                            ok_c = [
                                k for k in pool
                                if not m_gtoks
                                or not gloss_tokens(k_gloss(k))
                                or gloss_tokens(k_gloss(k)) & m_gtoks
                            ]
                            if len(ok_c) == 1:
                                winners.add(ok_c[0])
                                bind_kind = "code"
                            else:
                                unb_reason = "code_ambiguous"
                                unb_cands = ok_c or pool or head_keys
                    else:
                        # StrongCodes пусты: привязка по лемме к lex.lemma
                        # (расширенные ключи G9xxx и пр.), со стражем глосс.
                        # При коллизии с композитными леммами приоритет у
                        # собственных ubs-ext ключей (отчеканенных ровно под
                        # эту лексему).
                        cand = [
                            k for k in (lemma2keys or {}).get(norm_lemma(e.get("Lemma", "")), [])
                            if k.startswith(pref)
                        ]
                        ok_c = [
                            k for k in cand
                            if not m_gtoks or not gloss_tokens(k_gloss(k))
                            or gloss_tokens(k_gloss(k)) & m_gtoks
                        ]
                        ext = [k for k in ok_c if (lex_source or {}).get(k) == "ubs-ext"]
                        if len(ext) == 1:
                            ok_c = ext
                        if len(ok_c) == 1:
                            winners.add(ok_c[0])
                            bind_kind = "lemma"
                        elif len(ok_c) > 1:
                            unb_reason = "lemma_ambig"
                            unb_cands = ok_c
                        elif cand:
                            unb_reason = "lemma_conflict"
                            unb_cands = cand
                        else:
                            # variant: «alternative form of {L:X}» — цель
                            # резолвится транзитивно; привязка только при
                            # единственном каноническом ключе.
                            vk = resolve_variant(
                                norm_lemma(e.get("Lemma", "")), {norm_lemma(e.get("Lemma", ""))}
                            )
                            if len(vk) == 1:
                                winners |= vk
                                bind_kind = "variant"
                            elif vk:
                                unb_reason = "variant_ambig"
                                unb_cands = sorted(vk)
                            else:
                                unb_reason = "out_of_lexicon"
                # Ручной аудит: lexid→ключ из ubs-bind-overrides.json
                # (проверено внешними источниками — см. sureforge-ledger).
                # Ручной вердикт для placeholder'а замещает любой авто-вывод.
                if ph_override:
                    winners = {ph_override}
                    bind_kind = "manual"
                elif not winners and (overrides or {}).get(m.get("LEXID") or ""):
                    winners.add(overrides[m["LEXID"]])
                    bind_kind = "manual"
                if not winners:
                    stats["unbound"] += 1
                    stats[unb_reason or "out_of_lexicon"] += 1
                    unbound_examples.append(
                        (e.get("Lemma", ""), list(e.get("StrongCodes") or []),
                         m_glosses[:3], m.get("LEXID", ""), unb_reason or "out_of_lexicon",
                         m_defs[:2], len(refs), unb_cands)
                    )
                    continue

                stats[bind_kind] += 1
                lexid = m.get("LEXID") or ""
                for ds in sorted(winners):
                    refs_list = sorted(eng_refs_by_ds.get(ds) or all_eng_refs)
                    bound_by_key[ds].append(
                        {
                            "lexid": lexid,
                            "doms_en": m_doms,
                            "doms_ru": m_doms_ru,
                            "glosses_en": [
                                g for g in m_glosses
                                if g.strip().upper() != "NO DATA YET"
                            ],
                            "defs_en": clean_no_data_defs(m_defs),
                            "refs_eng": [list(x) for x in refs_list],
                            "binding_kind": bind_kind,
                        }
                    )

    return bound_by_key, stats, unbound_examples


def clean_no_data_defs(defs: list[str]) -> list[str]:
    """Вырезает фрагменты-заглушки 'NO DATA YET' из def-строк.

    Нужна для ручных привязок записей-заглушек (placeholder): смысловой
    остаток сохраняется, полностью пустая строка опускается — в lex_def
    текст-заполнитель не попадает.
    """
    out = []
    for d in defs:
        d = re.sub(r"\s*—\s*NO DATA YET", "", d)
        d = re.sub(r"NO DATA YET\s*—\s*", "", d)
        d = re.sub(r"\bNO DATA YET\b", "", d)
        d = re.sub(r";?\s*possibly:\s*$", "", d)
        d = re.sub(r"\]\s+—\s+", "] ", d)
        d = re.sub(r"\s{2,}", " ", d).strip(" —;")
        if d and d.upper() != "NO DATA YET":
            out.append(d)
    return out


def norm_search(s: str) -> str:
    s = unicodedata.normalize("NFD", s)
    s = "".join(c for c in s if unicodedata.category(c) != "Mn")
    return s.lower().strip()


def rebuild_en_entries(en_db: sqlite3.Connection) -> int:
    """Пересобирает таблицу entries в strongs-step.sb без базовой утечки UBS (R2-03)."""
    core = C.read_json("lex-core.json")
    lmap = C.read_json("lex-map.json")
    alias = C.read_json("lex-alias.json")
    names = C.read_json("lex-name.json")

    SRC_TAG = {
        "ubs-sdbh": "UBS",
        "ubs-sdgnt": "UBS",
        "oshb-bdb": "BDB(OS)",
        "bdb-full": "BDB",
        "bdb-hebrew-aq": "BDB(Aq)",
        "bdb-aramaic": "BDB-Aram",
        "abbott-smith": "AS",
        "corpus-en": "Usage",
        "gloss-only": "",
    }
    keys = [
        r[0]
        for r in en_db.execute("SELECT key FROM lex").fetchall()
    ]
    keys.sort(key=lambda k: (k[0], int(re.sub(r"\D", "", k) or 0), k))
    doms = dict(en_db.execute("SELECT key, sense_domain FROM lex").fetchall())

    defs_by_key: dict[str, list[tuple[str, str]]] = collections.defaultdict(list)
    for k, dsrc, dtxt in en_db.execute("SELECT key, def_source, def FROM lex_def"):
        defs_by_key[k].append((dsrc, dtxt))

    rep = {}
    for k in keys:
        m = lmap.get(k) or lmap.get(alias.get(k, ""), {})
        lem = (m.get("lemma", "") or core.get(k, {}).get("top_form", "")).lstrip("/")
        b = m.get("base") or C.classic(k)
        if lem and b:
            if b not in rep or (k.endswith("G") and not rep[b][1]):
                rep[b] = (lem, k.endswith("G"))

    en_db.execute("DELETE FROM entries")
    entry_keys = list(keys) + sorted(set(defs_by_key) - set(keys))
    rows_out = []
    for ord_, k in enumerate(entry_keys):
        m = lmap.get(k) or lmap.get(alias.get(k, ""), {})
        c = core.get(k, {})
        nm = names.get(k, {})
        lemma = (m.get("lemma", "") or c.get("top_form", "")).lstrip("/")
        headword = lemma or (rep.get(k, ("",))[0]) or k
        if not headword:
            headword = k
        parts = ["%s  %s" % (k, m.get("pos", ""))]
        if m.get("xlit"):
            parts.append(m["xlit"])
        gloss = m.get("gloss", "") or (c.get("glosses") or [""])[0]
        if gloss:
            parts.append(gloss)
        if m.get("rel"):
            parts.append("(%s %s)" % (m["rel"], "; ".join(m.get("related", []))))
        if nm:
            parts.append("%s: %s — %s" % (nm["cat"].title(), nm["name"], nm["desc"]))
        if doms.get(k):
            parts.append("domains: " + doms[k])
        text = [headword + "  " + " · ".join(p for p in parts if p)]
        for dsrc, dtxt in defs_by_key.get(k, []):
            tag = SRC_TAG.get(dsrc, dsrc)
            text.append("[%s] %s" % (tag, dtxt) if tag else dtxt)
        if not defs_by_key.get(k) and gloss:
            text.append(gloss)
        rows_out.append((ord_, headword, norm_search(headword + " " + k), "\n".join(text)))

    en_db.executemany("INSERT INTO entries VALUES(?,?,?,?)", rows_out)
    return len(rows_out)


def main() -> None:
    lmap = C.read_json("lex-map.json")
    core = C.read_json("lex-core.json")
    all_keys = sorted(set(core) | set(lmap))

    mas2eng, v_mas, v_nt, ds_total = load_orig_indices()

    lemma2keys: dict[str, list[str]] = collections.defaultdict(list)
    lex_lemma: dict[str, str] = {}
    lex_source: dict[str, str] = {}
    en_lex = sqlite3.connect(EN_SB)
    for k, l, s_ in en_lex.execute("SELECT key, lemma, source FROM lex"):
        lex_lemma[k] = l or ""
        lex_source[k] = s_ or ""
        # lex.lemma бывает составным ('Ἰσκαριώτης, Ἰσκαριώθ') — индексируем
        # каждую часть, иначе члены списка невидимы для леммного поиска.
        for part in re.split(r"[,;]", l or ""):
            nl = norm_lemma(part)
            if nl:
                lemma2keys[nl].append(k)
    # Собственные ключи ubs-ext живут только в lex (не в lex-core/lex-map),
    # но их привязанные значения тоже надо записывать в lex_def.
    all_keys = sorted(set(all_keys) | set(lex_source))
    en_lex.close()

    raw_h = json.loads(UBSH_PATH.read_text(encoding="utf-8"))
    raw_g = json.loads(UBSG_PATH.read_text(encoding="utf-8"))

    ov_path = C.WORK / "ubs-bind-overrides.json"
    overrides: dict[str, str] = {}
    if ov_path.exists():
        overrides = {
            k: v for k, v in json.loads(ov_path.read_text(encoding="utf-8")).items()
            if not k.startswith("_")
        }

    bound_h, stats_h, unb_h = bind_ubs_corpus(
        raw_h, "H", v_mas, mas2eng, ds_total, all_keys, lmap, core, lemma2keys, lex_lemma, lex_source,
        overrides)
    bound_g, stats_g, unb_g = bind_ubs_corpus(
        raw_g, "G", v_nt, None, ds_total, all_keys, lmap, core, lemma2keys, lex_lemma, lex_source,
        overrides)

    all_bound: dict[str, list[dict]] = {}
    for k, v in bound_h.items():
        all_bound[k] = v
    for k, v in bound_g.items():
        all_bound[k] = v

    BOUND_JSON.write_text(json.dumps(all_bound, ensure_ascii=False, indent=1), encoding="utf-8")

    # 1. Обновляем strongs-step.sb (EN)
    # lemma-связка эмпирически надёжнее code-фолбэка (см. sureforge-ledger);
    # variant — «alternative form of X», резолвленная к каноническому ключу.
    KIND_CONF = {"verse_hit": 10, "ambig_only": 8, "fallback": 7, "lemma": 6, "code": 5,
                 "manual": 6, "variant": 4}

    en_db = sqlite3.connect(EN_SB)
    en_db.execute("DELETE FROM lex_def WHERE def_source IN ('ubs-sdbh', 'ubs-sdgnt')")
    en_ubs_rows = []
    en_dom_updates = []
    for k in all_keys:
        senses = all_bound.get(k, [])
        if not senses:
            continue
        src = "ubs-sdbh" if k.startswith("H") else "ubs-sdgnt"
        seen_defs: list[str] = []
        def_conf: dict[str, int] = {}
        seen_doms: list[str] = []
        for s in senses:
            sc = KIND_CONF.get(s.get("binding_kind", ""), 7)
            for d in s["defs_en"]:
                if d not in seen_defs:
                    seen_defs.append(d)
                def_conf[d] = min(def_conf.get(d, 10), sc)
            for dm in s["doms_en"]:
                if dm not in seen_doms:
                    seen_doms.append(dm)
        for d in seen_defs:
            en_ubs_rows.append((k, "en", d, src, "CC BY-SA 4.0", def_conf.get(d, 7), "", ""))
        if seen_doms:
            en_dom_updates.append(("; ".join(seen_doms), k))

    en_db.executemany("INSERT INTO lex_def VALUES(?,?,?,?,?,?,?,?)", en_ubs_rows)
    en_db.executemany("UPDATE lex SET sense_domain=? WHERE key=?", en_dom_updates)
    n_en_entries = rebuild_en_entries(en_db)
    en_db.commit()
    en_db.close()

    # 1b. Синхронизируем lex-def.json и lex-domain.json на диске
    if (C.WORK / "lex-def.json").exists():
        ldef = C.read_json("lex-def.json")
        for k in list(ldef.keys()):
            ldef[k] = [r for r in ldef[k] if r.get("def_source") not in ("ubs-sdbh", "ubs-sdgnt")]
            if not ldef[k]:
                del ldef[k]
        for k, lang, d, src, lic, conf, fl, rev in en_ubs_rows:
            ldef.setdefault(k, []).append(
                {"lang": lang, "def": d, "def_source": src, "def_license": lic, "conf": conf, "flags": fl}
            )
        C.write_json("lex-def.json", ldef)
    if (C.WORK / "lex-domain.json").exists():
        ldom = C.read_json("lex-domain.json")
        for dom_str, k in en_dom_updates:
            ldom[k] = dom_str
        C.write_json("lex-domain.json", ldom)

    # 2. Обновляем strongs-step-ru.sb (RU)
    if RU_SB.exists():
        ru_db = sqlite3.connect(RU_SB)
        ru_db.execute("DELETE FROM lex_def WHERE def_source IN ('ubs-sdbh', 'ubs-sdgnt')")
        ru_ubs_rows = []
        ru_dom_updates = []
        for k in all_keys:
            senses = all_bound.get(k, [])
            if not senses:
                continue
            src = "ubs-sdbh" if k.startswith("H") else "ubs-sdgnt"
            seen_defs_ru: list[str] = []
            def_conf_ru: dict[str, int] = {}
            seen_doms_ru: list[str] = []
            for s in senses:
                sc = KIND_CONF.get(s.get("binding_kind", ""), 7)
                for d in s["defs_en"]:
                    d_ru = d
                    if d.startswith("[") and "]" in d:
                        ebr = d.index("]")
                        hdr_ru = translate_domain_hdr(d[1:ebr])
                        if hdr_ru:
                            d_ru = f"[{hdr_ru}]{d[ebr + 1:]}"
                    if d_ru not in seen_defs_ru:
                        seen_defs_ru.append(d_ru)
                    def_conf_ru[d_ru] = min(def_conf_ru.get(d_ru, 10), sc)
                for dm in s["doms_ru"]:
                    if dm and dm not in seen_doms_ru:
                        seen_doms_ru.append(dm)
            for d_ru in seen_defs_ru:
                ru_ubs_rows.append((k, "en", d_ru, src, "CC BY-SA 4.0", def_conf_ru.get(d_ru, 7), "", ""))
            if seen_doms_ru:
                ru_dom_updates.append(("; ".join(seen_doms_ru), k))

        ru_db.executemany("INSERT INTO lex_def VALUES(?,?,?,?,?,?,?,?)", ru_ubs_rows)
        ru_db.executemany("UPDATE lex SET sense_domain=? WHERE key=?", ru_dom_updates)
        ru_db.commit()
        ru_db.close()

    lex_key_set = set(all_keys)
    bound_nonlex = {k: v for k, v in all_bound.items() if k not in lex_key_set}

    rep_lines = [
        "# Отчёт о точной привязке значений UBS к dStrong (`ubs_bind.py`)",
        "",
        f"- **SDBH (иврит/арамейский):** `verse_hit={stats_h['verse_hit']}`, `ambig_only={stats_h['ambig_only']}`, `fallback={stats_h['fallback']}`, `code={stats_h['code']}`, `lemma={stats_h['lemma']}`, `variant={stats_h['variant']}`, `manual={stats_h['manual']}`, `unbound={stats_h['unbound']}` ({', '.join(f'{r}={n}' for r, n in sorted(collections.Counter(u[4] for u in unb_h).items()))}), ключей с привязкой={len(bound_h)}",
        f"- **SDGNT (греческий НЗ):** `verse_hit={stats_g['verse_hit']}`, `ambig_only={stats_g['ambig_only']}`, `fallback={stats_g['fallback']}`, `code={stats_g['code']}`, `lemma={stats_g['lemma']}`, `variant={stats_g['variant']}`, `manual={stats_g['manual']}`, `unbound={stats_g['unbound']}` ({', '.join(f'{r}={n}' for r, n in sorted(collections.Counter(u[4] for u in unb_g).items()))}), ключей с привязкой={len(bound_g)}",
        f"- **Строк `ubs-sdbh`/`ubs-sdgnt` в `lex_def` (под `lex.key`):** {len(en_ubs_rows)}",
        f"- **Пересобрано `entries` в `strongs-step.sb`:** {n_en_entries}",
        f"- **Привязано к ключам вне `lex` (пропущено при вставке):** {sum(len(v) for v in bound_nonlex.values())} значений на {len(bound_nonlex)} ключах",
        "",
        "## Непривязанные значения (`unbound`, не записаны под `base` во избежание утечки)",
        "",
    ]
    unbound_dump = [
        {"lang": lang, "lemma": lem, "strongs": scs, "glosses": gls,
         "lexid": lid, "reason": reason, "defs": dfs, "n_refs": nrefs,
         "candidates": cands}
        for lang, items in (("H", unb_h), ("G", unb_g))
        for lem, scs, gls, lid, reason, dfs, nrefs, cands in items
    ]
    (C.WORK / "ubs-unbound.json").write_text(
        json.dumps(unbound_dump, ensure_ascii=False, indent=1), encoding="utf-8")
    reason_counts = collections.Counter(u["reason"] for u in unbound_dump)
    rep_lines.append(
        "- **Причины unbound:** "
        + ", ".join(f"`{r}`={n}" for r, n in sorted(reason_counts.items()))
    )
    rep_lines.append("")
    for lem, scs, gls, lid, reason, dfs, nrefs, cands in (unb_h + unb_g):
        rep_lines.append(f"- `{lem}` (`{scs}`, {reason}): `{gls}`")
    if bound_nonlex:
        rep_lines += [
            "",
            "## Привязки к ключам вне `lex` (строки не вставлены — для аудита)",
            "",
        ]
        for k in sorted(bound_nonlex):
            gls = sorted({g for s in bound_nonlex[k] for g in s.get("glosses_en", [])})
            rep_lines.append(f"- `{k}`: {len(bound_nonlex[k])} значений — `{gls[:5]}`")
    REPORT_MD.write_text("\n".join(rep_lines) + "\n", encoding="utf-8")
    print(
        f"ubs_bind: H_keys={len(bound_h)} G_keys={len(bound_g)} ubs_rows={len(en_ubs_rows)} "
        f"en_entries={n_en_entries} unbound={stats_h['unbound'] + stats_g['unbound']} "
        f"code={stats_h['code'] + stats_g['code']} lemma={stats_h['lemma'] + stats_g['lemma']} "
        f"variant={stats_h['variant'] + stats_g['variant']} "
        f"manual={stats_h['manual'] + stats_g['manual']} "
        f"unbound_reasons={dict(collections.Counter(u[4] for u in (unb_h + unb_g)))}"
    )


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main()
