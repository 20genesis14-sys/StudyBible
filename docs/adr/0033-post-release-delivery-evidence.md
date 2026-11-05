# ADR 0033 — post-release planning evidence and English-only documentation

Date: 2026-11-05.
Status: documentation policy accepted by owner; delivery sequence proposed.

## Context

StudyBible has users and a published F-Droid 1.1.2 release. The owner asked to
preserve the review's concrete priorities, checks and decision criteria in
project documents, without code changes. The owner subsequently requested
removal of Russian duplicate documents and English-only documentation.

## Decision

- Maintain [POST-RELEASE-PLAN.md](../POST-RELEASE-PLAN.md) as the detailed
  working proposal, linked from SPEC, DECISIONS, OPEN-QUESTIONS and the local
  ROADMAP. Existing accepted decisions and explicit deferrals remain binding.
- Proposed order: comparison/panes, knowledge cards, thematic-search pilot,
  synchronization. Raise synchronization if user evidence justifies it.
  The owner still selects actual scope and ordering; this ADR authorizes no
  implementation, release commitment, model change or gate recalibration.
- Track data built, code integrated, device verification, distribution rights,
  publication, module availability and user acceptance independently.
- Freeze evaluation inputs, baselines and acceptance rules before comparison;
  include real entry points, cold/worst-case resources, user data upgrades and
  independent source evidence. Keep legal/editorial gates separate from metrics.
- Use English for documentation going forward, without Russian mirrors or
  language-switch links. Remove `.ru.md` / `-ru.md` copies only where an original
  exists; preserve standalone documents, application localization, licensed
  assets, source quotations and Russian-language module data. Existing historical
  passages are not mass-translated in this change. ROADMAP remains local-only.

## Consequences

A built corpus no longer implies a completed public feature in planning records.
Large technical tracks retain their rationale but acquire measurable start and
continuation conditions. English-only maintenance supersedes AGENTS' previous
bilingual-mirror requirement, not the application's Russian/English support.
Existing documents and code are not evidence that the newly listed checks ran;
results must be attached to each future delivery. See the plan for the full
checklists and pending owner decisions (OQ 65–69).
