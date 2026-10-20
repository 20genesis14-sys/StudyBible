# Plan: `step-orig-idx` and `semantic-vec` modules

Status: **delivered 2026-10-20.** Approved 2026-10-19; implemented
2026-10-19/20 (owner command). `step-orig-idx` — accepted in full
(5.6 MiB `.sbz`, acceptance green; OQ 56 closed). `semantic-vec` —
built and deployed (27.9 MB raw / 21.9 MB `.sbz`, steps 1–7, no
distillation, no runtime models, no UI); **the plan's recall ≥ 0.6
gate is not met (0.394 vs raw Nave gold; analysis:
`work/strongs/semantic/report-semantic-vec.md`) — gate
recalibration / fine-tuning / withdrawal is the owner's pending
decision (OQ 59)**.

Both modules remove runtime dependencies instead of shipping bulk data:
`step-orig.sb` (188 MB unpacked) stays **build-time only**.

---

## Module 1 — `step-orig-idx` (functional thin index)

### Goal

Give the Strong's card, "all occurrences" queries, and the knowledge-graph
link every datum they need from `step-orig`, at ~12–19 MB packed instead of
the 188 MB in-memory module.

### Data contents (built from `D:\StudyBible-data\work\strongs\orig\step-orig.sb`)

1. **Forward index** `wid → (lemma_key, strong, morph, gloss_id, eid, sns)` —
   one row per token (679,505 tokens). Columnar/dictionary-encoded:
   morph strings, lemmas and glosses into dictionary tables, ids as varints.
2. **Posting lists** (sorted wid lists, Elias-Fano or Roaring):
   `lemma → [wid]`, `morph → [wid]`, `strong → [wid]`, `sns → [wid]`.
3. **Entity mentions** `eid → [wid]` for the knowledge graph
   (`links.ref → step-orig.eid → entity` resolution).
4. NOT included: surface text (the original reading text — optional later,
   +15–25 MB), `alignment`/`spans`/`blocks` internals, empty
   `variants`/`readings`/`witnesses`.

### Format

- `.sb` module, packed to `.sbz`. Decision 2026-10-19: ship `.sbz`
  everywhere (uniform with other modules); no new `kind` value —
  `kind='layer'` + `features='x-orig-idx'` (unknown-kind soft-read,
  hidden from translation lists; ADR 0032).
  RAM-on-open criterion amended accordingly: `.sbz` is fully
  deserialized at open, so the budget is ≤ ~30 MB (≈ unpacked size),
  not the original ≤ ~10 MB lazy-read figure.
- Suggested layout: `idx_fwd(book_id, chapter, verse, blob)` — per-verse
  varint-encoded token rows; `idx_post(field TEXT, value TEXT, blob)` —
  Elias-Fano lists; `idx_dict(field, id, text)` — dictionaries.
- Lookups must be O(1–3) index reads; no whole-table scans, no full-module
  decompression at open.

### Steps

1. `tools/strongs/orig/build_orig_idx.py`: read `step-orig.sb`, emit
   `step-orig-idx.sb`. Dictionary-encode morph/lemmas/glosses; varint-pack
   per-verse token rows; build posting lists per field; build eid mentions.
2. Reader side: bridge function(s) e.g. `orig_token(wid)`,
   `orig_occurrences(field, value)`, `entity_mentions(eid)` in
   `apps/studybible-flutter/rust/src/api/module.rs` (or a new sibling file);
   the card path uses `orig_token` instead of opening `step-orig`.
3. Rehash → pack → deploy to `D:\StudyBible-data\modules` +
   `release-1.0\web\modules`.
4. Wire the card/occurrences UI to the thin module; keep the "do not import
   step-orig on Android" guard until shipped.

### Acceptance criteria

- Packed `.sbz` ≤ ~20 MB; RAM on open ≤ ~30 MB (.sbz full-deserialize
  model; owner decision 2026-10-19 replaces the original ≤ ~10 MB
  lazy-read figure).
- Card fields for a sample verse (e.g. Gen 1:1, John 1:1) match
  `step-orig.sb` row-for-row (surface excluded).
- Posting-list counts equal `COUNT(*)` groupings in `step-orig.sb`.
- `eid` mention lists consistent with knowledge-graph `links.ref`
  counts per entity (delivered 2026-10-20: 83.7 % exact equal
  distinct-counts, 710 eids wider in the index, 0 contradictions —
  the index is a superset: layers cover only words that made it into
  a translation's alignment).
- Lookup latency <5 ms on desktop, <50 ms on a weak phone.

---

## Module 2 — `semantic-vec` (semantic search, no on-device ML)

### Goal

Bible-wide semantic search (~"verses about X") with **zero on-device ML**:
all heavy encoding runs offline; the shipped module holds precomputed
embeddings and derived indexes. Target ~25–30 MB packed.

### Architecture — agreed composition **A + C + D + SIF + phrases + templates**

| Part | What | Runtime role |
|---|---|---|
| **A** term→[verses] index | Offline encoder over a term vocabulary AND all verses; per term store top-N verses with weights | True semantic hits without lexical overlap |
| **C** query expansion | Per term store ~50 nearest term neighbours | Expands user query → ordinary FTS (covers OOV, rare forms) |
| **D** bag-of-terms rerank | Query vector = **SIF-weighted** mean of its terms' embeddings; cosine against stored verse vectors | Reranks merged A+C candidates |
| **SIF** | Smooth inverse frequency weights per term (`a/(a+p)`), subtract dominant component | Free accuracy bump for D |
| **Phrases** | Multi-word terms in vocab ("son of man", "last supper", "сын человеческий"…) | Preserves phrase semantics |
| **Templates** | Question patterns × slots ("как просить {X}", "кто такой {Y}") in vocab | NL queries map lexically to a pre-embedded template |

Data to ship: term vectors (int8), verse vectors (int8), A postings
(term→verse weights), C expansion table, vocab normalizer rules.

### Build inputs and resources

- **Teacher encoder** (offline only, never shipped): decided
  2026-10-19 — `intfloat/multilingual-e5-large` (licence **MIT**,
  verified on the model card and via the HuggingFace API 2026-10-19);
  fallback `BAAI/bge-m3` (MIT, verified).
- **Corpus**: 31,219 verses (EN BSB + RU, both), lex entries, knowledge
  articles — all already local.
- **Vocabulary**: dStrong lemmas (EN+RU), glosses, UBS domain labels,
  `knowledge.sb` names (68,119 rows / 38,546 distinct in v0.4.0 —
  recount from the DB at build; the earlier 51,527 figure was v0.2.0),
  phrase terms, question templates.
  Est. 20–50k terms → term vectors ~8–19 MB int8.
- **Gold data for training/eval**: public-domain topical indexes
  (Nave's Topical Bible, Torrey's New Topical Textbook) =
  human-curated "topic → verses" pairs; also the project's own
  `xrefs`. Thompson Chain dropped (owner decision 2026-10-19): no
  public-domain machine-readable source. The ROADMAP note about a
  ready local `bsb_topical_index.xlsx` could not be confirmed — the
  file is not on disk; gold comes from freshly fetched Nave/Torrey
  copies recorded in `MODULE-LICENSES.md`.
- Optional: LLM-generated question paraphrases per verse as synthetic
  queries.

### Steps

1. **Encoder choice**: pick multilingual teacher; record licence in
   `MODULE-LICENSES.md`. Encode all verses (EN+RU) and all vocab terms.
   Store embeddings fp32→int8 quantized.
2. **Build A**: for each term, top-N verses by cosine with weight threshold;
   emit `term → [(verse_ref, w)]`.
3. **Build C**: per term, top-50 neighbour terms.
4. **Build D support**: SIF term weights (corpus frequencies); keep verse
   int8 vectors for rerank.
5. **Module**: emit `semantic-vec.sb` (tables: `vec_term`, `vec_verse`,
   `post_sem`, `expand_term`, `sif_w`, `meta` with encoder id/dim).
6. **Runtime**: `semantic_search(query)` — normalize → A lookups for known
   terms → C expansion → FTS fetch of expanded terms → merge → D rerank →
   top-K. Pure SQL+math, no NN.
7. **Eval gate**: against topical index — recall@50 on indexed topics;
   spot-check phrase/template queries. Record report like
   `report-semantic-vec.md`.
8. **Optional upgrade (separate decision)**: distilled query encoder —
   first try **linear distill** (trained weighted subword table, ~5–15 MB,
   no NN runtime); if long NL queries still lag, a 2–4-layer transformer
   student (~15–20 MB + `tract` runtime, already vendored for accents).
   Synthetic query corpus: templates + LLM verse-paraphrase questions.
   **Excluded from this implementation round** (owner decision
   2026-10-19): steps 1–7 only, no runtime models.

### Acceptance criteria

- Module ≤ ~30 MB packed; search latency <100 ms on a weak phone.
- Recall@50 vs topical index reported and ≥ agreed threshold (set at gate,
  suggest ≥ 0.6 topical + qualitative spot checks).
- Bilingual EN+RU queries both work; misspellings degrade gracefully via
  normalizer.
- No on-device model or network calls on the base path.
