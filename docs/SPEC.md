# StudyBible specification

This file is the specification: the table of contents below plus the normative
sections 05 (module format v1, Russian and English editions) and 06 (user data)
inlined at the end. Decisions are recorded in [DECISIONS.md](DECISIONS.md),
their one-to-three-line summaries in [ADR.md](ADR.md) (originals archived, see
[HISTORY.md](HISTORY.md)).

## Core documents

- [ROADMAP.md](ROADMAP.md) — live plan and work progress (local only, not committed).
- [DECISIONS.md](DECISIONS.md) — accepted decisions (source of truth).
- [OPEN-QUESTIONS.md](OPEN-QUESTIONS.md) — open questions and their resolutions.
- [BUGS.md](BUGS.md) — log of fixed bugs and flaws.
- [MODULE-LICENSES.md](MODULE-LICENSES.md) — licences and bundling status of modules.
- [BUILD.md](BUILD.md) — toolchains, environment layout, build and test recipes, branching.
- [AGENT-HARNESS.md](AGENT-HARNESS.md) — agent-harness improvement loop
  (propose → probe → compare → compose) and the eval task suite (`evals/`).
- [ADR.md](ADR.md) — all 48 ADRs in one file (number, date, title, essence, status).
- [HISTORY.md](HISTORY.md) — what was documented before and where the archive is.

## Sections

| № | Section | Current location | Status |
|---|---|---|---|
| 01 | Vision | DECISIONS: "Goals", "Principles" | approved |
| 02 | Requirements | DECISIONS: "Measurable requirements" | approved |
| 03 | Architecture | DECISIONS: "Platforms and technologies", "Web moved to backlog…"; ADR 0001, 0011, 0038; ADR 0045 (.NET 11 + NativeAOT + AwAUI) | Flutter + Rust is the shipped app; the .NET port is under way (Stage 2 done 2026-12-20) |
| 04 | Data model and coordinates | DECISIONS: "Data and modules"; ADR 0004, 0005, 0006 | implemented |
| 05 | Module format | [§05 below](SPEC.md#section-05) ([English](SPEC.md#05en)); DECISIONS: "Module format v1"; ADR 0003, 0007, 0016, 0022 | v1 schema implemented; compact revision (`book_id`, single verse text, span slices); semantics C-1…C-20 fixed 2026-10-12; ADR 0048 adds the SBZ2 container |
| 06 | User data | [§06 below](SPEC.md#section-06); DECISIONS: "Synchronization"; ADR 0008, 0040 | schema 4 implemented in Flutter/Rust and ported to .NET Stage 2 (M3/M4) |
| 07 | Search | DECISIONS: "Search", "Own study Bible…"; ADR 0003, 0006, 0025, 0046 | exact form + query operators in FTS5; `.NET` `ISearchEngine` port done in Stage 2; two-tier lemmatized search (target lemma + original `dStrong` via tagging layer) — post-1.0 |
| 08 | Originals and interlinear | DECISIONS: "Data for reading and study", "Extended Strong's lexicon…", "Own study Bible…"; ADR 0024, 0025, 0032 | decisions recorded; extended Strong's / interlinear / tagging / `knowledge.sb` v0.1.0 (ACAI) plan approved 2026-10-13..14; `step-orig-idx` and `semantic-vec` built |
| 09 | Extensions | DECISIONS: "Extensions"; ADR 0009, 0020 | normative form by 1.0 |
| 10 | Network, repositories, AI | DECISIONS: "Network, repositories, AI" | post-1.0 |
| 11 | Converter | DECISIONS: "Converter"; ADR 0016 | inputs USFM, OSIS, Zefania, MyBible, BibleQuote, TSV |
| 12 | Interface | DECISIONS: "Interface"; ADR 0012–0015, 0019, 0030, 0034, 0037 | Flutter + pilot-screen design system (shipped v1.x); the .NET app uses AwAUI (ADR 0045) |
| 13 | Sources and licenses | DECISIONS: "Licenses", "Data for reading and study"; [MODULE-LICENSES.md](MODULE-LICENSES.md); ADR 0002 | texts and modules outside git, `STUDYBIBLE_DATA` directory |
| 14 | Voice and accessibility | DECISIONS: "Voice and accessibility"; ADR 0010, 0017 | per-verse TTS, media session; voice engine implemented (system/neural backends, RUAccent, packages); audio Bibles — after 1.0 |

## ADRs

All 48 ADRs are consolidated in [ADR.md](ADR.md): number, date, title, the
essence of the original in 1–3 lines, status. Each entry carries the anchor
`#adr-00NN`, so references like "ADR 0048" resolve to [ADR.md#adr-0048](ADR.md#adr-0048).
The original per-file texts are archived outside the repository
(`/home/ged300/StudyBible-archive/docs-2026-12-20/adr/`).

<a id="section-05"></a>
## 05. Module format v1

[English full spec](SPEC.md#05en)

Status: implemented in `crates/studybible-store` (MVP 2).
**Pre-freeze** mode (decision of 2026-10-12): the schema and semantics
are considered final, but the formal freeze is postponed until feedback
from real users; until the freeze act, edits of existing fields are
allowed with module rebuilds.
Decisions — ADR 0003 (untrusted SQLite, FTS in cache), ADR 0007 (reading
stream). The strictness policy and semantics were fixed on 2026-10-12 —
see the "Semantics" section below.
Format v2 is a separate format, not an evolution of v1 (ADR 0018):
freezing v1 does not constrain the design of v2.

### File

SQLite database, UTF-8. Signature: `PRAGMA application_id = 0x53424D31`
(`SBM1`). `meta` must contain `format_version = "1"`.

### Tables

```sql
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL,
                   ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL,
                          PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL,
                    marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL,
                   seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER,
                   verse INTEGER, start INTEGER, len INTEGER,
                   style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '',
                   caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '',
                   PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL,
                    text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
```

Compact schema (ADR 0016 item 15, before the v1 freeze): books are
addressed by a numeric `book_id`, not a text code, and the text is
stored once.

- `books` — `book_id` (equal to `ord`), USFM/OSIS code (`code` UNIQUE),
  order `ord`, title. All other tables reference `book_id`.
  `book_id` is a module-local surrogate key: it is an internal index
  detail and MUST NOT appear in cross-module data (layer coordinates,
  user data, embeddings, exports). The portable verse coordinate is
  `(book code, chapter, verse, segment)` — the book is the canonical
  `code`, `segment` is the verse-part letter (0 = whole verse,
  1..26 = a..z). See DECISIONS "Canonical verse coordinate".
- `book_headers` — book headers from USFM (`h`, `toc1`, `mt1`…), except
  `id`.
- `blocks` — the reading stream: the block's USFM marker (`p`, `q1`,
  `s1`, `d`…), empty = continuation.
- `verses` — the canonical **raw** verse text (no footnotes or headings,
  with spaces between spans, as in the stream; a psalm superscription is
  verse 0). This is the only copy of the verse text: `spans.t` is
  sliced from it, and the "flat" text outside is
  `collapse_spaces(verses.text)`. Canonical text equals display text:
  the `/` morpheme separator in `w` spans is removed at write time (the
  renderer used to cut it anyway); spans containing '<' (leftover
  source tags) are untouched.
- `spans` — inline spans of a block. `kind`:
  - `t` — verse text: `verse`+`start`+`len` is a byte slice into
    `verses.text`; `text` is empty. Heading blocks (`verse` NULL) store
    text in `text`.
  - `f`/`x` — footnote/cross-reference: `verse` — the anchor verse,
    `start` — position in the verse text (NULL in old data); the body is
    in `text`.
  - `v` — verse marker (`num`): written only for a verse with no text
    spans (empty verse) and inside heading blocks — markers were stored
    there before. For all other verses the reader synthesizes the
    boundary from the `verse` change across spans.

### `meta` keys

`format_version`, `id`, `title`, `language` (BCP 47), `direction`
(`ltr`/`rtl`), `versification` (`rsc`, `org`…), `name_profile` (`syn`,
`en`), `book_order` (`list`, `syn`), `version`, `license`,
`attribution`, `source`, `content_hash` (SHA-256 of the reading stream —
part of the search cache key), `required` (comma-separated list of
mandatory capabilities). Rights flags — the optional `rights` key (see
extensions below; question № 15 closed). Other keys are kept in `extra`
and do not break reading.

### Safe opening (`Module::open`)

- `SQLITE_OPEN_READ_ONLY` + `PRAGMA query_only=ON` — writing forbidden.
- `PRAGMA trusted_schema=OFF` and `SQLITE_DBCONFIG_DEFENSIVE=ON` —
  protection from a malicious schema; `DQS` off.
- Checks: `application_id`, presence of all tables, expected columns
  (`SELECT … LIMIT 0` preparation), `format_version`, non-empty `id`.
  Any mandatory capability in `required` that the reader does not
  implement — refusal (`UnsupportedFeature`); this implementation
  supports `pack` (ADR 0022).

### Writing (`ModuleWriter`)

`create` → `add_book` → `add_chapter` (writes `blocks`, `spans`,
`verses`, accumulates the hash) → `finish` (writes `content_hash`,
`COMMIT`, `PRAGMA optimize`). All in one transaction.

### Optional extensions (ADR 0016, before the 1.0 freeze)

None of this is required and none goes into `required`.

- `meta.kind`: `bible` | `interlinear` | `commentary` | `dictionary` |
  `layer` | `critical` | `knowledge` (ADR 0024 — design, deferred).
- `meta.features`: `strongs,morph,tokens,alignment,variants,entries,fts,marks`
  (comma-separated).
- `entries(ord INTEGER PRIMARY KEY, headword TEXT NOT NULL,
  norm TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '')` —
  dictionary entries for `kind=dictionary`: `ord` — order in the
  dictionary, `norm` — lowercase headword form for search (indexes on
  `headword` and `norm`). A dictionary module may have no books or
  chapters — `books` is empty. Author input — TSV `headword  text`
  (`format="entries"` in modules.json; `norm` may be given as a third
  column).
- `tokens(book_id, chapter, verse, seq, surface, lemma, strong, morph, gloss)` —
  original words. Source: OSIS `<w lemma morph>`, USFM
  `\w …|strong lemma x-morph\w*`, MyBible/BibleQuote Strong's tags.
  Filled by the converter.
- `alignment(book_id, chapter, verse, token_seq, block, span)` —
  a link between a token and a stream span (`block` = `blocks.seq`,
  `span` = `spans.seq`). Author input — TSV `reference  original  gloss`.
  The old interlinear form (`spans.attrs` = `gr="…"`) is still read.
- `variants(id, book_id, chapter, verse, token_from, token_to)`,
  `readings(variant_id, seq, text, is_base)`, `witnesses(reading_id, siglum)` —
  the critical apparatus. Input — TSV/JSON.
- `.sbz` — a `.sb` compressed by an external codec, for transfer only;
  import unpacks it. Header: `magic "SBZ1"` + `codec_id` (1 byte) +
  payload. Codecs: `0` = zstd (required), `1` = brotli, `2` = xz
  (reserved); others — for the future, an unknown codec = a clear error.
- `meta.rights` — comma-separated rights flags: `no-distribute`,
  `no-net`, `no-ai`, `no-plugins`. No key = everything allowed; an
  honest agreement, not DRM (question № 15).
- `fts` — FTS5 virtual table `fts(book UNINDEXED, chapter UNINDEXED,
  verse UNINDEXED, norm)` (`tokenize='unicode61'`, `norm` = `for_search`
  of the verse text) — a ready search index inside the module. Built by
  the converter at `"fts": true` in modules.json; a reader without it
  builds the `.idx` cache as before (question № 23).
- `marks(book_id, chapter, verse, seq, offset_ms, dur_ms, text)` — time
  marks: offset from the start of the chapter's audio track (ms),
  `dur_ms` — duration (NULL = until the next mark), `text` — the
  word/phrase for highlighting. For audio Bibles and per-word TTS
  highlighting. Input — TSV (`"marks"` in modules.json):
  `verse<TAB>offset_ms[<TAB>dur_ms][<TAB>word]`, `seq` — row order in
  the verse.
- The place of a footnote and a reference within a verse: an `f`/`x`
  span already stands at its position in the stream (a verse part) —
  for footnotes and cross-references alike. Accepted (ADR 0015, 0016):
  anchor text from USFM `\fq`/`\xq`, OSIS `<catchWord>`, and the part
  letter from `\fr`/`\xo` (`1:1a`). Stored in the footnote's
  `spans.attrs`: `part="a"` (part letter), `q="…"` (quoted anchor
  text). In the chapter JSON — field `a` on `f`/`x` spans.

Exact columns and indexes are fixed at implementation, before the 1.0
freeze. Tools: `studybible module check`, `studybible module pack`, TSV
templates.

#### Foreign-format mapping

| Format | Text and verses | Strong's/lemma/morph. | Footnotes | References | Apparatus |
|---|---|---|---|---|---|
| OSIS | `<div type="chapter">`, `<verse>` | `<w lemma strong morph>` → `tokens` | `<note>` → `f`, `<catchWord>` → anchor | `<reference>` in `<note type="crossReference">` → `x` | `<rdg>`/`<note type="critical">` → `variants` |
| USFM | `\c`, `\v`, blocks `\p \q \s \d` | `\w …\|strong="…" lemma="…" x-morph="…"\w*` → `tokens` | `\f … \f*`, `\fq` → anchor | `\x … \x*`, `\xo`, `\xq` → `x` + anchor | separate author TSV |
| Zefania | `<BIBLEBOOK><CHAPTER><VERS>` | `<gr str="…">`/`<gr morph="…">` → `tokens` | `<NOTE>` → `f` | reference attributes → `x` | none |
| MyBible | `verses` + `<S>####</S>` tags | `<S>` → `tokens.strong` | `<f>` → `f` | `<x>`/TSK → `x` | none |
| BibleQuote | chapter/verse tags in htm | `<S>` tags → `tokens.strong` | htm footnotes → `f` | htm references → `x` | none |

Rule: what the source does not provide is not invented; the table is
simply not written.

### Format evolution

Existing fields must not be changed or removed. New — only optional
tables and optional `meta` keys. A capability without which reading is
impossible goes into `required` — old readers refuse with a clear
error.

Pre-freeze exception: the compact schema (above) is the last change of
existing fields before 1.0, accepted deliberately (ADR 0016 item 15):
the format is not published yet, all released `.sb` are local and are
rebuilt by the converter. The reader does not open old `.sb` — refusal
at the column check with a clear error; migration = rebuilding from the
source.

### Semantics

The schema describes how the bytes are laid out; this section — what
they mean. Semantics freezes together with the schema: the meaning of
existing fields must not change even if the column type stays the same.

#### Reader strictness policy (decision of 2026-10-12)

- **Structural errors — `BadFormat` refusal**: a required table or
  column missing, `application_id`, `format_version`, a broken
  `(start,len)` slice outside the verse text, a value outside the
  field type's range.
- **Semantic anomalies — soft**: the module is read, the anomaly is
  ignored or shown without the layer. These include: a `v` marker on a
  verse with text spans; a `features` declared without the
  table/data; an unknown `kind` value; `f`/`x` without `start`
  (whole-verse anchor); extra `meta` keys and tables.
- `module check` shows anomalies as **warnings**, not errors.

#### Rules (tests reference the numbers)

- **C-1.** `spans.t`: `start`/`len` are **byte** UTF-8 offsets into the
  verse's `verses.text`. The slice must lie within the text and not cut
  a character in the middle; a violation is a structural error.
- **C-2.** `verses.text` — the canonical verse text, equal to the
  displayed one: the `/` morpheme separator in `w` spans is removed at
  write time; the "flat" text = `collapse_spaces(verses.text)`. The
  reader and search work with the already-cleaned text.
- **C-3.** `verse = 0` — a superscription/preface (not a verse): shown
  separately, not part of verse navigation. `verse = NULL` — a span
  outside verse context (a heading block), text in `spans.text`.
- **C-4.** A `v` marker is written only for a verse with no text spans
  and in heading blocks; only `v` has a defined `num` field (verse
  number), for other `kind` it is `NULL`. The reader **must**
  synthesize the verse boundary from the `verse` change across spans; a
  superfluous `v` — an anomaly (soft). In `bible`/`interlinear`, verse
  numbers in a chapter **do not decrease** (a repeat/jump backward is an
  anomaly); in `commentary`/`critical` repeats are legal (a verse
  quote).
- **C-5.** `f`/`x`: `verse` — the anchor verse, `start` — a byte
  position in its text; `start = NULL` — whole-verse anchor.
  `attrs`: `part` — the verse-part letter (`1:1a` → `part="a"`),
  `q` — the quoted anchor text (`\fq`/`\xq`, `<catchWord>`).
- **C-6.** `blocks.marker` determines the layout: empty — continuation
  of the previous block; `q1`/`q2`… — poetry; `s1`/`s2`… — a section
  heading; `d` — a superscription; `p`, `m`, `pi`… — paragraphs.
  The vocabularies of `blocks.marker`, `spans.style` and `spans.attrs`
  keys are **open** (decision of 2026-10-12): the standard set is
  documented, an unknown marker reads as a paragraph, an unknown style
  as plain text, an unknown `attrs` key is ignored.
- **C-7.** Ordinal fields have their own scope: `blocks.seq` — within a
  chapter, `spans.seq` — within a block, `tokens.seq` — within a
  verse, `marks.seq` — within a verse, `entries.ord` — within a
  dictionary.
- **C-8.** `meta.kind` — a composition contract: `bible` — text with
  verses; `interlinear` — the same + `alignment`/`tokens`;
  `commentary` — blocks bound to verses, no verse text (optional
  `meta.subtype="study" | "translator"` and range end `verse_end` for
  pericope notes); `dictionary` and `layer` — `books` may be empty
  (content in `entries`/apparatus); `critical` — carries `variants`;
  `knowledge` — the Tree of Knowledge module (entities, `entity_names`,
  `entity_articles`, relations, verse mentions; ADR 0024). An unknown
  `kind` reads as `bible` (soft).
- **C-9.** `meta.features` — an **open** list. Known values
  (`strongs`, `morph`, `tokens`, `alignment`, `variants`, `entries`,
  `fts`, `marks`, `xrefs`) enable UI layers. `x-`-prefixed values are
  experimental and ignored; other unknowns — likewise. A flag without
  data — the layer is not shown (soft). `xrefs` marks a `kind="layer"`
  module whose `x` spans are the shared cross-reference set read by
  other modules (ADR 0023): `block=0` rows keyed by
  `(book_id, chapter, verse)`, `text` in OSIS abbreviations.
- **C-10.** `meta.required` — an unsupported value = `UnsupportedFeature`, the
  reader must refuse. No supported values in v1.
- **C-11.** `meta.rights` — a behavioral commitment of the app:
  `no-distribute` — do not export/redistribute; `no-net` — do not serve
  over the network; `no-ai` — do not pass to AI features; `no-plugins`
  — do not give to plugins (technically: API v1 host functions refuse).
- **C-12.** `meta.content_hash` — SHA-256 (hex) of the canonical
  reading-stream serialization. Algorithm (exact, decision of
  2026-10-12): for each chapter block in order write
  `"{book} {chapter} {index} {marker}\x00"`, then each span:
  `v` → `"v{num}\x00"`, `t` → `"t{style}\x01{attrs}\x01{text}\x00"`,
  `f`/`x` → `"n{kind}{caller}\x01{attrs}\x01{text}\x00"`. Books and
  chapters go in `books.ord` order, chapters ascending. The hash is
  part of the search-cache key; the reader must store it as a string,
  recomputation is not required. A tool editing a ready `.sb` (e.g.
  `inject_xrefs`) **must** recompute the hash from the readable stream
  (`Module::compute_content_hash`, the `module rehash` command).
- **C-13.** `for_search` (search normalization, `norm_version="2"`):
  lowercase, `ё`→`е`, pre-reform `ѣ`→`е`, `і`→`и`, `ѳ`→`ф`,
  `ѵ`→`и`; removal of soft hyphens U+00AD and combining marks by a
  fixed range list (U+0300–036F, 0483–0489, 0591–05BD, 05BF,
  05C1–05C2, 05C4–05C5, 05C7, 0610–061A, 064B–065F, 0670,
  1AB0–1AFF, 1DC0–1DFF, 20D0–20FF, FE20–FE2F); Hebrew final
  letters `ךםןףץ` → regular; maqqef U+05BE → space; `ς`/`Ϲ`→`σ`;
  `й` is preserved (hidden behind a private-use char until NFD and
  returned). The algorithm is part of the format: `entries.norm` and
  `fts.norm` are built by the same rules.
- **C-14.** `meta.versification` and `meta.name_profile` — profile
  names from the `data/versification/` and `data/profiles/` registries.
  The reader must understand built-in profiles; an unknown name — soft
  (the module's default profile or `org`).
- **C-15.** `meta.direction` (`ltr`/`rtl`) — text layout direction;
  `meta.language` — the language for TTS and search normalization.
- **C-16.** `marks.offset_ms` — offset from the start of the chapter's
  audio track; `dur_ms = NULL` — until the next mark; `text` — the
  check word.
- **C-17.** `.sbz`: only codec `0` (zstd) is required; the reader's
  unpack limit is ~1 GiB (a bigger module — a rightful refusal).
- **C-18.** Unknown tables, columns, `meta` keys and `features` are
  ignored — this is the format's evolution mechanism.
- **C-19.** `chapter = 0` — a book introduction/preface: shown before
  chapter 1, is not a verse chapter (BibleQuote commentaries already
  write it this way).
- **C-20.** Optional tables (`entries`, `tokens`, `marks` etc.) are
  legal with any `kind`: `kind` describes the main contract but does
  not forbid extensions. A Bible with a built-in lexicon is
  `kind=bible` + `features=entries`.

### Packed storage (ADR 0022)

A module may store `t` spans, `tokens` and `alignment` as varint-packed
blobs instead of rows; such a module MUST declare `required="pack"`.

- `span_pack(book_id, chapter, block, blob, PRIMARY KEY(book_id,chapter,block))`
  — the block's `t` spans in `seq` order. Entry: flag byte
  (bit0 `verse`, bit1 `start`+`len`, bit2 `text`), then varints:
  `seq`, optional `verse`, optional `start`,`len`, `style` index,
  `attrs` index, optional `text` index — into the blob's string pool.
- `token_pack(book_id, chapter, verse, blob, PRIMARY KEY(book_id,chapter,verse))`
  — per entry: `seq` varint + pool indices `surface`, `lemma`,
  `strong`, `morph`, `gloss`.
- `align_pack(book_id, chapter, verse, blob, PRIMARY KEY(book_id,chapter,verse))`
  — per entry: varints `token_seq`, `block`, `span`.

Blob layout: LEB128 varint string count, then each string as
length-prefixed UTF-8; varint entry count; then entries. A reader
merges `span_pack` entries with `spans` rows (`f`/`x`/`v`) by `seq`
inside each block. The row tables keep their schema (created empty);
`verses`, `entries`, `variants`, `marks` are never packed.

#### Derived objects (not part of the format contract)

A reader may create or expect **derived objects** that speed up search
and never change the meaning of the data: indexes (`links_strong` on
`links.strong`, `lex.base`, `lex_base.base`, `lex_def.key`) and the
auxiliary table `links_extra(strong, book_id, chapter, verse, word)`
holding the second and later Strong's numbers of a `links` cell — an
index over `links.strong` covers only the first number of a cell. They
are written by `ModuleWriter::finish` and can be added to an already
built module by `studybible module reindex`; `content_hash` is computed
from the reading stream (С-12), so they do not affect `target_hash`
binding. A reader that finds no such objects falls back to a full scan,
which is slower but yields the same results.

<a id="05en"></a>
## 05. Module format v1 — English edition

Status: normative English edition of section 05.

Status: implemented in `crates/studybible-store` (MVP 2).
**Pre-freeze** (decision 2026-10-12): schema and semantics are
considered final, but the formal freeze is postponed until real-user
feedback; until the freeze, changes to existing fields are still
allowed with modules rebuilt.
This is the normative English edition of
`SPEC.md` §05. Documentation is English-only under
ADR 0033; no Russian mirror is authoritative.
Decisions — ADR 0003 (untrusted SQLite, FTS in cache), ADR 0007
(reading stream). Strictness policy and semantics fixed 2026-10-12 —
see "Semantics" below. Format v2 is a separate format, not an
evolution of v1 (ADR 0018): freezing v1 does not constrain v2 design.

### File

SQLite database, UTF-8. Signature: `PRAGMA application_id = 0x53424D31`
(`SBM1`). `meta` MUST contain `format_version = "1"`.

### Tables

```sql
CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE books(book_id INTEGER PRIMARY KEY, code TEXT UNIQUE NOT NULL,
                   ord INTEGER NOT NULL, title TEXT NOT NULL DEFAULT '');
CREATE TABLE book_headers(book_id INTEGER NOT NULL, marker TEXT NOT NULL, text TEXT NOT NULL,
                          PRIMARY KEY(book_id, marker));
CREATE TABLE blocks(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, seq INTEGER NOT NULL,
                    marker TEXT NOT NULL DEFAULT '', PRIMARY KEY(book_id, chapter, seq));
CREATE TABLE spans(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, block INTEGER NOT NULL,
                   seq INTEGER NOT NULL, kind TEXT NOT NULL, num INTEGER,
                   verse INTEGER, start INTEGER, len INTEGER,
                   style TEXT NOT NULL DEFAULT '', attrs TEXT NOT NULL DEFAULT '',
                   caller TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '',
                   PRIMARY KEY(book_id, chapter, block, seq));
CREATE TABLE verses(book_id INTEGER NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL,
                    text TEXT NOT NULL, PRIMARY KEY(book_id, chapter, verse));
```

Compact schema (ADR 0016 §15, the last change before the v1 freeze):
books are addressed by numeric `book_id`, not by textual code, and the
text is stored once.

- `books` — `book_id` (equal to `ord`), USFM/OSIS code (`code` UNIQUE),
  order `ord`, title. All other tables reference `book_id`.
  `book_id` is a module-local surrogate key: internal index detail,
  must not appear in cross-module data. The portable verse coordinate
  is `(book code, chapter, verse, segment)`.
- `book_headers` — book headers from USFM (`h`, `toc1`, `mt1`…),
  except `id`.
- `blocks` — reading stream: USFM block marker (`p`, `q1`, `s1`, `d`…);
  empty means continuation of the previous block.
- `verses` — canonical **raw** verse text (no notes or headings, spans
  separated by spaces as in the stream; a psalm superscription is
  verse 0). This is the single copy of the verse text: `spans` rows of
  kind `t` are sliced from it, and the "flat" text outside is
  `collapse_spaces(verses.text)`. Canonical text equals displayed
  text: the morpheme separator `/` inside `w` spans is removed at
  write time; spans containing `<` (source tag remnants) are left
  alone.
- `spans` — inline runs of a block. `kind`:
  - `t` — verse text: `verse`+`start`+`len` is a byte slice of
    `verses.text`; `text` is empty. Heading blocks (`verse` NULL) store
    their text in `text`.
  - `f`/`x` — footnote / cross-reference: `verse` is the anchor verse,
    `start` the byte position in its text (NULL in older data means
    whole-verse anchoring); the body is in `text`.
  - `v` — verse marker (`num`): written only for a verse without text
    spans (empty verse) and inside heading blocks. For all other
    verses the reader synthesizes the boundary from changes of the
    `verse` field of spans.

### `meta` keys

`format_version`, `id`, `title`, `language` (BCP 47), `direction`
(`ltr`/`rtl`), `versification` (`rsc`, `org`…), `name_profile` (`syn`,
`en`), `book_order` (`list`, `syn`), `version`, `license`,
`attribution`, `source`, `content_hash` (SHA-256 of the reading stream
— part of the search-cache key), `required` (comma-separated list of
mandatory capabilities). Rights flags — optional key `rights` (see
extensions below). Other keys are preserved in `extra` and do not
break reading.

### Safe opening (`Module::open`)

- `SQLITE_OPEN_READ_ONLY` + `PRAGMA query_only=ON` — writes forbidden.
- `PRAGMA trusted_schema=OFF` and `SQLITE_DBCONFIG_DEFENSIVE=ON` —
  protection against malicious schemas; `DQS` disabled.
- Checks: `application_id`, all mandatory tables, expected columns
  (`SELECT … LIMIT 0` prepared), `format_version`, non-empty `id`.
  Any value in `required` the reader does not implement — refusal
  (`UnsupportedFeature`); this implementation supports `pack` (ADR 0022)
  are supported yet.

### Writing (`ModuleWriter`)

`create` → `add_book` → `add_chapter` (writes `blocks`, `spans`,
`verses`, accumulates the hash) → `finish` (writes `content_hash`,
`COMMIT`, `PRAGMA optimize`). Everything in one transaction.

### Optional extensions (ADR 0016, pre-1.0 freeze)

None of this is mandatory and none goes into `required`.

- `meta.kind`: `bible` | `interlinear` | `commentary` | `dictionary` |
  `layer` | `critical` | `knowledge` (ADR 0024 — design, deferred).
- `meta.features`: `strongs,morph,tokens,alignment,variants,entries,
  fts,marks` (comma-separated, open list — see S-9).
- `entries(ord INTEGER PRIMARY KEY, headword TEXT NOT NULL,
  norm TEXT NOT NULL DEFAULT '', text TEXT NOT NULL DEFAULT '')` —
  dictionary articles for `kind=dictionary`: `ord` — order in the
  dictionary, `norm` — lowercase form of the headword for searching
  (indexes on `headword` and `norm`). A dictionary module may have no
  books or chapters — `books` is empty. Author input — TSV
  `headword<TAB>text` (`format="entries"` in modules.json; `norm` may
  be given as a third column).
- `tokens(book_id, chapter, verse, seq, surface, lemma, strong, morph,
  gloss)` — original-language words. Sources: OSIS `<w lemma morph>`,
  USFM `\w …|strong lemma x-morph\w*`, Strong tags of
  MyBible/BibleQuote. Filled by the converter.
- `alignment(book_id, chapter, verse, token_seq, block, span)` —
  token → its reading-stream span (`block` = `blocks.seq`, `span` =
  `spans.seq`). Author input — TSV `reference  original  gloss`.
  The old interlinear form (`spans.attrs` = `gr="…"`) is still read
  unchanged.
- `variants(id, book_id, chapter, verse, token_from, token_to)`,
  `readings(variant_id, seq, text, is_base)`, `witnesses(reading_id,
  siglum)` — critical apparatus. Input — TSV/JSON.
- `.sbz` — `.sb` compressed by an outer codec, transport only; import
  decompresses. Header: `magic "SBZ1"` + `codec_id` (1 byte) +
  payload. Codecs: `0` = zstd (mandatory), `1` = brotli, `2` = xz
  (reserved); others are for the future, unknown codec = a clear
  error.
- `meta.rights` — comma-separated rights flags: `no-distribute`,
  `no-net`, `no-ai`, `no-plugins`. Missing key = all allowed; an
  honest agreement, not DRM.
- `fts` — FTS5 virtual table `fts(book UNINDEXED, chapter UNINDEXED,
  verse UNINDEXED, norm)` (`tokenize='unicode61'`, `norm` = `for_search`
  of the verse text) — a ready search index inside the module. Built
  by the converter when `"fts": true` in modules.json; a reader
  without it builds the `.idx` cache as before.
- `marks(book_id, chapter, verse, seq, offset_ms, dur_ms, text)` —
  time marks: offset from the start of the chapter audio track (ms),
  `dur_ms` — duration (NULL = until the next mark), `text` — the
  word/phrase for highlighting. For audio Bibles and word-level TTS
  highlighting. Input — TSV (`"marks"` in modules.json):
  `verse<TAB>offset_ms[<TAB>dur_ms][<TAB>word]`, `seq` — order of the
  line within the verse.
- Note/reference position inside a verse: `f`/`x` spans already stand
  in the stream at their place (the verse part). The anchor text comes
  from USFM `\fq`/`\xq`, OSIS `<catchWord>`, and the part letter from
  `\fr`/`\xo` (`1:1a`). Stored in `spans.attrs` of the note:
  `part="a"` (part letter), `q="…"` (quoted anchor text). In chapter
  JSON — field `a` of `f`/`x` spans.

Exact columns and indexes are fixed at implementation time, before
the 1.0 freeze. Tools: `studybible module check`,
`studybible module pack`, TSV templates.

#### Foreign-format mapping

| Format | Text and verses | Strong/lemma/morph. | Notes | References | Apparatus |
|---|---|---|---|---|---|
| OSIS | `<div type="chapter">`, `<verse>` | `<w lemma strong morph>` → `tokens` | `<note>` → `f`, `<catchWord>` → anchor | `<reference>` in `<note type="crossReference">` → `x` | `<rdg>`/`<note type="critical">` → `variants` |
| USFM | `\c`, `\v`, blocks `\p \q \s \d` | `\w …\|strong="…" lemma="…" x-morph="…"\w*` → `tokens` | `\f … \f*`, `\fq` → anchor | `\x … \x*`, `\xo`, `\xq` → `x` + anchor | author TSV |
| Zefania | `<BIBLEBOOK><CHAPTER><VERS>` | `<gr str="…">`/`<gr morph="…">` → `tokens` | `<NOTE>` → `f` | reference attributes → `x` | none |
| MyBible | `verses` + `<S>####</S>` tags | `<S>` → `tokens.strong` | `<f>` → `f` | `<x>`/TSK → `x` | none |
| BibleQuote | chapter/verse tags in htm | `<S>` tags → `tokens.strong` | htm notes → `f` | htm links → `x` | none |

Rule: what the source does not provide is not invented; the table is
simply not written.

### Format evolution

Existing fields MUST NOT be changed or removed. New things are only
optional tables and optional `meta` keys. A capability without which
reading is impossible goes into `required` — old readers refuse with a
clear error.

Pre-freeze exception: the compact schema (above) is the last change of
existing fields before 1.0, accepted deliberately (ADR 0016 §15): the
format is not yet published, all released `.sb` files are local and
rebuilt by the converter. The reader does not open old `.sb` — it
fails at the column check with a clear error; migration = rebuilding
from source.

### Semantics

The schema describes how bytes are laid out; this section — what they
mean. Semantics are frozen together with the schema: the meaning of
existing fields MUST NOT change even if the column type stays the
same.

#### Reader strictness policy (decision 2026-10-12)

- **Structural errors — refusal** `BadFormat`: a missing mandatory
  table or column, `application_id`, `format_version`, a slice
  `(start,len)` outside the verse text, a value out of the field
  type's range.
- **Semantic anomalies — soft**: the module is read, the anomaly is
  ignored or shown without its layer. These include: a `v` marker on a
  verse that has text spans; a `features` entry with no table/data;
  an unknown `kind` value; `f`/`x` without `start` (whole-verse
  anchor); extra `meta` keys and tables.
- `module check` reports anomalies as **warnings**, not errors.

#### Rules (tests reference them by number)

- **S-1.** `spans.t`: `start`/`len` are **byte** offsets into the
  UTF-8 `verses.text` of the verse. A slice MUST lie within the text
  and MUST NOT cut a character in half; violation is a structural
  error.
- **S-2.** `verses.text` is the canonical verse text, equal to the
  displayed text: the morpheme separator `/` in `w` spans is removed
  at write time; the "flat" text = `collapse_spaces(verses.text)`.
  Reader and search work with already-cleaned text.
- **S-3.** `verse = 0` — superscription/preface (not a verse): shown
  separately, excluded from verse navigation. `verse = NULL` — a span
  outside verse context (heading block); the text is in `spans.text`.
- **S-4.** The `v` marker is written only for a verse without text
  spans and inside heading blocks; only `v` defines the `num` field
  (verse number) — it is `NULL` for other `kind`s. The reader MUST
  synthesize the verse boundary from changes of `verse` in spans; a
  superfluous `v` is an anomaly (soft). In `bible`/`interlinear`,
  verse numbers within a chapter are **non-decreasing** (repetition or
  a backward jump is an anomaly); in `commentary`/`critical`,
  repetitions are legal (quoting a verse).
- **S-5.** `f`/`x`: `verse` — anchor verse, `start` — byte position
  in its text; `start = NULL` — whole-verse anchor. `attrs`: `part` —
  the verse-part letter (`1:1a` → `part="a"`), `q` — the quoted
  anchor text (`\fq`/`\xq`, `<catchWord>`).
- **S-6.** `blocks.marker` drives layout: empty — continuation of the
  previous block; `q1`/`q2`… — poetry; `s1`/`s2`… — section heading;
  `d` — superscription; `p`, `m`, `pi`… — paragraphs. The vocabularies
  of `blocks.marker`, `spans.style` and `spans.attrs` keys are
  **open** (decision 2026-10-12): the standard set is documented, an
  unknown marker is read as a paragraph, an unknown style as plain
  text, an unknown `attrs` key is ignored.
- **S-7.** Sequence fields have their own scope: `blocks.seq` —
  within a chapter, `spans.seq` — within a block, `tokens.seq` —
  within a verse, `marks.seq` — within a verse, `entries.ord` —
  within the dictionary.
- **S-8.** `meta.kind` — composition contract: `bible` — text with
  verses; `interlinear` — same plus `alignment`/`tokens`;
  `commentary` — blocks bound to verses, no verse text (optional
  `meta.subtype="study" | "translator"` and range end `verse_end` for
  pericope notes); `dictionary` and `layer` — `books` may be empty
  (content in `entries`/apparatus); `critical` — carries `variants`;
  `knowledge` — the Tree of Knowledge module (entities, `entity_names`,
  `entity_articles`, relations, verse mentions; ADR 0024). Unknown
  `kind` — read as `bible` (soft).
- **S-9.** `meta.features` — an **open** list. Known values
  (`strongs`, `morph`, `tokens`, `alignment`, `variants`, `entries`,
  `fts`, `marks`) enable UI layers. Values with the `x-` prefix are
  experimental and ignored; other unknown values are too. A flag
  without data — the layer is not shown (soft).
- **S-10.** `meta.required` — an unsupported value = `UnsupportedFeature`; the
  reader MUST refuse. There are no supported values in v1.
- **S-11.** `meta.rights` — a behavioural obligation of the
  application: `no-distribute` — do not export/redistribute; `no-net`
  — do not serve over the network; `no-ai` — do not feed to AI
  features; `no-plugins` — do not expose to plugins (technically:
  API v1 host functions refuse).
- **S-12.** `meta.content_hash` — SHA-256 (hex) of the canonical
  serialization of the reading stream. Exact algorithm (decision
  2026-10-12): for each chapter block in order emit
  `"{book} {chapter} {index} {marker}\x00"`, then each span:
  `v` → `"v{num}\x00"`, `t` → `"t{style}\x01{attrs}\x01{text}\x00"`,
  `f`/`x` → `"n{kind}{caller}\x01{attrs}\x01{text}\x00"`. Books and
  chapters go in `books.ord` order, chapters ascending. The hash is
  part of the search-cache key; a reader MUST keep it as an opaque
  string and need not recompute it. A tool that edits a built `.sb`
  (e.g. `inject_xrefs`) MUST recompute the hash over the readable
  stream (`Module::compute_content_hash`, the `module rehash`
  command).
- **S-13.** `for_search` (search normalization, `norm_version="2"`):
  lowercase, `ё`→`е`, pre-reform Cyrillic `ѣ`→`е`, `і`→`и`, `ѳ`→`ф`,
  `ѵ`→`и`; removal of soft hyphens U+00AD and combining marks from a
  fixed range list (U+0300–036F, 0483–0489, 0591–05BD, 05BF,
  05C1–05C2, 05C4–05C5, 05C7, 0610–061A, 064B–065F, 0670,
  1AB0–1AFF, 1DC0–1DFF, 20D0–20FF, FE20–FE2F); Hebrew final letters
  `ךםןףץ` → regular; maqaf U+05BE → space; `ς`/`Ϲ`→`σ`; `й` is
  preserved (hidden behind a private-use character before NFD and
  restored). The algorithm is part of the format: `entries.norm` and
  `fts.norm` are built by the same rules.
- **S-14.** `meta.versification` and `meta.name_profile` — profile
  names from the registries `data/versification/` and
  `data/profiles/`. A reader MUST understand the built-in profiles;
  an unknown name — soft (module default profile or `org`).
- **S-15.** `meta.direction` (`ltr`/`rtl`) — text layout direction;
  `meta.language` — TTS voice and search-normalization language.
- **S-16.** `marks.offset_ms` — offset from the start of the chapter
  audio track; `dur_ms = NULL` — until the next mark; `text` — the
  control word.
- **S-17.** `.sbz`: only codec `0` (zstd) is mandatory; the reader's
  decompression limit is ~1 GiB (a larger module may legitimately be
  refused).
- **S-18.** Unknown tables, columns, `meta` keys and `features` are
  ignored — this is the format's evolution mechanism.
- **S-19.** `chapter = 0` — book introduction/preface: shown before
  chapter 1, is not a verse chapter (BibleQuote commentaries already
  write it this way).
- **S-20.** Optional tables (`entries`, `tokens`, `marks` etc.) are
  legal under any `kind`: `kind` describes the main contract but does
  not forbid extensions. A Bible with a built-in lexicon is
  `kind=bible` + `features=entries`.

### Packed storage (ADR 0022)

A module may store `t` spans, `tokens` and `alignment` as varint-packed
blobs instead of rows; such a module MUST declare `required="pack"`.

- `span_pack(book_id, chapter, block, blob, PRIMARY KEY(book_id,chapter,block))`
  — the block's `t` spans in `seq` order. Entry: flag byte
  (bit0 `verse`, bit1 `start`+`len`, bit2 `text`), then varints:
  `seq`, optional `verse`, optional `start`,`len`, `style` index,
  `attrs` index, optional `text` index — into the blob's string pool.
- `token_pack(book_id, chapter, verse, blob, PRIMARY KEY(book_id,chapter,verse))`
  — per entry: `seq` varint + pool indices `surface`, `lemma`,
  `strong`, `morph`, `gloss`.
- `align_pack(book_id, chapter, verse, blob, PRIMARY KEY(book_id,chapter,verse))`
  — per entry: varints `token_seq`, `block`, `span`.

Blob layout: LEB128 varint string count, then each string as
length-prefixed UTF-8; varint entry count; then entries. A reader
merges `span_pack` entries with `spans` rows (`f`/`x`/`v`) by `seq`
inside each block. The row tables keep their schema (created empty);
`verses`, `entries`, `variants`, `marks` are never packed.

<a id="section-06"></a>
## 06. User data

Status: implemented in `crates/studybible-store/src/userdata.rs` (MVP 5).
Decisions — ADR 0008 (data on device only), DECISIONS: "Synchronization".

### Database

Next-cycle repair contract (ADR 0041): opening schema 3 must reach migration
3->4. Schema/service migration and ZIP record merging are atomic: an error
rolls back all database changes made by that operation. ZIP record export
does not include settings metadata, last position, attachment index or files;
full backup/restore needs separate application-level verification.

A separate SQLite (`userdata.db` in the data root, `--db` overrides),
`journal_mode=WAL`, schema version in `meta` (`schema = 4`) — migrations
are added, not rewritten (1→3: `vrs`, `module_ver`, `canon_*`; 2→3: only
`canon_*`; 3→4: `frag`). `meta` also holds `device` (a unique database
id generated at creation), `orphans` (last `relink` run), `settings`
(app settings JSON — migrated automatically from legacy
`entries(module='settings', book='SET')` rows on open) and
`last_position` (`BOOK:CHAPTER`). On native platforms the bridge caches
the open `UserData` connection per path for the session.

### Table `entries`

```
id      TEXT PRIMARY KEY          — hex "milliseconds + counter"
module  TEXT                      — module meta.id (not the file path)
kind    TEXT                      — note | mark | hl | tag | hist
book, chapter, verse              — verse coordinate (always a fallback anchor)
text    TEXT                      — note text / bookmark label / highlight color
context TEXT                      — a text check fragment for re-anchoring
created, updated INTEGER          — unix milliseconds
deleted INTEGER                   — 0 = live; otherwise deletion time (tombstone)
device  TEXT                      — whose edit was last
rev     INTEGER                   — revision number, grows on edit
vrs     TEXT                      — module versification at write time (schema 2)
module_ver TEXT                   — module content_hash (else version), schema 2
canon_book, canon_c1, canon_v1,
canon_c2, canon_v2                — the verse's canonical range in the org grid
                                  (schema 3, stage A); canon_book='' — not written
frag    TEXT                      — sub-verse selector {exact,pre,post}, JSON
                                  (schema 4); '' — whole-verse record
```

### Partial highlights and phrase notes (schema 4)

`frag` is a content anchor for a verse fragment (not an offset — it
survives renderer swaps and module updates): `exact` — the selected
text, `pre`/`post` — ~30 chars of neighbour context to tell repeats
apart (equal ones — first occurrence wins). Matching is
`studybible_core::frag::find_frag` over normalized text (letters/digits
+ collapsed spaces; punctuation and footnote marks don't break it),
returning grapheme-safe offsets; web uses the Dart port `lib/frag.dart`,
bridge `frag_ranges`.

`kind='hl'` semantics: the color lives in `text` (6 palette values);
several records may share a verse; overlapping ranges are refused (an
occupied stretch can only be removed); one user gesture = N records
(one per verse) sharing a `created` stamp — the batch key for list
grouping and one-tap removal. If `frag` isn't found nothing is painted
— the record stays, honest degradation like orphans.

`kind='note'` with `frag`: a phrase note — a plain note carrying the
same selector, with no link to the highlight record: it survives
recoloring and highlight removal and re-anchors on its own.

`kind='hist'` (`Kind::History`): navigation, search and lexicon history
items (`text` = `'hist'`, `'hist:search'`, `'hist:dict'`). Existing
legacy `kind='mark'` rows with `text LIKE 'hist%'` are migrated to
`kind='hist'` automatically when the database opens, so `entries(Mark)`
returns only real user bookmarks.

For reading a chapter, `UserData::entries_for_chapter(module, book,
chapter)` (bridge `entries_chapter`) fetches all live user records
(`hl`, `note`, `mark`, `tag`) of that single chapter via the
`entries_anchor(module, book, chapter, verse)` index in one query.

### Re-anchoring (schema 2, question № 12, stage B)

When a record is created, the bridge (`entry_add`) and CLI (`user add`)
write `vrs`, `module_ver` and `context` (up to 40 chars of verse text)
from the installed module themselves; the Dart side does not need to
pass them. `UserData::relink` checks live records against installed
modules: meta matched — fresh; `vrs`/`module_ver` changed — look for
`context` in the anchor verse, then in ±2 verses of the same chapter
(found — the anchor moves with `rev+1`; not found — an orphan, the
record is untouched, its id in the report); records without context get
a fragment of the current verse and fresh meta.
Calls: `user relink`, a background run at app start, after a module
import. Stamping and moving also update the canonical range.
The run's orphan list goes to `meta.orphans` (a JSON array of ids, each
run overwrites; the schema does not change): the "Records" screen shows
them in a "Lost" section.

### Cross-translation records (schema 3, question № 12, stage A)

When a record is created and when re-anchored, the canonical range is
written — edge points `vrs.to_org(anchor)`; the range covers verse
splits and merges in one form. `UserData::entries_foreign(module,
org_keys, installed)` returns live records of other modules whose range
contains the requested verse's org keys; `installed` cuts off
uninstalled modules (by the decision — records for them are visible
only in the "Records" tab). Bridge: `entries_foreign_list`. Display: in
text — only own; foreign ones — a "Records in other translations"
button inside the note dialog; tapping a foreign one — navigates to its
verse in its translation + the record window; the "Records" tab groups
records by `module`.

### Export and import

A zip (uncompressed) with a single `userdata.json` file:
`{"format": "studybible-userdata", "version": "3", "entries": […]}` —
including tombstones; `"version": "1"` and `"2"` exports are also
accepted (new fields — serde default). Markdown export —
`user export-md` (1.0.1): export only, live records, grouped by
module → kind, a list with creation dates.

Merge: a record is applied if its `updated` is newer than the existing
one; a tombstone beats an old live record, a fresh edit beats an old
tombstone. A tie is resolved deterministically by equal `updated`. We
walk the import list: added / updated / skipped.

**v1 simplification:** a conflict of simultaneous edits of one note is
resolved as "newest wins" — the second version is not kept (the "keep
both versions" decision is postponed until real folder sync).

What the schema lacks: an explicit batch `group` id (a shared `created`
serves instead; limitation — import/sync with doctored timestamps could
glue foreign records together) and a canonical range part for
sub-verses.
