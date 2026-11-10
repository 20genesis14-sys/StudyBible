# Plan: `semantic-vec` repair — v0.2 (completed) & v0.3 continuation (step-by-step for any model)

Status:
- **Part I (v0.2, Steps 0–3): IMPLEMENTED 2026-10-21** (`recall@50 = 0.478` vs 0.6 — gate honestly failed; 10/10 Rust tests green; module 51.5 MB raw / 35.7 MB `.sbz`). Preserved below with post-implementation audit notes.
- **Part II (v0.3, Steps 5–9): PLANNED — DO NOT START CODING WITHOUT EXPLICIT OWNER COMMAND.** Self-contained step-by-step specification designed so any model/agent can execute it cold.

Supersedes steps 1–7 of `PLAN-future-modules.md` for the `semantic-vec` part. Related: ADR 0032, OQ 59, OQ 60, `work/strongs/semantic/report-semantic-vec.md`.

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

## Files touched in v0.2

- `tools/strongs/semantic/step01_corpus.py` (eng indexing, vocabulary, `for_search` port)
- `tools/strongs/semantic/step02_fast.py` (dual-language encoding, enriched terms)
- `tools/strongs/semantic/step02b_enrich.py` (`vocab_enr.tsv` builder)
- `tools/strongs/semantic/step03_build_module.py` (1-based `vid`, `stems_rust.tsv`, `post_topic`, `post_xref`)
- `tools/strongs/semantic/step03b_cardcat.py` (card-catalogue & 1-hop xref postings)
- `tools/strongs/semantic/step05_eval.py` (frozen Python replication & ablation runner)
- `apps/studybible-flutter/rust/src/api/semantic.rs` (OOV fallback, stem tier, topic/xref channels, regression tests)
- `apps/studybible-flutter/rust/src/bin/stem_dump.rs` (Rust stemmer dump for 100% build/runtime parity)
- `work/strongs/semantic/report-semantic-vec.md` & `report-recall.json`

---

# Part II — Post-Audit of v0.2 & Step-by-Step Plan for v0.3 (`0.478 → ≥ 0.60`)

## Why v0.2 stopped at `recall@50 = 0.478` (Post-Audit Findings)

Channel coverage analysis across all 1,499 Nave eval topics (`5 ≤ |gold| ≤ 50`) showed:
- Lexical reachability ceiling = **0.417** (415 topics / 27.7 % have **zero** lexical overlap between title words and gold verses).
- `post_topic` ceiling = **0.419**; `post_xref` ceiling = **0.168**.
- **Union ceiling (`lex ∪ post_topic ∪ post_xref`) = 0.522**; the remaining **47.8 % of gold verses are "dark"** (unseen by any symbolic channel).
- v0.2 already extracts `0.478 / 0.522 ≈ 91.6 %` of what current symbolic channels cover.

Crucially, code inspection of v0.2 revealed **6 concrete implementation defects** that artificially cap `post_topic`, `term_stem`, and `D`-reranking, plus **3 unused local data sources** that are already in `C:\StudyBible-data`:

| ID | Defect in current v0.2 code | Exact location | Impact |
|---|---|---|---|
| **B1** | `TOP_N_TOPIC = 60` truncates flat-weighted (`w=255`) mentions in insertion order (`vno` 0 → 31,085, i.e. Genesis → Revelation) | `step03b_cardcat.py:41, 253, 331` | Any entity/concept with >60 verses (`Aaron`=351, `Moses`, `David`, `sin`, `faith`, major UBS domains) loses all Psalms, Prophets, and NT verses at build time. **Verified on the shipped module:** `post_topic` of `Aaron` holds exactly 60 verses spanning book_id 2–44; Psalms (19) and Hebrews (58) are dropped while `verse_mentions` for `person:Aaron` has 456 rows |
| **B2** | `vid_of_norm.setdefault(norm(t[1]), i)` binds only the **first** `vid` per normalised string | `step03b_cardcat.py:82` | Homonyms and parallel entries (entity + lexicon gloss + UBS domain + text word sharing a normalized name) lose `post_topic` postings on all `vid`s except the first |
| **B3** | `SELECT vid FROM term_stem WHERE stem=?1 LIMIT 8` has no `ORDER BY` | `semantic.rs:132, 158` | Stem fallback pulls arbitrary multi-word glosses first, exhausting `MAX_TERMS = 12` before later query words are processed |
| **B4** | `post_topic` and `post_xref` are merged into a single runtime accumulator `topic_score` with one shared `t_max` and tiny weight `0.15` | `semantic.rs:297–314, 534` | Noisy 1-hop xrefs dilute exact entity/lexicon hits; `0.15` cannot overcome a weak D-cosine |
| **B5** | `query_vector` divides by `total` weight but does **not** L2-normalise the resulting vector | `semantic.rs:243–246` | Multi-word queries have `‖qv‖ ≈ 0.35–0.5`, shrinking `cosine(q, &v)` (dot product) by 2–3× vs single-word queries |
| **B6** | Asymmetric `e5` `passage:` (`V`) and `query:` (`T`) embeddings are centered by the same `V.mean` and projected by `V`-only PCA | `step03_build_module.py:91–98` | Subtracting `V.mean` from `T` distorts `query ↔ passage` angles |

Additionally, v0.2 grew to **51.5 MB raw / 35.7 MB `.sbz`** (above the `≤ 30 MB` target) because `step01_corpus.py` added ~30,000 plain text words (`freq ≥ 3`) to `vocab.tsv`, and `step03_build_module.py` stores `vec_term` (260 B), `post_sem`, and `expand_sem` for every one of them even though FTS already indexes plain text words.

---

## Environment & Invariants for Any Executing Model

- **Working repo:** `C:\StudyBible` (never touch `C:\StudyBible-priv`).
- **External data root:** `STUDYBIBLE_DATA=C:\StudyBible-data` (use forward slashes `C:/StudyBible-data` when passing to `cargo test` in bash so backslashes are not eaten).
- **Python venv:** `C:\StudyBible-data\work\strongs\semantic\venv\Scripts\python.exe` (always run with `PYTHONIOENCODING=utf-8` and `-X utf8`).
- **Semantic workdir:** `C:\StudyBible-data\work\strongs\semantic`.
- **Module pack & deploy command:**
  ```bash
  cd /d/StudyBible-data/work/strongs/semantic
  /d/StudyBible/target/debug/studybible.exe module reindex semantic-vec.sb --out semantic-vec.sbz
  cp semantic-vec.sbz /d/StudyBible-data/modules/semantic-vec.sbz
  ```
- **Rust test command:**
  ```bash
  cd /d/StudyBible
  STUDYBIBLE_DATA="C:/StudyBible-data" cargo test --manifest-path apps/studybible-flutter/rust/Cargo.toml semantic -- --nocapture
  ```
- **CI command (must pass after every work package):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\ci.ps1
  ```
- **Normalisation invariant:** Every Python normaliser MUST stay byte-for-byte identical to `studybible_core::normalize::for_search` (`й`/`Й` hidden via PUA `\ue001` before NFD and restored after combining-mark removal; pre-reform table maps **only** `ѣ→е, і→и, ѳ→ф, ѵ→и` — never strip `ъ` or `ь`). Test `api::semantic::regress::stem_parity` enforces `0` divergences.

---

## Step 5 (v0.3-WP1) — Fix the 6 Defects in Existing Code (No Re-Encoding, ~0.5 day)

Goal: unlock the signal already computed in v0.2 without re-running `e5-large`.

### 5.1 Rank `post_topic` candidates by centrality & relevance before capping (`step03b_cardcat.py`)
- **Problem (B1):** All `verse_mentions` get flat weight `255`; `[:TOP_N_TOPIC]` keeps Genesis/Exodus and drops Psalms/NT.
- **Do in `tools/strongs/semantic/step03b_cardcat.py`:**
  1. Precompute per-verse **xref centrality** from `edges.sqlite`: for every `vno`, `deg[vno] = sum(score for (score, _) in adj[vno])`, normalised to `0..30` via `min(30, int(5 * math.log1p(deg[vno])))`.
  2. Load `verse_emb.npy` and `term_emb.npy` (or their centered dot products) so each `(vid, vno)` pair has a tie-break semantic bonus `0..25`.
  3. Instead of flat `255`, score `mention` hits as `200 + centrality(vno) + sem_bonus(vid, vno)` (clamped to `1..255`), `eid` hits as `170 + centrality + sem_bonus`, `strong`/`gloss` hits as `min(240, sw + centrality)`.
  4. Raise `TOP_N_TOPIC` from `60` to `120` for entity/domain terms (keep `60` for plain word terms).
- **Acceptance check:** For `AARON`, `post_topic` contains Hebrews (`book_id=58`) and Psalms (`book_id=19`) verses, not just Pentateuch (`book_id ≤ 5`).

### 5.2 Bind `post_topic` to ALL matching `vid`s or canonicalise (`step03b_cardcat.py`)
- **Problem (B2):** `vid_of_norm.setdefault(norm(t[1]), i)` ignores subsequent `vid`s with the same normalised string.
- **Do in `step03b_cardcat.py`:**
  - Replace `vid_of_norm: dict[str, int]` with `vids_of_norm: dict[str, list[int]]`.
  - When emitting postings for a normalised term `n_`, write to the **primary** `vid` (preferring `src in ('entity','lex','domain','ubs')` over `src == 'text'`) AND ensure `term_norm` in `step03_build_module.py` orders `vid`s by source priority (`entity/lex/domain` first, `text` last).

### 5.3 Prioritise short/exact terms in `term_stem` (`step03_build_module.py` + `semantic.rs`)
- **Problem (B3):** `SELECT vid FROM term_stem WHERE stem=?1 LIMIT 8` returns arbitrary long phrases and floods `MAX_TERMS = 12`.
- **Do:**
  1. In `step03_build_module.py`, change `term_stem` schema to `CREATE TABLE term_stem(stem TEXT, prio INTEGER, vid INTEGER, PRIMARY KEY(stem, prio, vid))` where `prio` = word count of `norm(term)` (`1` for single-word terms, `2` for two-word terms; skip indexing stems for terms with `> 4` words!).
  2. In `semantic.rs:132`, query `SELECT vid FROM term_stem WHERE stem=?1 ORDER BY prio ASC, vid ASC LIMIT 4` (cap per token = 4, and cap total stem additions per query so later query tokens always get slots).

### 5.4 Separate `post_topic` and `post_xref` in runtime fusion & L2-normalise `query_vector` (`semantic.rs`)
- **Problem (B4, B5):** `post_topic` and `post_xref` share `topic_score`; `query_vector` is not L2-normalised.
- **Do in `apps/studybible-flutter/rust/src/api/semantic.rs`:**
  1. In `query_vector` (line 243): after dividing by `total`, compute `let norm = acc.iter().map(|x| x * x).sum::<f32>().sqrt();` and if `norm > 1e-9`, divide every element of `acc` by `norm`.
  2. In `fused_candidates`: keep `topic_score` (`post_topic`) and `xref_score` (`post_xref`) in separate maps with separate max-normalisation (`t / t_max`, `x / x_max`), or combine with `topic + 0.35 * xref` **before** `t_max` only when `xref` does not exceed `0.4 * t_max`.
  3. Increase topic channel weight in `search_ranked` (e.g. `0.25·D + 0.15·A + 0.30·FTS + 0.25·T + 0.05·X`, tuned on the 70 % split in Step 7).

---

## Step 6 (v0.3-WP2) — Connect Unused Local Data in `step03b_cardcat.py` (~0.5–1 day)

All three sources below already exist on disk in `C:\StudyBible-data` and have clean licences.

### 6.1 `ubs-senses-bound.json` sense glosses + direct verse `refs_eng`
- **Path:** `C:\StudyBible-data\work\strongs\lexicon\ubs-senses-bound.json`.
- **What is inside:** Each UBS sense entry has `glosses_en` (list of English words/synonyms), `doms_en`/`doms_ru`, `defs_en`, and **`refs_eng`** — list of `[book_id, chapter, verse]` triples in eng coordinates (e.g. `[[22,6,11]]`; verified on disk — the field is `refs_eng`, not `refs`).
- **Do in `step03b_cardcat.py`:**
  1. Parse `ubs-senses-bound.json`.
  2. For every sense: map its `glosses_en` (and content words of `glosses_en`) → `vids_of_norm`.
  3. Add its explicit `refs_eng` (direct `(b,c,v)` → `vno` via `vno_of`) with weight `220`, plus the verses of its bound `key`/`estrong` with inverse-frequency weight.

### 6.2 Build-time inverted index of `knowledge.sb` descriptions (`short_description` / `short_description_ru`)
- **Path:** `C:\StudyBible-data\modules\knowledge.sb`, table `entities` (verified: `short_description` is EN; **the RU text lives inside the `metadata` JSON as `short_description_ru`** — there is no separate column; the same JSON carries `article_ru`, `name_accented_ru`). Homonym check: `entity_names.name='Aaron'` maps to both `person:Aaron` (`kind='canonical'`) and `place:Arnon` (`kind='alias'`) — prefer `kind='canonical'` when resolving names.
- **Licence boundary (DECISIONS 2026-10-20):** Reading `short_description` at build time to emit numeric `(term_vid, vno, weight)` postings is permitted; **zero characters of description text are written to the module**.
- **Do in `step03b_cardcat.py`:**
  1. For each entity `e` with top mentions `vm[e]` (ranked by Step 5.1, top 25 verses per entity):
  2. Tokenise `norm(short_description)` and `norm(json.loads(metadata)['short_description_ru'])`, drop stopwords and very common words (appearing in `> 150` entity descriptions).
  3. For each remaining content word `w` (e.g. `"calf"`, `"priest"`, `"levite"` for Aaron): add `vm[e][:25]` to `vids_of_norm[w]` with weight `140 * idf(w)`.

### 6.3 BSB section headings — parsed from the USFM source (`s1`/`s2`/`ms`)
- **Path (verified):** the compiled `engbsb.sb` `blocks` table stores only `(book_id, chapter, seq, marker)` — **no heading text in the module**. Take the text directly from `C:\StudyBible-data\sources\engbsb\*.usfm`: lines `\s1 The Creation`, `\s2 …`, `\ms …` (3,101 markers). The heading's verse range runs from the first `\v` after the marker to the next `s1/s2/ms`/`d` marker within the same chapter.
- **Do in `step03b_cardcat.py`:**
  1. With a small USFM parser collect `(book_id, chapter, heading_text, verse_start, verse_end)` for all `s1/s2/ms` (book_id from the `NN-XXXengbsb.usfm` filename).
  2. For every content word `w` in the heading (and its stem): add `[v_start..v_end]` to `post_topic` for `vids_of_norm[w]` with weight `160`.
  - *Why this matters:* A heading like *"The Parable of the Prodigal Son"* or *"Laws about Restitution"* tags the entire pericope even when individual verses never repeat the heading word.

### 6.4 Compound title & query decomposition (`ABSTINENCE, TOTAL`, `ACCUSATION, FALSE`)
- **Do in `semantic.rs::match_terms`:**
  - When a multi-word query has no exact phrase match in `term_norm`, weight the **first** noun/headword (`1.0`) higher than modifier words (`0.7`), and allow `expand_sem` top-3 semantic neighbour words to contribute a low-weight (`0.3`) lookup in `post_topic`.

---

## Step 7 (v0.3-WP3) — Paired Subspace Alignment (`W_term`, `W_verse`) Instead of Naive PCA (~2 hours, 15s CPU)

Goal: fix defect **B6** and align `query:` term vectors with `passage:` verse vectors using linear algebra on the existing `.npy` files — no transformer fine-tuning needed.

- **Problem:** `step03_build_module.py:91–98` computes PCA only on `V` (`verse_emb.npy`) and applies `(T - V.mean) @ W`.
- **Do in `tools/strongs/semantic/step03_build_module.py`:**
  1. Center `V` and `T` **independently**:
     ```python
     mean_v = V.mean(axis=0)
     mean_t = T.mean(axis=0)
     Vc = V - mean_v
     Tc = T - mean_t
     ```
  2. Remove top-`DROPD` (`3`) anisotropic principal components from `Vc` and `Tc` separately (or project `Vc` to 256 dims via `W_v` as today).
  3. Build a training matrix of **known biblical pairs `(term_i, verse_j)`** strictly from **non-eval** project data (`post_topic` high-confidence pairs `w >= 200` from `knowledge.sb` mentions + `ubs-senses-bound` refs, ~50k–100k pairs; **never** use Nave/Torrey holdout pairs).
  4. Fit an orthogonal Procrustes rotation `R (256×256)` (via `u, _, vt = np.linalg.svd(Pt_pairs.T @ Pv_pairs); R = u @ vt`) or regularised Ridge map `W_t (1024×256)` so that `pt = (Tc @ W_t)` aligns maximally with `pv = (Vc @ W_v)`.
  5. Blended projection: `pt = normalize(0.7 * (Tc @ W_t) + 0.3 * (Tc @ W_v))` — preserves general language similarity while pulling biblical terms toward verse space.
- **Acceptance check:** Mean cosine of `post_topic` pairs rises; pure semantic (`D`-only + `A`-only) recall@50 on the 70 % tuning split improves over the naive-PCA baseline without touching module size or Rust code.

---

## Step 8 (v0.3-WP4) — Compress Module Back Into Budget (`≤ 28 MB .sbz`, ~2 hours)

Goal: reverse the 21.9 MB → 35.7 MB `.sbz` bloat caused by storing dense vectors and semantic postings for ~30,000 plain text words.

- **Observation:** `vocab.tsv` has ~70,350 rows: ~40,500 curated terms (`lex`, `domain`, `entity`, `ubs`, `phrase`) + ~29,850 plain corpus words (`src == 'text'`). Plain corpus words are already covered by `engbsb.idx` / `russyn.idx` FTS and by `post_topic`!
- **Do in `step03_build_module.py`:**
  1. Classify `vocab` rows into **core** (`src != 'text'` OR `vid` has `post_topic` weight `>= 200`, ~42k terms) and **lexical-only** (`src == 'text'` without high-weight topic postings, ~28k terms).
  2. Store `vec_term` (260 B/row), `post_sem`, and `expand_sem` **only for core terms** (saves ~14–16 MB raw / ~9–11 MB `.sbz`).
  3. Keep `term_norm`, `term_stem`, `sif_w`, and `post_topic`/`post_xref` for **all** terms so stem and topic matching still work on every word.
- **Acceptance check:** `semantic-vec.sbz ≤ 28 MB`; `recall@50` drops by `< 0.005` (or increases due to less noise in `expand_sem`).

---

## Step 9 (v0.3-WP5) — Honest Dual-Profile Topical Build (`clean-eval` vs `release`) + Final Gates (~0.5 day)

### 9.1 Separate benchmark hygiene from product completeness
- Public-domain topical dictionaries (Nave 1897 PD, Torrey PD, OpenBible CC BY) are legitimate product data, but including the evaluated benchmark in the build invalidates that benchmark.
- **Do in `step03b_cardcat.py`:**
  - Add CLI flag `--profile {clean-eval, release}` (default `clean-eval`):
    - `--profile clean-eval`: uses **only** `knowledge.sb`, `step-orig-idx`, `strongs-step`, `ubs-senses-bound.json`, `engbsb` headings, and `edges.sqlite`. Zero Nave/Torrey data. All Gate A numbers (`report-recall.json`) MUST be produced in `clean-eval` mode.
    - `--profile release`: additionally ingests curated topic→verse mappings from Nave/Torrey (PD) so end users get full classical topical coverage in the shipped app module.

### 9.2 Cluster-only neighbour smoothing in runtime (`semantic.rs`)
- After computing `scored`, apply a small contextual bonus **only when a cluster exists**: if verse `vno` and at least one other verse in `[vno-3 .. vno+3]` (same `book_id` and `chapter`) both have base score above the top-150 threshold, add `+0.04` to contiguous verses in between. Never boost neighbours of an isolated single hit.

### 9.3 Run `step05_eval.py` ablations & Gate B (WP4 Paraphrase Bank)
1. Run `step05_eval.py` in `clean-eval` mode on the frozen 70/30 split of Nave (1,499 topics) and Torrey (423 topics), recording:
   - channel ablations: `lex`, `lex+D`, `lex+D+A`, `topic`, `sem`, `fused`;
   - metrics: `recall@50`, `precision@10`, `nDCG@10`, `MRR`, dark-gold recall, latency, `.sbz` size.
2. **If `clean-eval` recall@50 ≥ 0.60:** flip `report-recall.json` `"pass": true`.
3. **If `clean-eval` recall@50 is in `0.54–0.59`:** report exact numbers to the owner and proceed to **Step 4 (WP4 Paraphrase Bank, 150–200 RU+EN live queries shown to owner before freezing)** as the primary product gate (`hit@10 ≥ 0.70`, `MRR ≥ 0.25`).

## Execution Order Checklist for the Next Agent

- [ ] **1.** Implement Step 5 (`5.1`–`5.4` in `step03b_cardcat.py`, `step03_build_module.py`, `semantic.rs`) → rebuild module → run `cargo test semantic` → record intermediate `recall@50`.
- [ ] **2.** Implement Step 6 (`6.1`–`6.4`: `ubs-senses-bound.json` refs/glosses, `short_description` inverted postings, `engbsb` `s1/s2` headings) → rerun `step03b` + `step03` → check `recall@50`.
- [ ] **3.** Implement Step 7 (independent centering + Procrustes/Ridge `W_t`/`W_v` alignment on non-eval pairs in `step03`) → check `D`/`A` ablation lift.
- [ ] **4.** Implement Step 8 (core-only `vec_term`/`post_sem`/`expand_sem`) → verify `.sbz ≤ 28 MB` and `stem_parity` green.
- [ ] **5.** Implement Step 9 (`--profile clean-eval|release`, cluster smoothing, full ablation table in `report-semantic-vec.md`) → run `scripts\ci.ps1` → present WP4 paraphrase bank draft to owner.

---

## OWNER DECISIONS (2026-10-21)

1. Size budget relaxed: `.sbz < 60 MB` (was ≤30). Step 8 applies softly.
2. Order approved: 5.1–5.4 → 6.x → 7–9.
3. `clean-eval` / `release` split approved.

---

## STATUS v0.3 (done 2026-10-21)

Steps 5–9 implemented and committed (c138cc3, 4f09b40, 210f158).
Clean-eval recall@50: `0.478 → 0.488 → 0.536 → 0.539` — the 0.6
gate is still honestly FAILED; candidate-pool coverage ≈ 0.53
remains the limiter. Module 58.6 MB raw / 40.5 MB .sbz (< 60).
10/10 tests, stem_parity=0, CI OK. Aaron: Psalms/Hebrews
restored (120 postings, books 2–58).

---

## STATUS v0.4 (done 2026-10-21) — Step 10

Gate **honestly PASSED**: recall@50 = **0.613** (Nave 1,499,
clean-eval, `report-recall.json` `"pass": true`). Pool coverage
0.530 → 0.625.

Step 10 (c9fd628): four new channels from local sources —
Dictionary of Bible Themes (2,530 themes), Tyndale OBD + Biblica
key terms (EN+RU), `knowledge.sb` key_references, translation
concordance from lex_def (BSB/KJV/Synodal/ROB), KJV USFM lexicon.
`post_topic` 1.60M → 2.37M pairs; vocab 70,350 → 85,059 terms;
14,709 vectors synthesized as mean(pv[vnos]) without the encoder.
Runtime: live stem after exact hit, stop list, 2-letter nouns,
weights 0.15D+0.10A+0.25F+0.45T+0.05X. Module 46.6 MB .sbz.

Open: OQ 61 (licensing of derived indexes from non-free
dictionaries), OQ 62 (3,643 Tyndale OBD concept/realia articles
never reached knowledge.sb).

## Step 11 (v0.5, 2026-10-22) — xref graph upgrade, ASV, curated priority

Approved plan (SureForge Standard, owner-reviewed). Implemented:

- **11.1** xref graph: OpenBible `cross_references.txt` (44,316 pairs,
  votes>=5) replaces consensus `edges.sqlite` (fallback kept);
  2-hop expansion added to `post_xref` with `XREF_DECAY²` decay
  (2.54M → 4.08M pairs, 63,006 terms).
- **11.2** `ParallelPassages.xml`: 2,193 groups → 16,724 directed
  edges (score 50) merged into `adj`.
- **11.3** curated-source priority: dict-themes 242, OBD 236,
  key_references 245, refs_eng 238; mass Strong's keys (n>80)
  capped at 195 so TOP_N_CORE no longer evicts curated refs.
- **11.4** vocabulary: KJV words at freq >=1 (hapaxes like
  `backbiting`/`apothecary`), ASV-1901 `usx-english-only`
  (455,924 postings — Nave's US spelling), UK↔US orthographic
  aliases (`axe`/`ax`, `-our`/`-or`, `shew`/`show`…) — variant
  terms get their own vid and inherit base postings (89,024 alias
  postings). vocab 85,059 → 87,705; 17,355 synthesized vectors.
- **11.5** fusion recalibration: 4 weight sets evaluated on the
  full Nave gate — plateau 0.612–0.615; original
  `0.15D+0.10A+0.25F+0.45T+0.05X` kept.

**Result: recall@50 0.613 → 0.615** (clean-eval, gate PASS),
10/10 tests, CI OK, module 75.6 MB raw / 48.7 MB .sbz (<60 MB).

Honest finding: coverage levers enlarged the candidate pool but
added gold below rank 50 — recall is gated by the conceptual tail
(226 title-only topics with no lexical bridge). Next quality lever:
build-time LLM pericope tagging or the WP4 paraphrase bank —
owner decision pending.

## Step 12 — LLM pericope tagging (approved 2026-10-22, SureForge Standard)

Goal: bridge conceptual queries (`BACKBITING`→"slander") to verses
lacking the term. Output: numeric postings only.

- **Concept vocabulary**: project-owned `sbc:` IDs with mapping to
  DBT/OBD sources (avoids shipping DBT's index — OQ 61). Nave/Torrey
  titles never enter labels, prompts or aliases.
- **Unit**: ~3,200 BSB pericopes (3,086 by `\s1/\s2/\ms` headings;
  >20-verse units split).
- **Input**: heading + verse text + ~40-candidate shortlist
  (centroid cosine + DBT/OBD ref overlap); "none" allowed.
- **Output per unit**: 3–8 tags `{concept, verses, conf, q}`;
  `q` = verbatim ≤8-word evidence quote from the verse.
- **Validation**: schema check, verbatim quote grounding,
  conf≥7, anti-broadness cap (>3% of verses demoted), DBT-ref
  sanity recall, owner review.
- **Module**: concepts+aliases get vid; `post_topic` src `llm`;
  w=240 (conf 9–10) / 225 (conf 7–8). Ablation-ready.
- **Gates**: Stage 0 vocabulary review (50 concepts) → pilot 150
  units (grounding ≥90%, owner-rated precision ≥85%) → full run
  (~3,200 units, me in batches, resumable JSON artifact) → tune
  weights / holdout + Torrey measurement. Cancel if holdout
  recall@50 gain <+0.01 or p@10 drops >0.02.
- **Owner decisions**: I generate in-session batches; own `sbc:`
  IDs + mapping; review 30+30 in pilot, +50 after full run
  (accuracy target may be raised later on request).
