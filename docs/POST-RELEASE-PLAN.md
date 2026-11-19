# Post-release delivery and evaluation plan

> **Current status (2026-11-19, appended).** Historical parent plan. Comparison
> and audit repairs and the next cycle were authorized and largely
> implemented (ADRs 0034, 0037, 0041); OQ 66's interaction decision is closed,
> release acceptance is incomplete. Parallel work follows ADR 0041 (one
> coordinator; builds and measurements serial). Schema-3 opening and atomic
> record restore were repaired (`98093be`); full backup/transfer remains open;
> sync ADR 0040 is proposed. Search pilot: synthetic draft only. Knowledge
> cards: factual-only passports proposed; descriptions need separate rights.

Date: 2026-11-05. Status: recorded for owner planning; not an implementation command.

## Purpose and authority

StudyBible is already a published product with real users. F-Droid lists
1.1.2, added 2026-10-29, including search operators, reader updates and ZIP
bundle import: <https://f-droid.org/ru/packages/dev.studybible/>.
Public repository: <https://github.com/20genesis14-sys/StudyBible>.
These are dated observations, not a guarantee that this checkout matches
the published artifacts. The roadmap and existing ADRs remain in force.

The owner requested that the review recommendations and their evaluation
criteria be preserved. Documentation policy is accepted; the sequence below
is a recommendation awaiting selection, not approval to implement every item.
No code, CI behavior, dependencies, module contents or release versions change
as part of this documentation update. DECISIONS is the source of truth;
ADR 0033 records this distinction. No dates or release numbers are promised.

Product focus: read without distractions, then investigate a question without
losing the passage, working context or personal notes. Preserve Reading/Study
separation, offline operation, privacy, accessibility and accurate coordinates.
Keep Rust/Flutter; do not start a rewrite based only on file size or aesthetics.

## 1. Proposed delivery queue

| Order | Deliverable | Why now | Decision before starting |
|---|---|---|---|
| 1 | Column comparison and usable reader panes | Two-pane workspace already exposed in the inspected checkout; completion gives direct study value | Supported layouts, pane count, platforms and interlinear scope |
| 2 | Useful entity profile cards from the text | Existing knowledge entities and mention index can yield visible value | Display-source licensing (OQ 60), minimum RU coverage |
| 3 | Small thematic-search pilot using the existing index | Test user value before another indexing/model campaign | Pilot scope, evaluation protocol, OQ 59; OQ 61 before distribution |
| 4 | User-folder synchronization as its own delivery track | Protect and move accumulated personal work | Merge/conflict/deletion/attachment semantics |

Move synchronization to position 2 if existing users regularly work across
phone and computer and identify transfer/conflicts as a significant problem.
Record that evidence and the owner decision; do not infer demand from platform
support alone. Critical data loss or navigation defects interrupt this queue.
User requests can change the queue; record the reason, not a speculative score.

Keep one primary delivery and at most one bounded investigation active.
Do not combine comparison, a new format, synchronization and semantic UI into
one release. Complete question -> action -> understandable result -> source
context -> saved work before growing the underlying corpus again.

## 2. Comparison and reader panes

Investigation update 2026-11-10: the owner selected this track for analysis
and documentation, not code changes. The detailed
[PLAN-COMPARISON-PANES.md](PLAN-COMPARISON-PANES.md) and ADR 0034 distinguish
already exposed reader panes from the hidden legacy comparison renderer.
They define source-observed gaps G1-G10, implementation steps and acceptance
A1-A15. Existing tests were attempted but blocked before execution by stale
local dependency paths. No runtime readiness is asserted. OQ 66 remains open
for the proposed interaction contract, including compact pane selection and
detached-pane history semantics.

Scope: discoverable comparison entry from reading; select/remove translations;
clear linked/independent state; detach/rejoin; persist layout and positions.
Adapt presentation to width: desktop columns are not mandatory on a narrow
phone. Choose and document supported pane counts, narrow/wide layouts and
restoration behavior before implementation. Preserve the existing distinction
between position-stack Back and hierarchy Back (ADR 0019).

Acceptance checklist:

- [ ] A user without author coaching opens two translations at one passage.
- [ ] Linked chapter/verse navigation follows versification mappings, including
  1:N, N:1, superscriptions and unmapped verses; no invented correspondence.
- [ ] Detaching one pane permits another passage without moving the first;
  rejoining has an explicit, tested source position.
- [ ] Returning from references/cards preserves pane positions and history.
- [ ] Removing/readding a pane, repeated link toggles and overlapping navigation
  do not leak state between panes; restoration works after restart.
- [ ] Missing/removed modules and insufficient width have a usable fallback.
- [ ] Keyboard, system Back, mouse Back where supported, scaling, RTL originals,
  screen-reader labels and touch targets remain usable.
- [ ] If interlinear is included, resolve OQ 36: partial-word boundaries, which
  tier is highlighted, unaligned cells, multiword links and highlight removal.
  Otherwise explicitly exclude it, without claiming OQ 36 is closed.
- [ ] Measure real cold/warm reading and combined-pane memory on supported
  target devices; compare against existing requirements, not only averages.

Ready means this sequence works end-to-end in a release build with installed
modules, not merely that hidden code was exposed or unit tests passed.

## 3. Knowledge profile cards

Minimum slice: localized name, aliases, entity type, short attributed description,
relevant relationships and passage links. Distinguish people/places with the
same name; preserve return position. Person cards expose relevant people/places;
place cards expose events/mentions. Show gaps honestly rather than inventing
text. No promise of full corpus coverage in the first card release.

- [ ] Resolve permitted display sources and attribution before shipping text
  (OQ 60/62); accepting a build-time input does not permit display redistribution.
- [ ] Choose a documented representative sample: same-name entities, sparse
  records, people/places/concepts, RU/EN names and alternate spellings.
- [ ] Validate each sampled identity, relationship and passage against its
  source; show provenance and distinguish evidence from editorial inference.
- [ ] Verify passage coordinates and round-trip navigation in installed modules.
- [ ] Test absent descriptions, missing auxiliary modules and language fallback.
- [ ] Clearly label generated/reviewed text; generation is not source verification.

Photos, illustrated passports, chronology, article FTS and a full offline map
remain planned extensions, not prerequisites for a useful first card. Do not
make a visual graph the first delivery solely because the data is a graph.

## 4. Thematic-search pilot and comparison protocol

Keep literal search unchanged. Add a clearly separate thematic mode, initially
reusing the results surface where possible. Expose related passages, not an
asserted answer to a theological question. Show source/channel explanations
where available; do not fabricate explanations from a rank score. Distinguish
direct source links, editorial associations, automatic similarity and LLM tags.
Make the project's canonical/editorial framing visible when it affects results.

Baseline recorded in the roadmap: semantic-vec v0.5, 89 MB raw / 52 MB SBZ,
Nave holdout recall@50 0.6292, Torrey 0.3935. These are historical corpus metrics,
not a current measurement, universal accuracy claim or user acceptance result.

Protocol before tuning:

1. Collect actual consenting-user questions: topics, paraphrases of remembered
   passages, theological terms and natural-language questions in RU and EN.
   Keep private requests out of public git; use approved anonymized examples.
2. Freeze query set/version, expected useful passages with independent source
   evidence, relevance rubric, candidate limits, module hashes and runtime
   configuration. Keep a held-out portion separate from tuning/training.
3. Compare identical queries against ordinary search and the current thematic
   baseline on the real application path. Where practical, hide the variant
   identity during judging. Report sample sizes and per-query failures, not
   only aggregate improvements.
4. Record useful-result presence in top 5, relevance/precision near the top,
   recall@50 on established corpora, misleading associations, ability to open
   context, and whether thematic mode solves queries literal search did not.
5. Measure first call and worst relevant queries from fresh processes, latency,
   memory and data loaded with multiple translations and auxiliary modules on
   a weak target phone. Refine numerical settings on real inputs before making
   accuracy claims. Retain all existing gates; no retrospective threshold edits.
6. Owner sets user-evaluation thresholds and unacceptable-error rules before
   the held-out run. No new numeric threshold is invented by this document.

Decision outcomes:

- Ship an optional mode only when legal, editorial, correctness, usability and
  resource gates pass; preserve ordinary search as an independent fallback.
- Improve the smallest diagnosed bottleneck and repeat the same frozen checks.
- Defer if user benefit is weak, misleading associations remain or resources
  are excessive. Keep the evidence; do not lower the bar to obtain PASS.

Do not simultaneously swap teacher, fine-tune, redesign the index and change the
UI. First test the existing artifact through a bounded interface. OQ 59 stays
open; WP4 and other owner-deferred work is not implicitly unblocked. OQ 61 and
owner review of LLM tags/term aliases block public module distribution even if
an internal pilot is useful. Review doctrine-sensitive tags and xref conflicts;
use targeted sampling from existing review queues, not only easy positive cases.

## 5. User data: transfer, recovery, then synchronization

Existing export/import is not evidence of complete synchronization. Start by
verifying backup, restore and transfer with real-format notes and attachments.
Define before implementation: identity, concurrent edits, deletion tombstones,
conflict preservation/resolution, ordering/clock skew, module-version anchors,
attachment paths, interrupted exchange and backward compatibility.

A user folder is transport, not a merge algorithm. Do not copy an open
userdata.db as a synchronization design. Select a safe snapshot/exchange
protocol in a dedicated decision. Preserve the local/offline/no-account model.

- [ ] Restore onto a clean installation without losing text, highlights,
  anchors, settings included in the contract, or audio attachment references.
- [ ] Test two devices editing the same entry, edit versus delete, repeated
  import, stale snapshots and out-of-order exchange; no silent data loss.
- [ ] Test interrupted writes, partial/missing attachments and recovery from
  an invalid package. Repeating a completed exchange must not duplicate data.
- [ ] Define visible conflict handling and a rollback/recovery path before
  enabling automatic exchange. Never test destructive recovery on sole user data.
- [ ] Record web/native storage differences and supported platform scope.

## 6. Conditions for other roadmap tracks

| Track | Recommended next step / start condition | Not implied |
|---|---|---|
| Module v2 / lazy reading | Measure current compact v1 on heaviest realistic multi-module workload. Compare current SBZ, lazy-reading candidates A/C (OQ 47) and a bounded v2 prototype on the same inputs: peak/steady RAM, first/warm chapter, search correctness/operators, startup, transfer bytes and complexity. Use existing limits with headroom. | Old pre-compaction estimates do not establish today's gain; no automatic custom-index rewrite or v2 cancellation. |
| studybible-text | Follow ADR 0021: token/link model -> word shaping -> tier layout -> stage 2b CustomPainter. Use Hebrew niqqud/te'amim, Greek polytonic, mixed RTL/LTR, scale, partial highlights, selection and accessibility cases. | Custom GPU/rasterizer/texture only after measured frame-rate or placement limits; Flutter remains production shell. |
| Full RU Strong's | Preserve OQ 57 deferral. When resumed, coherent reviewed batches, source/provenance and translation status; include already translated keys as the owner required. | Partial UI coverage is not full lexicon completion. |
| Xrefs | Review existing conflict/weak-family queues and doctrine-sensitive links with source evidence before expanding coverage. | OQ 64 global index remains deferred; reconsider with semantic browse decision. |
| Themes / custom fonts | A bounded independent release when users request it; test contrast, unsupported glyphs, persistence and safe fallback. | Not a prerequisite for study features. |
| Plans / local reading statistics | Prioritize on recorded reader demand; define session/read semantics and privacy, avoid treating an opened chapter as proof of reading. | No remote analytics or new telemetry permission. |
| Audio Bibles / STT / own voice / SWORD | Keep existing roadmap; choose a concrete user need, source rights, supported device and bounded acceptance cases before starting. | No new model/backend downloads or training now. |
| Plugins / other corpora / iOS / Linux / web parity | Use demonstrated demand and platform prerequisites; state supported functionality per platform. Web is explicitly paused in the backlog with delayed full parity (ADR 0038) and does not gate native deliveries. | No requirement to complete every platform or generalization before the next useful release. |

## 7. Readiness, evidence and release checklist

Track each dimension separately; unknown is not done:

| Dimension | Evidence required |
|---|---|
| Data built | Artifact version/hash, sources and reproducible recipe |
| Code integrated | Actual supported entry point, scope and regression checks |
| Device verified | Build, device/OS, module set, scenarios, results and skips |
| Distribution cleared | Rights, attribution and owner reviews resolved |
| Published | Exact tag/build, channel/date and installable artifact |
| Available to users | Required module can actually be obtained/imported on the supported platform |
| User accepted | Observed task outcomes, failures and requested follow-up |

For each candidate record: problem/request, scope/non-goals, dependencies,
owner decision, baseline, frozen acceptance checks, evidence, failures/skips,
rollout/rollback and next action. Do not equate a built module or PASS on one
corpus with a finished user feature. Do not infer a single developer from git
author aliases or infer user adoption from GitHub stars/issues.

Release checks (planned, not implemented by this document):

- Existing scripts/ci.ps1; Flutter analyze and relevant Flutter tests with a
  small reproducible licensed fixture set. Missing required data must be reported
  as skipped/blocked, not interpreted as behavior verified. Improve the actual
  release gate in a separately authorized code/tooling change.
- Upgrade from published 1.1.2 (or the newer declared baseline): preserve notes,
  highlights, settings, reading positions and installed modules; test migration
  failure/recovery as well as a clean install. Back up user data first.
- Basic reading, literal search operators, navigation, note edits, import,
  comparison and TTS smoke checks appropriate to the changed scope. Include
  repeated/overlapping actions, partially completed operations and restarts.
- For Android local builds use arm64-v8a and check-apk-api.ps1 as AGENTS requires;
  do not confuse this with the existing multi-ABI publication process.
- Compare cold and warm performance and worst-case memory against existing
  requirements; record raw measurements, environment and final artifact.
- State native/web gaps explicitly. Keep documented safe degradation, but make
  failed optional layers diagnosable rather than indistinguishable from no data.
- Use real user task observations, not a new generic discovery phase: can they
  finish the feature's task without author coaching, and return to their work?

## 8. Planning and public documentation maintenance

Keep a short Next / After / Investigation / Owner decision queue atop the
local-only ROADMAP. Link this plan rather than copying all criteria there.
Record user reports centrally even when received privately; do not publish
messages or personal information without permission. GitHub Issues is an
available channel, not proof of whether feedback exists.

Public README should show install/F-Droid links, current release status, a few
user scenarios and module acquisition instructions, then developer build details.
Reconcile stale versions and historical versus current statuses before the next
release. No README release version is asserted from this older checkout alone.

Documentation is English-only going forward (owner instruction 2026-11-05).
Remove Russian Markdown mirrors only when their original exists and repair
language-switch/navigation links. Preserve Russian Bible/lexicon data, app
localization, source quotations and standalone documents without an original.
Historical non-English passages are not silently rewritten as new decisions;
any broader translation is separate work. ROADMAP remains local-only.
