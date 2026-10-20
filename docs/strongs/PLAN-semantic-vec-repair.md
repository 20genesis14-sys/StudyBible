# Plan: `semantic-vec` repair — v0.2 (consolidated)

Status: **direction approved by owner 2026-10-20; implementation on explicit
command only.** Supersedes steps 1–7 of `PLAN-future-modules.md` for the
semantic-vec part. Related: ADR 0032, OQ 59, `report-semantic-vec.md`.

## Why this plan exists

v0.1 gate: recall@50 = **0.394** (target 0.6) on Nave; Torrey 0.105.
Live verification of the built module found four defects that make the
measured baseline untrustworthy:

| # | Defect | Measured impact |
|---|---|---|
| 1 | `vec_term`/`vec_tmpl` written 0-based, all other tables 1-based → runtime reads the **neighbour's** vector (`aaron` → `Abaddon`) | pure semantic recall 0.049 with bug vs **0.268** with `vid-1` (5.4×) |
| 2 | early `return Ok(vec![])` when no term matched → FTS never runs | **262 of 1 498 topics (17.5 %)** scored 0.000 |
| 3 | corpus indexed in `rsc` (Synodal) coordinates but declared `eng` | **2 811 verses (9.0 %)** — whole Psalter — misaligned vs gold |
| 4 | verse encoded as `"passage: en + ru"` truncated at 96 tokens | RU half cut in long verses; cross-lingual blur |

Consequence: "semantic adds only 3.1 % on dark verses" and "fusion ≈ lexical"
are artifacts of defects 1–3. **First restore a truthful baseline, then build
new channels, then measure honestly.** No new encoder is needed before that.

## Principles

- Foundation first: no new channels on a broken runtime.
- Everything is a build-time artifact; runtime = SQL + arithmetic, no model,
  no network.
- Thresholds and splits frozen before any tuning; tune on 70 %, gate on 30 %.
- Nave/Torrey titles never enter the vocabulary (no exam memorisation).
- Every step has a mechanical acceptance check against source counts.

---

## Step 0 — Foundation (est. ~1 day incl. rebuilds)

### 0.1 Unify `vid` numbering (1-based everywhere)

- **Problem:** module tables disagree on indexing; runtime reads wrong rows.
- **Do:** in `step03_build_module.py` write `vec_term` and `vec_tmpl` with
  `vid = i + 1` (same as `term_norm`/`sif_w`/`post_sem`/`expand_sem`/
  `tmpl_match`). No re-encoding needed — only the module build step reruns.
- **Check:** `term_norm('aaron') → vid → vec_term[vid].term == 'Aaron'` for a
  10-term sample; pure-semantic recall rises from ~0.05 to ~0.27.

### 0.2 Index the corpus in `eng` versification

- **Problem:** corpus built over `russyn` (rsc) rows; 2 811 verses shifted vs
  `eng` (gold, `step-orig-idx`, `knowledge.sb` all use `eng`).
- **Do:** iterate the **engbsb** verse list (31 102 verses); for each eng verse
  find its rsc counterpart by **majority vote over `russyn-strongs` word
  links** (not chapter/verse offset arithmetic); attach the Synodal text;
  unpaired verses (≈116) keep eng-only with their own coordinates. Psalm
  superscriptions are the control case (BSB `Ps.51.1–2` ↔ Synodal `Ps.50.1–2`).
- **Check:** `Ps.51.1` BSB pairs with `Ps.50.3` Synodal text; 20 spot verses
  across Psalms/Joel/Malachi; pair count ≈ 31 072; gold mapping exact.

### 0.3 Always run the lexical channel (no OOV dead-end)

- **Problem:** `search_ranked` returns empty when no term matched; 17.5 % of
  topics got 0.000 despite FTS being able to answer.
- **Do:** in `api/semantic.rs` compute `query_vector` only as an optional
  signal; `fused_candidates` always runs the FTS channel; fusion tolerates
  missing channels (D/A absent → FTS-only ranking).
- **Check:** topic `ALIENS` returns non-empty; count of zero-result topics
  drops from 262 to ≈0.

### 0.4 Vocabulary enrichment + two-tier stem matching

- **Problem:** vocabulary = `lex.gloss` only; misses text words (`alien`,
  `arrest`, `adder`), UBS sense glosses; plural/forms fail (`aliens`↛`alien`).
- **Do:**
  1. add to the vocabulary: UBS sense glosses (`ubs-senses-bound.json`
     `glosses_en`), and words of `engbsb`/`russyn` text with freq ≥ 3;
  2. keep `term_norm` for exact matches; add a separate `term_stem` table
     (Snowball RU/EN stems) used **only as a fallback tier** — exact phrase →
     exact words → stem words → FTS prefix `w*` (FTS5 already supports it, zero
     module bytes);
  3. cap per tier (exact terms take priority over stem hits; MAX_TERMS stays).
- **Check:** `aliens` → `alien`; exact-miss topics (288) drop by ≈137 via
  prefixes + ≈29 via text vocabulary; report the remaining list.

### 0.5 Dual-language verse encoding (no concatenation, no truncation)

- **Problem:** `"passage: en ru"` truncated at 96 tokens cuts the Russian half
  of long verses and blurs the vector.
- **Do:** encode `passage: <en>` and `passage: <ru>` separately (max_len 128),
  L2-normalise each, sum and re-normalise → **one** vector per verse (same
  module size). Rebuild `verse_emb.npy` (≈50 min int8 on CPU).
- **Check:** long verses (e.g. Esth 8:9) keep RU contribution; RU queries
  retrieve RU-relevant verses; cosine sanity on 20 pairs.

---

## Step 1 — Card-catalogue channel (est. ~1 day)

Everything is folded into postings **at build time** — no new runtime logic
beyond one extra postings table.

### 1.1 Entities → verses

- Source A: `knowledge.sb.verse_mentions` (112 610 rows, `eng` coordinates).
- Source B: `entities.strongs` (e.g. `H0175`) → `step-orig-idx.idx_post`
  `field='strong'` → token rows → verses.
- Source C: `step-orig-idx.idx_post` `field='eid'` (4 360 entities have
  original-language mentions) — direct mention rows.
- Weight: mentions 1.0; strong-derived 0.7; de-duplicate; cap per term.

### 1.2 UBS domains → verses

- Domain (≈1 100) → lexicon keys carrying the domain → their strong codes →
  verses via `idx_post` `field='strong'`.
- Weight = inverse frequency of the key (rare keys are more topical), cap
  top-N per domain (e.g. 400) to avoid flooding.

### 1.3 Gloss terms → verses

- Term (gloss) → keys whose gloss matches → verses (same weighting as 1.2).
  This is the "concept card" for topics without an entity.

### 1.4 One-step xref propagation

- For verses scoring high in a topic, add a decayed bonus (0.3–0.5) to their
  top cross-references (project `xrefs` consensus). One hop only.

### 1.5 Packaging and runtime

- New table `post_topic(term_vid, n, blob)` (Δverse varint + int8 weight),
  est. 1.5–2 MB; merge into fusion as a third postings channel
  (RRF-style weights, calibrated in Step 3).
- **Check:** `AARON` covers its Nave card; `STEAL` returns theft verses;
  dark-verse coverage measured before/after (target ≥ 20 %).

---

## Step 2 — Term enrichment (est. ~2 h)

- **Problem:** terms are encoded as bare words ("Aaron"), a poor query.
- **Do:** build enriched term text:
  - entity terms → `name — short_description` (EN; 5 626 entities have
    one). The description text is a build-time **input only** — what
    ships is a non-invertible 256-dim int8 vector; no description text
    enters the artifact (owner decision 2026-10-20: licensed data may
    be read/oriented on at build time; it is not copied into the
    module);
  - RU terms → `name — gloss (domain)` (RU descriptions do not exist yet —
    OQ 45/OQ 60 — so RU enrichment is limited honestly);
  - gloss/domain terms → `gloss (domain)`; phrases unchanged.
  Re-encode 40 585 terms with `query:` (≈10 min int8).
- **Check:** `Aaron` query similarity to Aaron verses rises; Torrey abstract
  topics improve vs Step 0 baseline.

---

## Step 3 — Honest measurement (est. ~0.5 day)

- **Freeze before running:** Nave 1 498 topics (5 ≤ |gold| ≤ 50), Torrey 423,
  split 70 % tuning / 30 % holdout, dark subsets, fusion weights range.
- **Metrics:** recall@50 (both golds), dark coverage (A1/A2), fusion vs
  lexical (A3), precision@10 / nDCG@10 (product view), latency, module size.
- **Report:** `report-semantic-vec-repair.md` with per-channel ablations
  (lexical only / +D / +A / +topic / +xref).
- **Decision gate:** fused ≥ 0.55 and dark ≥ 20 % → proceed to Step 4;
  otherwise diagnose by channel and use fallback levers.

---

## Step 4 — Paraphrase bank and gate B (est. ~0.5 day)

- Author **150–200** queries (RU + EN): templates + user-dictated + LLM
  paraphrases; show the list to the owner **before freezing**.
- Freeze together with thresholds: hit@10 ≥ 70 %, MRR ≥ 0.25, dark share of
  found gold ≥ 50 %.
- Only after this gate: decide on encoder swap and/or LLM tagging.

---

## Fallback levers (only if Step 3 falls short)

- **Second encoder** (`bge-m3`, optional `gte-multilingual-base`) — ensemble
  in postings (ranks merged at build time, one rerank encoder) to keep the
  size budget.
- **LLM topical tagging** (build-time only): label verses against domain /
  entity / concept topics; the only real tool for archaic conceptual topics
  (`ANTEDILUVIANS`, `AVARICE`, `APOTHECARY`).
- **PRF** (pseudo-relevance feedback, second hop) and **query routing**
  (single capitalised word → catalogue channel weight).

## Acceptance criteria (global)

- Module `.sbz` ≤ ~30 MB; search < 100 ms on a weak phone; no model/network
  at runtime; deterministic reruns (±1 pp).
- Zero-result topics ≈ 0; no term resolves to a foreign vector (0.1 check);
  gold coordinates exact (0.2 check).
- Licence: `license: CC BY 4.0 / MIT (encoder)` — the artifact contains
  only vectors, factual fields (names, `entities.strongs`,
  `verse_mentions` — facts; sources ACAI 66 681 + STEPBible 45 929) and
  postings from `step-orig-idx` (CC BY 4.0) / `xrefs-consensus` (CC-BY).
  Licensed source text (`short_description` etc.) may be READ at build
  time as enrichment input — nothing of it ships (owner decision
  2026-10-20).
- Reports committed with ablations; thresholds frozen before tuning.

## Risks

- Entity homonyms and domain noise can add false positives — mitigated by
  inverse-frequency weights, caps and per-channel ablations.
- Psalm superscriptions remain the hardest pairing case — controlled
  explicitly in 0.2.
- RU term enrichment is limited until Russian descriptions exist (OQ 45).
- Calibration on 70 % split can overfit — keep ≤ 8 weights, report features.

## Files touched (expected)

- `tools/strongs/semantic/step01_corpus.py` (eng indexing, vocabulary)
- `tools/strongs/semantic/step02_fast.py` (dual-language encoding, enriched
  terms)
- `tools/strongs/semantic/step03_build_module.py` (vid, stems, `post_topic`)
- `apps/studybible-flutter/rust/src/api/semantic.rs` (OOV fallback, stem tier,
  topic channel, fusion)
- `work/strongs/semantic/report-semantic-vec-repair.md`
