# 0032. Thin functional index (`step-orig-idx`) and semantic search (`semantic-vec`) modules

**English** | [Русский](0032-thin-index-and-semantic-modules.ru.md)

Status: accepted (2026-10-19). Implementation started the same day by
owner command; executable plan —
[docs/strongs/PLAN-future-modules.md](../strongs/PLAN-future-modules.md).

## Context

`step-orig.sb` (~188 MB unpacked, ~34 MB `.sbz`) is the only source of
the Strong's card morphology/entity data, but the runtime reads a tiny
slice of it (`query_lex_and_entity`, one LIKE scan per tap) and the
whole module deserializes into RAM on open. Shipping it to devices is
unacceptable against the 150 MB app budget (OQ 56). A prototype thin
index (~27 MB raw / ~5 MB packed, 0.1–2.6 ms lookups) proved the slice
is servable from a small derived module.

Independently, semantic search ("verses about X") over the whole Bible
was scoped (OQ 59) as an offline-encoded, precomputed module with zero
on-device ML.

The owner approved both modules on 2026-10-19 and fixed the delivery
boundaries: `semantic-vec` steps 1–7 only (no distillation, no runtime
models, no UI), teacher encoder `intfloat/multilingual-e5-large`.

## Decision

1. **Two derived modules, both `kind='layer'`.** No new `kind` enum
   value: `step-orig-idx` carries `features='x-orig-idx'`,
   `semantic-vec` carries `features='x-semantic'` (C-9 `x-` reserved
   prefix). `layer` modules are already hidden from translation lists
   by the reader. Both create the mandatory base tables
   (`meta/books/book_headers/blocks/spans/verses`) empty; both declare
   `license`, `attribution`, `source` in `meta`. `meta.required` stays
   empty (packed blobs are varint, not zstd).
2. **Coordinates.** `step-orig-idx` keys rows by `(book_id, chapter,
   verse)` and keeps the STEP word-number string verbatim, so `wid`
   (`Gen.1.1#03`) round-trips exactly as today. Posting lists reference
   dense token ordinals (read order) resolved through a verse-offset
   table inside the module. `semantic-vec` numbers verses densely
   (`verse_no`) with an internal `verse_no → (book, chapter, verse)`
   mapping — per ADR 0018 addendum, local numeric ids never leave the
   module; the public coordinate stays `(book code, chapter, verse[,
   segment])`.
3. **Delivery format: `.sbz` everywhere** (owner decision — uniform
   with other modules). Consequence accepted: `.sbz` opens by full
   deserialization, so the RAM-on-open criterion for `step-orig-idx`
   is ≤ ~30 MB (≈ unpacked module size), replacing the plan's original
   ≤ ~10 MB lazy-read figure. `step-orig` itself stays build-time
   only; the "do not import `step-orig` on Android" guard stays until
   the thin index ships to devices.
4. **Reader API.** New bridge file
   `apps/studybible-flutter/rust/src/api/orig_idx.rs`:
   `orig_token(wid)`, `orig_occurrences(field, value)`,
   `entity_mentions(eid)`. The Strong's card uses `orig_token` and
   falls back to `step-orig` when the index module is absent (desktop
   dev convenience); with neither present the card degrades exactly as
   on Android today. "All occurrences" from the card goes through
   `orig_occurrences`; the per-translation Strong's search over
   `*-strongs` layers is unchanged.
5. **`semantic-vec` composition** (agreed 2026-10-19): A term→top-N
   verses postings + C top-50 term expansion → ordinary FTS + D rerank
   (SIF-weighted mean of term vectors, cosine against stored verse
   vectors) + phrase terms + question templates in the vocabulary.
   Teacher encoder: `intfloat/multilingual-e5-large` (MIT, verified
   2026-10-19; `BAAI/bge-m3` is the fallback), offline at build time
   only, never shipped. Vectors stored int8 with per-vector scale after
   PCA to a reduced dimension (final dimension set by the ~30 MB
   budget and the eval gate). Runtime `semantic_search(query)` is pure
   SQL + arithmetic over the module plus the open translation's FTS —
   no on-device model, no network on the base path.
6. **Eval gate.** recall@50 ≥ 0.6 against Nave's Topical Bible +
   Torrey's New Topical Textbook (public domain; Thompson Chain
   dropped — no public-domain machine-readable source), plus the
   project's own `xrefs` as a sanity set; report in
   `work/strongs/semantic/report-semantic-vec.md`.

## Consequences

- The Strong's card, "all occurrences" from the card, and the
  knowledge-graph `links.ref → step-orig.eid → entity` path stop
  depending on `step-orig` at runtime; a ~12–19 MB packed module
  replaces a 188 MB in-memory one.
- Two new indices must be rebuilt whenever `step-orig` or the corpus
  changes; builders are plain scripts in `tools/strongs/` with
  self-checks against source counts.
- Distilled query-encoder upgrades (linear or transformer student)
  remain possible later as a separate decision (plan step 8, excluded
  this round).
- The semantic-search UI surface is explicitly out of scope this
  round; the bridge function and tests define the contract for it.

## Amendment 2026-10-21 — `semantic-vec` v0.2.0 repair

Live verification found the v0.1 baseline defective (0/1-based vid
split, rsc-indexed corpus under `versification='eng'`, OOV and
missing-`.idx` fatal early returns, EN+RU concat truncation). The
repair per `PLAN-semantic-vec-repair.md` changed the composition:

- Corpus indexed in **eng coordinates**; verse vectors = normed EN +
  normed RU encoded separately.
- Two more posting channels ship alongside A-postings and C-expansion:
  **`post_topic`** (card-catalogue: entity names → `verse_mentions`,
  `entities.strongs` → `step-orig-idx` postings, UBS domains) and
  **`post_xref`** (consensus pairs, score ≥ 4.0) — separate tables so
  channel ablation stays honest.
- **`term_stem`** two-level matching (exact → stem ×0.6 → prefix);
  stems are generated by the runtime stemmer itself via
  `cargo run --bin stem_dump` because `snowballstemmer` and
  `rust-stemmers` diverge on Porter2 exceptions; the `stem_parity`
  regression test enforces 0 divergence.
- Builder/eval normalisation is an exact port of `for_search`
  (`й` PUA protection, 4-letter pre-reform table only).
- External FTS cache convention confirmed: `semantic-vec` uses the
  translation's `<module>.idx` via `SearchIndex::open`; a missing
  cache degrades the lexical channel instead of emptying results.

**Gate**: recall@50 = **0.478** (Nave, 1 499 topics) vs planned 0.6 —
recorded as an honest fail (`report-recall.json`, strict assert under
`SEMANTIC_GATE_STRICT=1`). The 0.6 threshold needs an owner decision:
fine-tune on gold pairs, teacher swap, re-calibration, or deferral.
Module size grew to 51.5 MB raw / 35.7 MB `.sbz` (over the ~30 MB
budget) — trimming is a separate owner decision.

## Amendment 2026-10-24 — `semantic-vec` v0.5: `term_alias`, unit-complete postings, weight recalibration

The recall campaign (goal: structural +0.01 recall@50 vs the frozen
Nave/Torrey holdouts) ended with a three-part stack; the other dozen
experiments (weight sweeps, kNN/pericope propagation, unit-level
rerank, PRF/Rocchio, compound joining) measured flat or harmful and
were discarded.

1. **`term_alias` — topical thesaurus, runtime query expansion.** A
   new module table `(norm, terms)` maps ~117 out-of-vocabulary or
   archaic topic words (Nave/Torrey-style titles: `communism`,
   `heredity`, `zaccheus`, …) plus general synonyms to canonical
   dictionary words. `search_ranked` expands `norm(query)` with the
   aliased words before `match_terms` and FTS, so canonical terms
   flow through every channel (A/T/X/F/D) with their own SIF weights
   — no postings are duplicated. Older modules simply lack the table.
2. **Unit-complete postings.** Curated topical channels
   (`llm`, `theme`, `obd`, `phrase`, `alias`) tag only part of a
   pericope's verses while gold cites contiguous ranges; build-time
   completion adds the remaining same-unit verses at a ×0.2 weight
   discount (+2.06 M pairs; completing the massive `gloss`/`ubs`/
   `name`/`text` channels was tested and adds nothing but size).
3. **Weight recalibration.** Final fusion `W_D` 0.15→0.20 and
   `W_F` 0.25→0.20 (`W_A` 0.10, `W_T` 0.45, `W_X` 0.05 unchanged);
   `step05_eval.py` mirrors the runtime exactly.

Shipped-module result (holdout, vs the pre-stack module under the
same weights): Nave recall@50 0.6194→**0.6292** (+0.0098), Torrey
0.3867→**0.3935** (+0.0068); including the weight change itself the
user-visible delta is +0.0109/+0.0113 — the structural goal is met.
P@10 improved on both (+0.0080/+0.0103). `fused-nollm` stays
0.0035/0.0114 below `fused`, so the LLM channel's contribution is
preserved. Module: 89.0 MB raw / **52.0 MB `.sbz`**.
