# ADR 0028: rusb-strongs — consensus arbitration between Aquifer reseat and russyn

## Status

Accepted (2026-10-16).

## Context

ADR 0027 shipped a reseated Aquifer layer at 96.4–96.6 % agreement with
`russyn-strongs` on identical verses. Raising accuracy toward 99 %
required understanding the remaining ~6,300 disjoint positions.
Diagnostic (`(claimed_hit, aquifer_how, russyn_support)`):

- ~2,000 disjoints were **russyn errors fixed by Aquifer**
  (`стал`→H1961 not H0216; `Бог`→H0430G; `не`→H3808) — agreement with
  the baseline understates layer accuracy.
- ~2,300 were `lex/lex` ambiguity — both sides lexically plausible.
- ~800 were positions where the reseat had kept Aquifer's original
  (corrupt) claim.

Monotonic-DP assignment (94.95 %), full `corpus-ru` form priors (92.7 %,
noisy tails) and bootstrap self-training (−3.7 п.п.) were all tried and
**rejected** — recorded here so they are not retried.

## Decision

`adjudicate_rusb.py` builds the deployed layer as a **consensus** of the
two independent alignments on identical verses (92 % of all verses;
token-for-token identical after `norm_ru`):

- agree/intersect → union of dStrong codes, `conf 10`, `consensus`;
- disjoint → **arbitration** picks one side by weighted evidence:
  prior support (lex/stem/none), POS compatibility between the code's
  `lex.pos` class and a Russian POS guess (aux list, verb/adjective
  suffix heuristics), `FUNC_RU_TO_CODES` agreement, a small penalty for
  "Aquifer's claim kept un-moved", prior-frequency tie-break.
  Outcome: A wins 2,948 / R wins 1,754 / TIE 1,005 (TIE → A's dStrong,
  which is always a real source mid of the verse, `conf 8`).
- only-russyn → `russyn-fill` (conf min(russyn_conf, 9));
  only-Aquifer → `aq-only` (conf by how);
- non-identical verses → pure reseated Aquifer.

Two stem-match guards were added: **aux words never stem-match**
(`пред` collided with `предал`→H5414).

Result: 543,114 links (union+fill coverage ≈ russyn), agreement vs
russyn on identical verses **99.25 %**; the residual 3,953 disjoints are
positions where the layer deliberately takes the Aquifer/TIE side —
manual spot-checks show most of them correct russyn errors.

## Consequences

- The deployed `rusb-strongs.sbz` is a hybrid layer, not a pure Aquifer
  derivative; `source='consensus'`, flags record the decision class
  (`consensus`/`arb-a`/`arb-r`/`arb-tie`/`russyn-fill`/`aq-only`).
- `corpus-ru` is still not fed: an `rusb`/`russyn` edition label is a
  prerequisite.

## Amendment (2026-10-16): full 450-item review

A stratified review queue (`review_queue_rusb.py` →
`review-rusb-queue.json`: 200 `arb-a`, 150 `arb-tie`, 50 `consensus`,
50 `aq-fill`; 413 unique `(word, dsR, dsA)` triples) was fully reviewed;
verdicts live in `review-rusb-verdicts.json` and are applied inside
`adjudicate_rusb.py` as overrides (`load_verdicts`).

Measured verdicts: `arb-a` — L 53 % / R 31 % / both 9 % / neither 7 %;
`arb-tie` — L 14 % / **R 68 %** / both 13 % / neither 5 %; control
classes (`consensus`, `aq-fill`) — 100 %. The earlier informal estimate
"arbiter ≈ 90 %" was wrong; the structured review superseded it.

Applied corrections:

- **TIE default flipped to russyn** (`arb-tie` now writes the russyn
  side, conf 8) — russyn wins ~68 % of ties.
- Verdict `N` links are dropped (34 positions).
- Unreviewed `arb-a` links are emitted at `conf 8` (arbiter is right
  ≈ 62 % on conflicts — below the conf ≥ 9 bar used by corpus priors);
  review-confirmed `arb-a` (verdict L) keeps `conf 9`.

Result: 543,080 links; agreement vs russyn **99.46 %**
(514,392 exact + 8,354 intersect; 2,822 disjoints = deliberate,
confidence-capped Aquifer-side picks). Spot checks Gen 1:2,
John 3:16, Matt 1:1 — correct.
