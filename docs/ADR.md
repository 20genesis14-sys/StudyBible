# ADR.md — all architecture decision records in one file

Consolidated 2026-12-20 from `docs/adr/` (48 files). One entry per ADR:
number, date, title, the essence of the original in 1–3 lines, status.
The full original texts are archived outside the repository at
`/home/ged300/StudyBible-archive/docs-2026-12-20/adr/` (see
[HISTORY.md](HISTORY.md)).

References of the form "ADR 00NN" stay valid: every entry below has the
anchor `#adr-00NN` (e.g. [ADR 0047](ADR.md#adr-0047)).
This file is a summary of the originals, not a new decision; the binding
text is the archived original, decisions are also recorded in
[DECISIONS.md](DECISIONS.md).

Early ADRs (0001–0013) carry no date line in the original; their date is not
reconstructed here.

<a id="adr-0001"></a>
### ADR 0001 — Rust core, ports and adapters, replaceable UI

- **Date:** — · **Status:** accepted
- The domain lives only in `studybible-core`; the outside world (module
  storage, user database, index cache, speech; later repositories, network)
  is reached through ports, adapters stay outside the core. One thin UI binding,
  no JS and no webview on desktop/mobile. `std::fs` and `std::thread::sleep`
  are forbidden in the core (`crates/studybible-core/clippy.toml`).
  Note: the .NET migration (ADR 0045) keeps the same layering as a
  four-assembly solution.

<a id="adr-0002"></a>
### ADR 0002 — Code MIT OR Apache-2.0, texts separate

- **Date:** — · **Status:** accepted
- Code is MIT OR Apache-2.0, copyright holder "StudyBible contributors";
  there is no GPL in our code. Texts ship separately: a module carries its own
  licence and attribution in metadata and the app shows them. Dependency
  licences are checked by `cargo deny`; source texts and built modules are
  never committed to git (`STUDYBIBLE_DATA`); bundled-module statuses live in
  MODULE-LICENSES.md.

<a id="adr-0003"></a>
### ADR 0003 — Module = untrusted SQLite, FTS in cache

- **Date:** — · **Status:** accepted
- A module is our own SQLite format (text, markup, tokens, metadata) with no
  index inside. FTS5 lives in a local cache keyed by module content hash +
  tokenizer version. A module is opened read-only with
  `SQLITE_DBCONFIG_DEFENSIVE`, `trusted_schema=OFF` and a schema/format-version
  check, so the tokenizer can change after 1.0 without reissuing modules.

<a id="adr-0004"></a>
### ADR 0004 — Coordinates instead of a single anchor

- **Date:** — · **Status:** accepted (replaces "org verse + word range")
- Verse coordinate = (versification, OSIS book, chapter, verse, optional
  segment); original word = stable token id in a named edition; alignment links
  ids; a position in a translation = verse + character offset + check fragment;
  non-verse content has an element id. A user record stores module id/version,
  pointer type and always the verse coordinate; on module update it re-anchors
  by id map, then fragment, then the verse.

<a id="adr-0005"></a>
### ADR 0005 — Versifications, canon and book names as data

- **Date:** — · **Status:** accepted
- Versifications are Paratext data (MIT) cross-checked against TVTMS, mapping
  1→N, N→1, verse parts and "no correspondence"; Paratext/USFM ↔ OSIS codes are
  a data table. Data profiles hold canon (66 books per the owner's list, the
  rest marked non-canonical), names/abbreviations and book order; the module
  sets the default profile, the reference parser knows the profile.

<a id="adr-0006"></a>
### ADR 0006 — Normalization: NFC for translations, originals as in the source

- **Date:** — · **Status:** accepted
- Translations are stored in NFC, originals as in the source; normalization
  applies only to search keys. Levels are named explicitly (Russian: case,
  ё=е, stress marks, pre-reform letters; Hebrew: te'amim, vowel points, final
  letters, maqqef; Greek: case, accents/breathings, final sigma, iota subscript).
  Originals are searched by lemma, Strong's and morphology, without stemming.

<a id="adr-0007"></a>
### ADR 0007 — Reading stream in the module format

- **Date:** — · **Status:** accepted
- A chapter is a sequence of blocks (paragraph, poetry with levels, section
  heading) and inline spans (verse marker, added words, words of Jesus, God's
  name, footnote callout, reference). The listed USFM subset survives
  round-trip conversion; the markup layer is separate from the token layer;
  the 1.0 freeze allows only optional new tables, no breaking changes.

<a id="adr-0008"></a>
### ADR 0008 — User data on device only

- **Date:** — · **Status:** accepted (addendum 2026-10-08, schema 2)
- Data is stored on the device only, no telemetry. Transfer is a zip export and
  import: JSON is the source of truth with a schema version, Markdown is
  export-only. A record has uuid, updated_at, device_id and a revision number;
  deletion is a tombstone; ties are deterministic; a note-edit conflict keeps
  both versions. After 1.0 — sync through a folder chosen by the user.
  The 2026-10-08 addendum raised userdata to schema 2 (`vrs`, `module_ver`,
  `context`).

<a id="adr-0009"></a>
### ADR 0009 — Extensions: narrow API v1

- **Date:** — · **Status:** accepted
- API v1 gives plugins data access, a batched output pipeline (per chapter or
  screen) and UI extension points where the app draws. Canvas and a plugin's own
  UI are after 1.0; a full UI replacement is an alternative frontend, not a
  plugin. SemVer and permissions; executable plugins are not promised on iOS.
  The API v1 specification is written in English as well.

<a id="adr-0010"></a>
### ADR 0010 — Voice and accessibility

- **Date:** — · **Status:** accepted
- Screen-reader support is a requirement for the very first text widget (Alpha 1)
  and a UI selection criterion: a verse is a node with number and language,
  keyboard navigation. Read-aloud is Russian and English only, through the
  "Speech" port and system synthesizers (`tts` crate); the core prepares the
  text (what to read, numbers and references as words, stress marks, per-verse
  fragments). Ancient languages are not voiced; offline neural synthesis and
  audio Bibles are after 1.0.

<a id="adr-0011"></a>
### ADR 0011 — Web last, web-ready foundation, local CI

- **Date:** — · **Status:** accepted
- The web is finished and tested at the very end; for now only the foundation:
  a core without `std::fs` and blocking, plus a `wasm32-unknown-unknown` compile
  check. CI is the local script `scripts/ci.ps1` (fmt, clippy, test, wasm32
  check, cargo-deny); Android/iOS builds join at Beta. See ADR 0038 for the
  later move of Web to the backlog.

<a id="adr-0012"></a>
### ADR 0012 — UI is chosen by a pilot screen

- **Date:** — · **Status:** accepted, choice not made (superseded by ADR 0013)
- The UI technology is chosen by a pilot screen (chapter with paragraphs,
  poetry, heading, footnote, words of Jesus; mouse/keyboard selection; mixed
  Hebrew and Russian; word tap; virtualized book; two synchronized panes;
  screen reader; OS font scale) judged on measurable requirements,
  accessibility, bidi, localization and licence. Until the choice is made,
  plugins do not draw their own UI.

<a id="adr-0013"></a>
### ADR 0013 — UI: Flutter, pilot-screen design system

- **Date:** 2026-10-05 · **Status:** accepted (UI choice — Flutter)
- UI is Flutter, bound to the core through `flutter_rust_bridge` (thin); the
  approved pilot-screen decisions become the application: continuous canon
  grid in two blocks, chapter grid, chapter paging by swipe and ← → with an
  "End of X → Y" banner, 10 book groups with a signature colour, and the
  bottom menu and markers defined by the prototype. Applies to the shipped
  v1.x Flutter app; the .NET migration selects AwAUI instead (ADR 0045).

<a id="adr-0014"></a>
### ADR 0014 — UI as data: Workspace → Pane → Layer

- **Date:** 2026-10-05 · **Status:** accepted
- The UI is described by JSON in userdata: Workspace layout single | split | tabs;
  panes (reader, lexicon, notes, search, commentary, plugin:id) with source
  module, link_group and a layer stack (text, second_translation, interlinear,
  footnotes, xrefs, strongs, apparatus, notes) with options. A phone shows one
  pane plus bottom sheets, tablet/desktop show panes side by side; presets
  "Reading", "Study", "Comparison"; layers are plugin extension points.

<a id="adr-0015"></a>
### ADR 0015 — Visual language "book and vermilion", "Reading" and "Study" modes

- **Date:** 2026-10-05 · **Status:** accepted, per the local design-review mockups
- Warm paper, ink and one accent — vermilion — reserved for navigation and the
  active state; chapter number as a vermilion initial, verse numbers in small
  superscript. A single "Reading / Study" toggle in the top bar: Reading is
  clean text with hidden markers, Study is a verse per line with margin marks,
  footnote letters and the rest per the layers. A "Layers" sheet toggles
  footnotes, cross-references, Strong's numbers, second translation and
  interlinear; the bottom reading bar has four monochrome buttons.

<a id="adr-0016"></a>
### ADR 0016 — Optional module format extensions (before the 1.0 freeze)

- **Date:** 2026-10-05 · **Status:** accepted
- All extensions are optional and never go into `required`: a v1 module without
  them stays valid and an old app skips unknown tables. `meta.kind`
  (bible, interlinear, commentary, dictionary, layer, critical) and
  `meta.features` drive the Layers sheet instead of a code table; the
  `tokens` table holds original words; a foreign-format mapping is defined;
  the compact v1 schema revision (`book_id`, single verse text, span slices)
  was introduced before the freeze; the `SBZ1` container is described here
  (ADR 0048 adds `SBZ2`).

<a id="adr-0017"></a>
### ADR 0017 — Voice engine: backends, neural synthesis, voice packages

- **Date:** 2026-10-06 · **Status:** accepted
- `VoiceBackend` is a narrow interface in the UI layer (adapter, not domain):
  `available`, `prepare`, `speak`, `pause`/`resume`/`stop`, optional per-word
  mark stream. `ReaderTtsService` keeps the verse queue, media session and
  verse highlighting — only "who speaks" changes. Backends: `system`
  (flutter_tts, all platforms), `neural` (sherpa_onnx VITS/Piper models on
  native platforms, web falls back to system), and a `file` stub for audio
  Bibles.

<a id="adr-0018"></a>
### ADR 0018 — module format v2 (after the 1.0 release, no deadlines)

- **Date:** 2026-10-07 · **Status:** long-range roadmap; not implemented before 1.0
- v2 is a **reading format**: SQLite stays the build/authoring and debugging
  format, and a native/wasm `studybible-core` reads v2 with one implementation
  on all platforms. Estimated whole-module size ~5 MB against 47 MB `.sb` and
  ~10 MB `.sbz` (raw verse text 6.0 MB → ~1.0 MB zstd, ~1.4 MB in 64 KB
  blocks); RAM: mmap plus on-demand block unpacking, working set 5–15 MB.

<a id="adr-0019"></a>
### ADR 0019 — Navigation: workspace, position stack, panes

- **Date:** 2026-10-12 · **Status:** accepted
- Logic ownership: the app owns the TTS voice engine (one per process), the
  full history journal and the loaded-module cache; the `ReaderWorkspace` (a
  data object outside the widget tree) owns the position stack and the pane
  list; a pane is a view of a position with no stack, history or services of
  its own. The reading screen is only a window into the workspace; a second
  workspace is allowed only for a second OS window.

<a id="adr-0020"></a>
### ADR 0020 — Contribution registry and extension engine

- **Date:** 2026-10-12 · **Status:** accepted
- `ContributionRegistry` with `register(typeId, descriptor)` and
  `resolve(typeId)`; a descriptor has `id` (immutable after publication,
  the SMAPI rule), `kind` (layer | pane | action | preset), `title`,
  `requires`, `order` and `builder`. Our own features are the first
  contributions, so the renderer iterates resolved layers instead of a switch
  over types.

<a id="adr-0021"></a>
### ADR 0021 — Our own text system `studybible-text` (post-1.0 track)

- **Date:** 2026-10-12 · **Status:** accepted as a development direction after 1.0
- A Rust library with five layers, three of them ours: a ready-made shaper
  (HarfBuzz or harfrust — one shaper on all platforms, no home-grown shaper),
  a **tier composer** of our own that aligns tiers by word anchors, and the
  layout/rendering above. Stage 2b is gated on a `CustomPainter` experiment.

<a id="adr-0022"></a>
### ADR 0022 — Packed blob storage for spans/tokens/alignment inside .sb

- **Date:** 2026-10-10 · **Status:** accepted
- Three optional tables hold varint-packed payloads: `span_pack(book_id,
  chapter, block, blob)` for all `t` spans of a block in `seq` order,
  `token_pack(book_id, chapter, verse, blob)` for a verse's tokens and
  `align_pack(book_id, chapter, verse, blob)` for `token_seq → (block, span)`
  triples. Encoding is LEB128 varints plus a per-blob string pool; packed
  storage requires a `pack`-capable reader.

<a id="adr-0023"></a>
### ADR 0023 — Cross-references as a shared layer module

- **Date:** 2026-10-10 · **Status:** accepted
- `openbible-xrefs` is a `.sb` with `kind="layer"`, `features="xrefs"` and no text
  of its own; links are ordinary `x` spans storing language-neutral OSIS
  references, labels are localized by the book-name profile at display time.
  When an enabled module has no `x` spans of its own, `chapter_doc` injects the
  layer's links as `Note{x}` spans at the end of each verse (setting
  `xrefLayer`, default on); modules with their own `x` spans keep them.

<a id="adr-0024"></a>
### ADR 0024 — The Tree of Knowledge — the `knowledge.sb` module

- **Date:** 2026-10-12 · **Status:** design accepted; stage 1 built 2026-10-13..14 (`knowledge.sb` v0.2.0 on ACAI + TIPNR)
- `knowledge.sb` is one shared `.sb` with `meta.kind="knowledge"`, no books or
  verse text, attached optionally. Its schema has per-v1 optional tables:
  `entities` (type person/place/…, names, Strong's, description, article,
  image, source), `entity_names` per language, plus hierarchy and layout
  tables, so profile cards and the knowledge layer can be built on it.

<a id="adr-0025"></a>
### ADR 0025 — Extended Strong's lexicon, original-language base layer, interlinears and tagging layers

- **Date:** 2026-10-13 · **Status:** accepted; implementation not started at that date
- Fixes the module set (all format v1, optional tables): `strongs-step`
  universal lexicon and localized overlays, `step-orig` original-language base
  layer (TAHOT/TAGNT), per-language interlinears, `<target>-strongs` tagging
  layers of one translation and optional `lsj`. Lexicon key is dStrong
  (`H5414H`); licences CC BY 4.0, CC BY-NC where TTESV was an input.

<a id="adr-0026"></a>
### ADR 0026 — Word-anchored annotation layers (BAB marks and similar)

- **Date:** 2026-10-15 · **Status:** accepted; table implemented in `engbsb-bab.sb`
- A generic `annotations` table inside a layer `.sb` (one layer per annotation
  corpus; first instance `engbsb-bab`): book/chapter/verse + `word` (w1 index,
  -1 = verse-level mark), `wlen`, `kind`, `text` payload, normalized `target`
  (dStrong or reference list), `conf` 0–10 and `flags`.

<a id="adr-0027"></a>
### ADR 0027 — rusb module + reseated Aquifer alignments

- **Date:** 2026-10-15 · **Status:** accepted
- `rusb.sb` (66 books, `rsc`, CC0) is a separate module: the modernized Synodal
  edition next to classical `russyn`. `rusb-strongs.sb` is built by **reseat**:
  trust the source-side groupings and re-assign each target word among the
  verse's w1 tokens by `priors_ru`; records without a lexical candidate are
  dropped. Result: 194,512 links, 96.44 % agreement with `russyn-strongs`.

<a id="adr-0028"></a>
### ADR 0028 — rusb-strongs: consensus arbitration between Aquifer reseat and russyn

- **Date:** 2026-10-16 · **Status:** accepted
- `adjudicate_rusb.py` builds the deployed layer as a consensus of the two
  independent alignments on identical verses: agreement gives the union of
  dStrong codes at `conf 10`; disjoint positions are arbitrated by weighted
  evidence (priors, POS compatibility, FUNC_RU agreement, an un-moved-Aquifer
  penalty, prior frequency). Outcome: Aquifer wins 2,948, russyn 1,754,
  tie 1,005.

<a id="adr-0029"></a>
### ADR 0029 — Alignment quality framework: findings applied across layers

- **Date:** 2026-10-16 · **Status:** accepted
- Turns the rusb work into a repeatable quality framework — review queue,
  verdicts, `extra-ds`/`tr-var` marks and per-edition corpus buckets — and
  applies it in order: `russyn-strongs` v2 patch pass (verdict L replaced by the
  Aquifer code with `patched-by-aq`, unreviewed winners patched at conf 8,
  verdict N dropped) and the other layers after it.

<a id="adr-0030"></a>
### ADR 0030 — Chapter render cache and chrome notifiers

- **Date:** 2026-10-18 · **Status:** accepted
- `ChapterLineCache` caches built widgets per key (verse lines, paragraph
  blocks, interleaved rows, second lines, interlinear pair lines, peek pages)
  and clears on a render-signature change or user-record reload. A line is
  *dynamic* when it contains the selected or read-aloud verse and is built past
  the cache; chrome updates go through notifiers, TTS ticks are routed.

<a id="adr-0031"></a>
### ADR 0031 — Agent harness improvement loop

- **Date:** 2026-10-18 · **Status:** accepted
- Adopts the four-step loop propose → probe → compare → compose for every
  harness change (owner document AGENT-HARNESS.md); BUGS.md entries the agent
  could have prevented carry a `harness-gap:` line. The mechanical layer
  `scripts/check-agent-rules.ps1` runs in `ci.ps1`, first rule NAV-1
  (reading-screen route exits only via the named semantics); behavioral
  candidates run through the `evals/tasks/` suite.

<a id="adr-0032"></a>
### ADR 0032 — Thin functional index (`step-orig-idx`) and semantic search (`semantic-vec`) modules

- **Date:** 2026-10-19 · **Status:** accepted; implementation started the same day
- Two derived modules, both `kind='layer'` with `features` `x-orig-idx` and
  `x-semantic`, base tables empty and `meta.required` empty. `step-orig-idx`
  keys rows by (book, chapter, verse), keeps the STEP word number verbatim and
  resolves postings through dense token ordinals; `semantic-vec` numbers verses
  densely with an internal mapping (local ids never leave the module).
  Boundaries fixed by the owner: `semantic-vec` steps 1–7 only — no
  distillation, no runtime models, no UI; teacher encoder
  `intfloat/multilingual-e5-large`.

<a id="adr-0033"></a>
### ADR 0033 — post-release planning evidence and English-only documentation

- **Date:** 2026-11-05 · **Status:** documentation policy accepted by owner; delivery sequence proposed
- Keeps a detailed working proposal (POST-RELEASE-PLAN, now archived), linked
  from SPEC, DECISIONS, OPEN-QUESTIONS and the local ROADMAP; existing accepted
  decisions and deferrals stay binding. Proposed order: comparison/panes,
  knowledge cards, thematic-search pilot, synchronization; the owner still
  selects actual scope, and the ADR authorizes no implementation or release
  commitment. Documentation is English-only from here on.

<a id="adr-0034"></a>
### ADR 0034 — complete comparison using existing reader panes

- **Date:** 2026-11-10 · **Status:** accepted for implementation by owner
- Uses the existing ReaderPaneController pair, workspace model and shared
  services as the single interactive comparison architecture; the old fixed
  width comparison column is not re-enabled. Two logical panes: side by side
  when space permits, one visible pane with a selector on narrow screens,
  both positions preserved. Mapped visible-verse synchronization replaces
  percentage following, with explicit range/no-match state and latest-request
  validation; interleaved comparison stays separate.

<a id="adr-0035"></a>
### ADR 0035 — original-index occurrences on web

- **Date:** 2026-11-10 · **Status:** accepted for implementation by owner
- Reads the existing `step-orig-idx` SQLite/SBZ artifact lazily through the web
  SQLite connection and the shared module loader — no on-device model, no new
  format. Decodes bounded unsigned delta-varints, resolves token ordinals
  through `idx_off`, deduplicates source verses before applying the requested
  offset/limit, supports strong, lemma, morph, sns and eid with exact dictionary
  keys, converts `eng` coordinates to the open translation.

<a id="adr-0036"></a>
### ADR 0036 — development-only Cargo fork

- **Date:** 2026-11-10 · **Status:** accepted by owner
- Ordinary `cargo`, rustup toolchain binaries, CI, Flutter hooks and
  release/F-Droid commands stay official; no proxy replacement and no fork
  directory on PATH. `scripts/cargo-dev.ps1` provides explicit development
  commands, reached by a `cargo-dev.cmd` launcher in the official Cargo bin;
  the checksum-verified Windows fork 0.102.0-9 is pinned by binary hash.

<a id="adr-0037"></a>
### ADR 0037 — reader navigation intent and viewport repairs

- **Date:** 2026-11-10 · **Status:** accepted by owner
- Implements PLAN-READER-AUDIT-REPAIRS (archived): an explicit incoming position
  wins over saved focus, the initial verse is only an initialization seed,
  navigation uses measured viewport-relative geometry, Book feed anchors are
  chapter-qualified, split clearance has one owner, and wide/compact headers
  keep module and passage identity. Existing pane models and lazy rendering
  stay.

<a id="adr-0038"></a>
### ADR 0038 — Web target moved to backlog with delayed full parity

- **Date:** 2026-11-19 · **Status:** accepted by owner
- Pauses active Web development, porting and release-gating maintenance and
  moves Web to the backlog: full parity with native remains the long-term goal,
  delivered with a deliberate lag when the owner resumes the track. New
  features, reader repairs and native releases are not gated on Web bridge
  ports or browser runs; the `wasm32` core check and existing Web code stay.

<a id="adr-0039"></a>
### ADR 0039 — bounded disk cache for unpacked `.sbz` modules

- **Date:** 2026-11-19 · **Status:** accepted for implementation (owner-authorized)
- `.sbz` stays the installed and transport artifact; on native open the bridge
  streams decompression into `<module dir>/.sbcache/<stem>-<key>.sb` and opens
  it read-only with `PRAGMA mmap_size` (64 MiB cap per connection), so pages
  load on demand instead of being copied into the heap. Key = first 128 bits of
  BLAKE3 over the whole `.sbz`; SBZ1 magic, codec and the 1 GiB unpack limit
  still apply. Default budget 400 MiB with a persisted manual 100–2000 MiB
  setting (owner amendment: 400 MiB default, manual size in native Settings).
- **Update 2026-12-24 (OQ 158, merged into `dev` at `389c766`):** eviction is
  cross-process safe among updated .NET processes. A best-effort per-directory `.sb-lock`
  gate (`FileShare.None`, never deleted so concurrent processes lock the same inode, plus
  striped in-process locks) and per-open pending markers
  `<stem>-<key>.sb.pending.<pid>.<startTicks>.<guid32>` — all state in the name, published
  by atomic rename, written before the `.sb` is published or a cached hit is used, cleared
  by `ModuleReader.Open` in a `finally` after the SQLite open. `Evict` checks a `MarkerSet` index
  built from its initial listing and refreshed with one `*.pending.*` enumeration on a
  directory-stamp change or every 16 deletes (never once per delete; `_degraded`
  conservative on enumeration failure; `IsMarkerShaped`), so live markers are checked
  immediately before every deletion regardless of holding the gate (ordinal prefix match,
  case-insensitive on Windows, `TryResolveTemp` for stale temp shape), liveness is PID + process start time, dead writers are
  collected and uninspectable writers are kept up to `MarkerGcSeconds` (3600 s), with no
  timeout on a live reader; marker creation is best-effort, so a read-only or full
  directory falls back to the pre-fix unprotected caching. Corrupt cached bytes are
  invalidated via a retained pre-open handle fingerprint
  (`OpenForFingerprint`/`TryFingerprint`/`InvalidateCorrupt`), so a sibling's fresh
  replacement is preserved. **Limitation:** cooperative
  among updated .NET processes only — Rust `crates/studybible-store/src/cache.rs` and
  pre-fix .NET processes write no markers and must not share a `.sbcache` directory with
  this implementation; Rust parity is a separate follow-up card. The cache key is BLAKE3 as
  recorded above (single pure-managed hash, ADR 0047; SHA-256 read-compatible
  legacy). Details:
  DECISIONS.md "ModuleCache cross-process eviction race fixed (OQ 158, 2026-12-24)".

<a id="adr-0040"></a>
### ADR 0040 — folder sync through immutable event batches

- **Date:** 2026-12-13 · **Status:** accepted by owner as the synchronization direction (OQ 69)
- Synchronization goes through immutable event batches in a user-chosen folder
  rather than copying a live database. Implementation starts only after
  backup/transfer is complete, and the design gates — membership/retirement,
  payload limits, portable-settings scope, provider compatibility,
  encryption/key management, compaction — must be settled before implementation.

<a id="adr-0041"></a>
### ADR 0041 — authorized next-cycle execution and evidence boundaries

- **Date:** 2026-11-19 · **Status:** accepted by owner
- The owner authorized execution of PLAN-NEXT-CYCLE (archived) and useful
  parallel subagents; M1 is the first implementation step, with P1 inventory and
  P2 migration/restore tests plus a proposed sync ADR allowed alongside. The
  coordinator alone edits shared decision documents and stages commits; builds
  and measurements run serially; existing scratch artifacts are preserved.

<a id="adr-0042"></a>
### ADR 0042 — small critical test suite

- **Date:** 2026-11-19 · **Status:** accepted by owner
- Keeps about 20 % of the tests (target ~45 Flutter, ~55 Rust) and deletes the
  rest, since git history keeps them. A test stays only when a regression would
  be expensive and hard to notice: user-data loss or corruption, verse mapping
  between versifications, untrusted module/archive input, the disk cache,
  reader route exits and linked panes, core search, one key path per converter
  and CLI pack/check. Benchmarks are not tests.

<a id="adr-0043"></a>
### ADR 0043 — fast development builds and checks

- **Date:** 2026-11-19 · **Status:** accepted by owner
- Development/test profile only: `[profile.dev] debug = "line-tables-only"`
  (relink 16.2 → 12.4 s); release profile, release APKs, the F-Droid recipe and
  reproducibility are untouched. No empty test targets (`test = false`,
  `doctest = false`), one integration-test binary per crate
  (`tests/it/main.rs`), and Flutter tests that boot the real reader are split.

<a id="adr-0044"></a>
### ADR 0044 — light topical search pilot UI (F1 pilot)

- **Date:** 2026-12-13 · **Status:** pilot approved by owner (F1 "light topical search")
- The pilot reuses the engine as-is: no Rust or FRB API change, no dense-vector
  work, no new index build; the dense `semantic-vec.sbz` module is
  developer-local for the pilot and the vector-free `topic-idx` index remains
  future work. Entry point is a "Topic" mode toggle inside Search (a
  SegmentedButton under the query field), not a new navigation tab.

<a id="adr-0045"></a>
### ADR 0045 — .NET 11 + NativeAOT + AwAUI migration: Stage 1 pilot accepted

- **Date:** 2026-12-19 · **Status:** accepted by owner
- The migration to .NET 11 + NativeAOT + AwAUI continues on top of the Stage 1
  pilot; branch `mito/net-core` is merged into `dev` locally (merge commit
  `c460dba`, 31 pilot commits plus the Russian report translation), nothing
  pushed. The architecture stays variant 1: a four-assembly modular monolith
  (`StudyBible.Core`, `StudyBible.Data`, `StudyBible.App`,
  `StudyBible.UI.AwAUI`) plus thin hosts, `ContributionRegistry` and
  `ChapterDataPipeline`.

<a id="adr-0046"></a>
### ADR 0046 — .NET search boundary: narrow ISearchEngine port in Core, FTS adapter in Data

- **Date:** 2026-12-20 · **Status:** accepted for Stage 2 milestone M5
- Core gets a narrow port `ISearchEngine { IReadOnlyList<SearchHit> Search(string
  query, int limit) }` with the Core contract `SearchHit(Book, Chapter, Verse,
  Snippet)`; the adapter `StudyBible.Data.FtsSearchEngine` is constructed with a
  live `ModuleReader` and delegates to the already proven `FtsSearch.Search`.
  The scan oracle stays explicit test and tool code outside the port.

<a id="adr-0047"></a>
### ADR 0047 — Pure managed BLAKE3 as the single hash for new .NET formats

- **Date:** 2026-12-20 · **Status:** accepted — final
- BLAKE3 is implemented as pure managed `StudyBible.Core.Blake3Hasher` written
  from the public specification (hash, keyed hash, derive_key, streaming, XOF),
  proven against the official upstream test vectors, and is the single hash for
  all new and internal .NET formats (cache keys, content addressing, SBZ2 and
  future formats) with no native dependency. SHA-256 stays read-compatible
  legacy; xxHash3/HighwayHash and the Blake3.NET native wrapper are rejected;
  Rust `.sbcache` parity is not required and keyed publisher MAC is designed
  for but not yet enabled.

<a id="adr-0048"></a>
### ADR 0048 — SBZ2 container format and the .NET repack tool

- **Date:** 2026-12-20 · **Status:** accepted — final
- SBZ2 adds integrity to the transfer container: a fixed 40-byte header with
  magic `SBZ2`, codec id, flags (bit0 = keyed publisher MAC, rest reserved
  zero), reserved bytes and a 32-byte BLAKE3 digest of the uncompressed `.sb`
  payload, then the compressed payload. Magic selects the format — `SBZ1`
  (legacy, unverified) or `SBZ2` (verified), never by guessing. Rust/Flutter
  stay frozen on SBZ1; existing modules are repacked, not rebuilt, with the
  repack tool and headless `repack` command.

<a id="adr-0049"></a>
### ADR 0049 — Reader app host: windowed AwAUI app with a config-mode router shell

- **Date:** 2026-12-20 · **Status:** accepted — provisional for Stage 3
- `StudyBible.AppHost` is the reader application: `AwAppBuilder` + the
  `AwAUI.Desktop.Linux` backend for the window, `AwAUI.Router` in config mode
  (`Router.Create` + `RouterView`) for navigation, embedded ttf faces through
  `FontCollection` + `DefaultTextEngine`, and the Fluent theme switched at
  runtime with `FluentTheme.SetVariant`. No `.awaui` markup and no
  `AwAUI.Mvvm` string bindings: state is `State<T>`/`Computed<T>` only, which
  is what survives NativeAOT trimming.
- The route table follows the design-line navigation contract: `/home`,
  `/books`, `/books/{book}`, `/read/{book}/{chapter}` with the translation in
  the `translation` query parameter, `/settings`, `/modules`; a deep link and a
  history entry fully describe a screen. The hierarchical "up" table is a
  contract placeholder (`StudyBibleRoutes.UpLocation`): chapter → book → books →
  home, settings/library → reading; the header arrow that calls it arrives with
  the real screens (M3/M4). History navigation is live for the keyboard only:
  `AppShell` captures `Alt+Left` at the window root
  (`UIRoot.Input.PreviewKeyDown`) and calls `Router.GoBackAsync`.
  `Router` 0.2.26 exposes no forward-navigation API, so `Alt+Right` is not
  wired, and the platform back-key service stays unused while the AwAUI
  backends carry `IBackButtonService.BackRequested` as a TODO.
- The app ships its own fonts (Literata regular/italic/W700, Gentium Book Plus
  regular/bold, one weight of Noto Serif Hebrew) as embedded ttf resources;
  variable `*-VF` files stay out of the binary and WOFF is not supported by the
  AwAUI text stack.
- The Android host is a separate composition of the same shell: `AwAUI.Android`
  targets `net10.0-android36.0` only, so it cannot be referenced from the
  `net11.0` desktop project (open question 88).

<a id="adr-0050"></a>
### ADR 0050 — Reader MVP on AwAUI: Stage 3 outcome and the decisions it settled

- **Date:** 2026-12-21 · **Status:** accepted — Stage 3 Exit record (details and numbers in
  [DECISIONS.md](DECISIONS.md), "Migration Stage 3 — Exit")
- The reader application stays the AwAUI windowed host of ADR 0049 (one shell, two hosts:
  `StudyBible.AppHost` on `AwAUI.Desktop.Linux`, `StudyBible.AppHost.Android` on
  `AwAUI.Android` compiling the same shell sources) and the Stage 3 screens are now real:
  Home, Books, Chapters, Reading (virtualized verse feed, chapter swipe, Reading/Study), the
  Study panel, the interlinear, Library with module import, Settings. The engine-facing data
  layer of ADR 0046/0047/0048 is used unchanged; no Stage 3 milestone changed Core, Data or App.
- **Interlinear inside the AwAUI text stack.** The reading flow is `Text` nodes, but the
  interlinear verse is a `DrawingSurface` per row: the composer's layout
  (`TierComposer` / `InterlinearLayout`, shaped through the one `ITextShaper` with the
  embedded Literata, Noto Serif Hebrew and Gentium Book Plus faces) is painted by
  `InterlinearPainters`, kept across rebuilds, and tap hit-testing goes through
  `InterlinearPainter.TapFromRoot` from `DrawingSurface.OnClick` (AwAUI 0.2.26 raises
  `OnTap` for touch only). The alternative — text nodes per word column — was rejected because
  AwAUI 0.2.26 lays block children one per line and has no word-cell layout. A word card,
  selection highlight, pan swipe over the drawn rows and a fault fallback to plain verse text
  are part of the same decision.
- **One settings document, one write path.** Reader settings remain the canonical
  `ui_settings` JSON in `userdata.db` meta (`ReaderSettings`), written only through
  `ReaderSession.Save`; `AppSettings` cells and `SettingsRevision` mirror it for live
  repaint. Stage 3 kept the schema minimal: it added `interlinearModule` only. The reading
  font (`readingFont`, OQ 96) and the parallel-module pick (`compareModule`, OQ 97) and a
  persisted interlinear switch (OQ 109) are deliberately left out and recorded as open, not
  half-shipped.
- **Module import through the platform picker.** The Library screen uses
  `UIRoot.StorageProvider.OpenFileAsync` (AwAUI's own picker: zenity/kdialog on X11, the
  Android document picker on the phone) and stages the chosen file through
  `StorageFile.OpenReadAsync` into `inbox/`, validates it, moves replaced files to
  `trash/` and rescans the catalog. No inbox-folder fallback UI, no second import path.
  Desktop is proven live; on PKJ110 the dialog opens at the Stage 3 Exit pass (the import button
  launches the system document picker and Back returns), the import through it stays open
  (OQ 106).
- **Budgets and the Exit boundary.** Stage 3 Exit is proven on linux-x64 with the DoD numbers
  in DECISIONS: chapter open median 12.38 ms (budget 50 ms), cold start median 50.7 ms (budget
  1 s), memory 51.4 MiB PSS / 61.7 MiB RSS with one translation (budget 150 MB), and the
  search backend measured at `ISearchEngine` (embedded-FTS 0.7–3.7 ms warm; scan path
  62.7–119.4 ms warm on a full translation with a first call of 229.3 ms, so the scan path
  stays a known over-budget tail, OQ 73). The PKJ110 half of the Exit was run in the attached
  pass of 2026-12-21: the APK built from `dev` force-closed on launch because the Android host
  never called `ReaderSession.Start` (only the desktop `Program.Main` did), so `MainActivity`
  now starts the session once per process before the lifetime attaches (commit `839626a`,
  Android host only; APK 24 457 878 B, 0 IL warnings). With that APK on PKJ110 the screens draw
  and navigate by touch (Home, Books, Chapters, Reading, Study panel, interlinear Hebrew and
  Greek with word cards, Library, Settings), cold start is 161 ms median, PSS with one
  translation is 123.3 MiB median, the interlinear scroll presents at 120.5 fps median frame
  cadence, and the picker dialog opens. Stated as bounds, not claims: chapter open on the phone
  is only bounded at ≲0.5 s by the `screencap` round trip and the interlinear first paint by one
  `screencap` (407 ms / 436.5 ms over all four trials, 422 / 416 ms after discarding the first as
  warm-up) — the linux-x64 pixel probe remains the 50 ms budget proof.
