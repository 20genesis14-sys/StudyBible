# ADR 0044: Light topical search pilot UI (F1 pilot)

Date: 2026-12-13. Status: pilot approved by owner (F1 "light topical search").

## Context

The semantic search engine is complete and tested end to end: the FRB
bridge `bridgeSemanticSearch` resolves `semantic-vec.sbz` through
`find_aux_module` from the open translation, ranks verses and returns
snippets in the reader's translation (`translated_verse`). Regression
tests `semantic_probe` / `semantic_runtime_path` prove the runtime path.
No screen called the bridge, so the engine was invisible to users.

## Decision

- The pilot reuses the engine as-is: no Rust or FRB API changes, no
  dense-vector work, no new index build. The dense `semantic-vec.sbz`
  module is developer-local for the pilot; the lightweight
  vector-free `topic-idx` index of the F1 plan remains future work.
- Entry point: a **"Topic" mode toggle inside Search** (a
  `SegmentedButton` under the query field) rather than a new
  navigation tab. Rationale: search is already reachable from the
  home screen, the reader workspace stack (`'search'` location) and
  history; embedding the mode there reuses all existing navigation
  (`onOpenVerse` → workspace stack in the reader, `ReadingScreen`
  route otherwise) with zero new routes.
- The screen (`TopicSearchScreen`) is a separate widget inside
  `lib/screens/topic_search_screen.dart`, hosted by the search
  screen when the toggle selects the topic mode, so each mode keeps
  its own small state and the FTS search screen is untouched.
- Relevance display: the bridge returns hits already ranked but
  carries no numeric score in `SearchHitInfo`; the pilot shows rank
  order (position badge `#1..#N`) and does not invent percentages.
  A real score surface is F1 follow-on work if the owner wants it.
- The "index not installed" state is detected in Dart by exactly
  mirroring the `find_aux_module` lookup order
  (`rust/src/api/module.rs`): starting at the open translation's
  path and climbing parents, probing `<dir>/modules/`,
  `<dir>/work/strongs/semantic/` and the sibling file for
  `semantic-vec.{sbz,sb}` (`lib/topic_index_io.dart`; web/stub
  always reports "not installed"). The mirror exists because the
  bridge returns an empty list both for "no module" and "no hits"
  and the pilot must not change the bridge API.
- Repeat-submit races are ordered by a monotonically increasing
  request counter: only the latest started search updates state,
  so stale responses neither overwrite newer hits nor clear the
  busy flag of a live request.
- Test seams are explicit constructor injections (`searchFn`,
  `checkIndex`); production code contains no `FLUTTER_TEST`
  environment checks and no `dart:io` on the web path.
- Both Russian and English queries work out of the box — the engine
  handles language internally; the UI passes the raw query.
- Tap on a result reuses the exact verse navigation of the FTS
  search (`onOpenVerse` / `ReadingScreen` push).

## Out of scope

No engine changes, no ML, no FRB regeneration, no new index builds,
no scoring explanations (chips with match reasons belong to the
full F1 task), no `userdata`/store files (owned by another stream).

## Verification

`cargo test semantic_` with `STUDYBIBLE_DATA` green; flutter widget
test for the new screen; `flutter build linux --release` passes;
manual screenshots of real RU/EN queries.
