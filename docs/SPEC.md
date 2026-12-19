# StudyBible specification — table of contents

This file is only a table of contents. Decisions are recorded in
[DECISIONS.md](DECISIONS.md), rationale in [adr/](adr/). Detailed sections
are written together with the test fixture of their stage.

## Documents

- [POST-RELEASE-PLAN.md](POST-RELEASE-PLAN.md) — proposed delivery queue,
  acceptance checks, comparison protocols, readiness evidence and decision gates
  for the published product; no implementation authorization (ADR 0033).
- [PLAN-COMPARISON-PANES.md](PLAN-COMPARISON-PANES.md) — inspected two-pane
  baseline, concrete gaps, staged first-delivery proposal and acceptance
  matrix; implementation approved, acceptance pending (ADR 0034).
- [PLAN-READER-AUDIT-REPAIRS.md](PLAN-READER-AUDIT-REPAIRS.md) — approved
  navigation, viewport, Book feed and pane-header repairs (ADR 0037).
- [PLAN-NEXT-CYCLE.md](PLAN-NEXT-CYCLE.md) — proposed next-cycle execution
  playbook (reader tails, disk LRU mmap cache, device pass, scratch inventory,
  backup/sync ADR, frozen queries, lightweight topical search and factual
  knowledge cards; execution authorized, conditional gates retained, ADR 0041).

- [DECISIONS.md](DECISIONS.md) — accepted decisions (source of truth).
- [ROADMAP.md](ROADMAP.md) — roadmap and work progress (local only, not
  published).
- [OPEN-QUESTIONS.md](OPEN-QUESTIONS.md) — open questions.
- [ENVIRONMENT.md](ENVIRONMENT.md) — toolchain layout and explicit development
  Cargo fork versus official release/F-Droid tooling (ADR 0036).
- [BUGS.md](BUGS.md) — log of fixed bugs and flaws.
- [AGENT-HARNESS.md](AGENT-HARNESS.md) — agent-harness improvement
  loop (propose → probe → compare → compose) and the eval task suite
  (`evals/`).

## Sections

| № | Section | Current location | Status |
|---|---|---|---|
| 01 | Vision | DECISIONS: "Goals", "Principles" | approved |
| 02 | Requirements | DECISIONS: "Measurable requirements" | approved |
| 03 | Architecture | DECISIONS: "Platforms and technologies", "Web moved to backlog…"; ADR 0001, 0011, 0038 | implemented |
| 04 | Data model and coordinates | DECISIONS: "Data and modules"; ADR 0004, 0005, 0006 | implemented |
| 05 | Module format | [spec/05-module-format-v1.md](spec/05-module-format-v1.md) ([English](spec/en/05-module-format-v1.md)); DECISIONS: "Module format v1"; ADR 0003, 0007, 0016 | v1 schema implemented; compact revision (`book_id`, single verse text, span slices); semantics C-1…C-20 fixed 2026-10-12 |
| 06 | User data | [spec/06-user-data.md](spec/06-user-data.md); DECISIONS: "Synchronization"; ADR 0008 | v1 implemented |
| 07 | Search | DECISIONS: "Search", "Own study Bible…"; ADR 0003, 0006, 0025 | exact form + query operators in FTS5; two-tier lemmatized search (target lemma + original `dStrong` via tagging layer) — post-1.0 |
| 08 | Originals and interlinear | DECISIONS: "Data for reading and study", "Extended Strong's lexicon…", "Own study Bible…"; ADR 0024, 0025; [strongs/HANDOFF.md](strongs/HANDOFF.md) | decisions recorded; extended Strong's / interlinear / tagging / `knowledge.sb` v0.1.0 (ACAI) plan approved 2026-10-13..14 |
| 09 | Extensions | DECISIONS: "Extensions"; ADR 0009 | normative form by 1.0 |
| 10 | Network, repositories, AI | DECISIONS: "Network, repositories, AI" | post-1.0 |
| 11 | Converter | DECISIONS: "Converter"; ADR 0016 | inputs USFM, OSIS, Zefania, MyBible, BibleQuote, TSV |
| 12 | Interface | DECISIONS: "Interface"; ADR 0012–0015 | Flutter chosen; design system approved by prototype |
| 13 | Sources and licenses | DECISIONS: "Licenses", "Data for reading and study"; [MODULE-LICENSES.md](MODULE-LICENSES.md); ADR 0002 | texts and modules outside git, `STUDYBIBLE_DATA` directory; bundled-module statuses fixed 2026-10-11 |
| 14 | Voice and accessibility | DECISIONS: "Voice and accessibility"; ADR 0010, 0017 | per-verse TTS, media session; voice engine implemented (system/neural backends, RUAccent, packages); audio Bibles — after 1.0 |

## ADRs

Execution clarification: [0041](adr/0041-next-cycle-execution.md) records
next-cycle authorization, parallel ownership and evidence boundaries.
Small critical test suite: [0042](adr/0042-small-critical-test-suite.md);
fast development builds: [0043](adr/0043-fast-dev-builds.md).
Migration to .NET 11 + NativeAOT + AwAUI and Stage 1 acceptance:
[0045](adr/0045-dotnet-nativeaot-stage1-accepted.md); Stage 2 plan:
[DOTNET-STAGE2-PLAN-2026-12-19.md](plans/DOTNET-STAGE2-PLAN-2026-12-19.md).
Disk cache for unpacked modules: [0039](adr/0039-disk-lru-sb-mmap-cache.md),
400 MiB default with a persisted native Settings budget (100–2000 MiB).

| № | Decision |
|---|---|
| [0001](adr/0001-rust-core-ports-adapters.md) | Rust core, ports and adapters, replaceable UI |
| [0002](adr/0002-licensing.md) | Code MIT OR Apache-2.0, texts separate |
| [0003](adr/0003-sqlite-module-fts-cache.md) | Module = untrusted SQLite, FTS in cache |
| [0004](adr/0004-coordinates.md) | Coordinates instead of a single anchor |
| [0005](adr/0005-versification-canon-as-data.md) | Versifications, canon and book names as data |
| [0006](adr/0006-normalization.md) | NFC for translations, originals as in the source |
| [0007](adr/0007-reading-stream.md) | Reading stream in the module format |
| [0008](adr/0008-user-data-local.md) | User data on device only |
| [0009](adr/0009-extensions-narrow-api.md) | Extensions: narrow API v1 |
| [0010](adr/0010-voice-accessibility.md) | Voice and accessibility |
| [0011](adr/0011-web-last-local-ci.md) | Web last, web-ready foundation, local CI |
| [0012](adr/0012-ui-by-pilot-screen.md) | UI is chosen by a pilot screen |
| [0013](adr/0013-flutter-ui-design.md) | UI: Flutter; pilot-screen design system |
| [0014](adr/0014-workspace-pane-layer.md) | UI as data: Workspace → Pane → Layer |
| [0015](adr/0015-visual-language-reading-study.md) | Visual language "book and vermilion", "Reading" and "Study" modes |
| [0016](adr/0016-module-format-extensions.md) | Optional module format extensions |
| [0017](adr/0017-voice-engine.md) | Voice engine: backends, sherpa-onnx neural synthesis, voice packages |
| [0018](adr/0018-module-format-v2.md) | Module format v2 — strategic reserve for super-heavy modules after v1 lazy reading; extensibility beyond the Bible |
| [0019](adr/0019-navigation-workspace.md) | Navigation: unified workspace, position stack, panes without duplicated logic |
| [0020](adr/0020-contributions.md) | Contribution registry and extension engine (data/ui/web) |
| [0021](adr/0021-gpui-ui-track.md) | Custom text system `studybible-text` (post-1.0 track; stage 2b `CustomPainter` gate) |
| [0022](adr/0022-packed-span-storage.md) | Packed varint storage of spans/tokens/alignment (`required="pack"`) and lazy-reading candidates A/C |
| [0023](adr/0023-xrefs-layer.md) | Cross-references as a shared `kind="layer"` module |
| [0024](adr/0024-tree-of-knowledge.md) | Tree of Knowledge — `knowledge.sb` module (stage 1 v0.1.0 built on ACAI; stage 2+ refinements) |
| [0025](adr/0025-extended-strongs-interlinear.md) | Extended Strong's lexicon, original-language base layer, interlinears and tagging layers |
| [0026](adr/0026-word-annotation-layers.md) | Word-level annotation layers (`kind="layer"`, links schema) |
| [0027](adr/0027-rusb-reseated-alignments.md) | `rusb` module + reseated Aquifer alignments |
| [0028](adr/0028-rusb-consensus-arbitration.md) | `rusb-strongs` consensus arbitration (Aquifer reseat × russyn) |
| [0029](adr/0029-alignment-quality-framework.md) | Alignment quality framework: review-queue, verdicts, `extra-ds`/`tr-var`, edition corpus buckets |
| [0030](adr/0030-chapter-render-cache.md) | Chapter render cache, dynamic-verse exclusion, chrome on notifiers, TTS tick routing |
| [0031](adr/0031-agent-harness-improvement-loop.md) | Agent harness improvement loop: propose → probe → compare → compose; check-agent-rules in CI, evals task suite |
| [0032](adr/0032-thin-index-and-semantic-modules.md) | Thin original-language index and semantic-search modules |
| [0033](adr/0033-post-release-delivery-evidence.md) | Proposed post-release delivery gates, readiness evidence and English-only documentation |
| [0034](adr/0034-comparison-pane-completion.md) | Existing comparison panes: mapped synchronization during scrolling, restoration and compact layout |
| [0035](adr/0035-web-original-occurrences.md) | Web original-index occurrences with native pagination/conversion and explicit fallback |
| [0036](adr/0036-development-cargo-fork.md) | Explicit development-only Cargo fork; official Cargo for releases and F-Droid |
| [0037](adr/0037-reader-navigation-and-viewport-repairs.md) | Incoming navigation priority, current seek targets and viewport/pane repairs |
| [0038](adr/0038-web-backlog-delayed-parity.md) | Web target moved to backlog; delayed full parity |
