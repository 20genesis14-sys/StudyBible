# ADR 0029: Alignment quality framework — findings applied across layers

## Status

Accepted (2026-10-16).

## Context

The rusb work (ADR 0027/0028) produced more than a layer — it produced
a repeatable quality pipeline and a set of generalizable findings:

**Findings (empirical, from rusb-strongs work):**

1. Clear-Bible/Aquifer "manual" alignments can be unverified
   auto-aligner output: source-side `mid → dStrong` groupings are
   reliable, target positions are shifted 1–3 slots in reordered
   verses (RUSSYN file: 47.6 % agreement). Signature test: agreement
   on word-order-identical verses vs reordered ones. *Not universal:*
   the BSB files pass the same test (~98.8 % vs `bsb_tables`), so the
   defect is file-specific, not repo-wide — measure per file.
2. Lexical priors (top-8 corpus forms) beat positional claims; full
   corpus tails add noise (−4 п.п.); bootstrap self-training degrades
   (−3.7 п.п.); monotonic-DP assignment degrades (−1.5 п.п.) — all
   measured, all rejected.
3. Consensus arbitration of two independent alignments > either one
   alone; but **heuristic arbiters are weaker than intuition**
   (measured ~62 % on lex/lex conflicts, not ~90 %); on unresolved
   ties the *baseline* source wins ~68 %.
4. Structured stratified review (queue + triple dedup + verdicts as
   build-time overrides + conf recalibration) is the reliable final
   step — not a smarter algorithm.
5. Pipeline: `text → reseat/align → consensus-arb → review-queue →
   verdicts → rebuild → corpus buckets (edition-separated, conf ≥ 9)`.

## Decision

Apply the framework to the existing surfaces, in order:

### 1. `russyn-strongs` v2 (patch pass)

The review + arbitration already identified confirmed russyn errors
(verdict L positions) and candidate errors (unreviewed `arb-a` where
Aquifer won). `patch_russyn_v2.py` emits a corrected russyn layer:

- verdict `L` → russyn link replaced by Aquifer ds, flag
  `patched-by-aq`, conf 9;
- unreviewed `arb-a` winner positions → patched ds at conf 8,
  flag `patched-by-aq` (below the conf ≥ 9 corpus threshold — does not
  feed priors until reviewed);
- verdict `N` → link dropped;
- everything else unchanged.

### 2. Generic review queue

`review_queue.py` — `review_queue_rusb.py` parameterized by
`--layer`, `--module`, `--baseline` layer; class detection from flags
unchanged. The rusb script stays as the rusb preset.

### 3. `extra-ds` / `tr-var` detector

Post-pass `flag_extra_ds.py` (any layer + module): for each link,
check `ds ⊆ {step-orig mids of the verse}` (via `verse_map.json`
rsc↔eng where needed). A ds absent from the verse's own candidate set
is either an added word, a textual-variant reading, or a wrong link →
flag `extra-ds`, conf capped at 7. For TR-based translations (KJV) the
same check is the `tr-var` detector: absent-from-critical-base links
get `tr-var` instead of a confidence penalty — signal, not error.

### 4. BSB consensus check

`engbsb-strongs` is already built *from* Clear-Bible BSB alignments
(which pass the shift test). The independent second side is
`bsb_tables.tsv` (native BSB Strong's): 8,482 root-level diffs are
cataloged in `engbsb-strongs.diffs.tsv`. Arbitrate them with the
English machinery (`priors_en.word_priors`, `FUNC_ENG_TO_CODES`,
`AUX_ENG_WORDS`), emit a BSB review queue, apply verdicts.

### 5. English usage lines in the lexicon

Edition-separated corpus buckets for English, symmetric to Russian:
`dstrong_bsb_en` (scan `engbsb-strongs.sb`, conf ≥ 9 + head),
`dstrong_kjv_en` (scan `eng-kjv2006-strongs.sb`). Lexicon `lex_def`
usage lines `Usage (BSB): …` / `Usage (KJV): …` — same pattern as
`Синодальный (обновлённый, RSB)`.

### 6. xref arbitration — deferred

The same union/arbitrate/review pattern will apply when merging
multiple cross-reference sources for `knowledge.sb`; recorded here as
the standing design, implementation awaits that milestone.

## Consequences

- `russyn` gains a corrected v2 layer with explicit
  `patched-by-aq` provenance; the review verdict file becomes a small
  gold set of adjudicated word×dStrong conflicts, reusable as a
  regression test for future aligners.
- The review queue becomes shared infrastructure for every layer.
- `extra-ds`/`tr-var` flags give every layer a self-check against its
  verse's own candidate set — catches both wrong links and
  textual-base divergence.
- Corpus never ingests links below conf 9; edition buckets stay
  separated by label.
