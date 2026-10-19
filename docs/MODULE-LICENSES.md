# Module licenses

**English** | [Русский](MODULE-LICENSES.ru.md)

How `.sb` / `.sbz` modules are licensed, what the bundled modules
carry, and what a new module must declare. Code licensing is separate —
see [ADR 0002](adr/0002-licensing.md) (`MIT OR Apache-2.0`,
"StudyBible contributors").

## Principles

- `.sb` / `.sbz` is a container (SQLite, optionally zstd-packed —
  ADR 0016 §6). The container itself has no license; the license
  belongs to the **text/data inside**.
- The engine's license does **not** cover module content, and a
  module's license does not cover the code.
- Every module carries `license`, `attribution` and `source` in its
  `meta` table; the app shows them to the user. Modules without a
  declared license are treated as **not redistributable**.
- We do not perform a detailed legal review of texts (ADR 0002), but
  a module may be bundled or published only when its status is
  documented in this file.
- "Public domain" is claimed only when verified against the source;
  otherwise the status is marked *needs verification*.

## Bundled modules (shipped in `assets/modules/`)

| ID | Title | Lang | Kind | License (meta) | Attribution | Redistributable | Notes |
|---|---|---|---|---|---|---|---|
| `russyn` | Синодальный перевод (1876) | ru | bible | public domain | eBible.org (russyn) | yes | 1876 text, copyright expired; source eBible.org `russyn` |
| `eng-kjv2006` | King James Version (1769, Strong's) | en | bible | public domain вне Великобритании (в UK — Letters Patent) | eBible.org (eng-kjv2006) | yes, outside UK | KJV is under perpetual Crown copyright in the UK (Letters Patent); public domain elsewhere. Strong's numbers markup per eBible.org source |
| `openbible-xrefs` | Cross-references | en | layer (xrefs) | CC-BY | OpenBible.info cross-references | yes, with attribution | Source: <https://www.openbible.info/labs/cross-references/>; requires credit — shown in module info. Kept bundled only as a fallback for old data dirs (superseded by `xrefs-consensus`, ADR 0023 update 2026-10-16) |
| `xrefs-consensus` | Consensus cross references | en | layer (xrefs) | CC-BY | OpenBible.info cross-references | yes, with attribution | Consensus merge of 18 xref datasets on the OpenBible.info base (CC BY 4.0 — itself built mainly on the public-domain TSK lineage); other sources were used for cross-verification of verse pairs only, selection/classification is ours (ADR 0023, `work/xrefs` pipeline) |
| `xrefs-consensus-plus` | Consensus cross references (extended) | en | layer (xrefs) | CC-BY | OpenBible.info cross-references | yes, with attribution | Second (panel) tier of the same consensus merge — weak/single-family edges surfaced via «Ещё ссылки»; same licensing notes as `xrefs-consensus` |

## Other modules

- `engwebp` and any other converted texts: **user import only** —
  source files live outside git in `STUDYBIBLE_DATA`, are not
  committed and not bundled. Status must be recorded here before any
  distribution.
- Third-party modules a user imports are the user's responsibility;
  the app displays whatever `license`/`attribution` the module
  declares.

## Requirements for a new module

Before a module is bundled or published, record in `meta` and here:

1. `id`, title, language (BCP 47), version/date.
2. `source` — where the text came from (URL/edition).
3. `license` — SPDX id or a short status line; explicit "public
   domain" only when verified.
4. `attribution` — the credit line the license requires (empty if
   none).
5. Modifications made by the converter (normalization, versification
   mapping) if the license requires noting them.
6. Redistribution permission — bundling, network delivery, AI use.

A module failing these checks must not ship in release builds; for
F-Droid source builds unclear modules are excluded (`scandelete`)
until verified.

## F-Droid notes

The F-Droid scanner flags binary-looking files; `.sbz` modules are
data assets that stay in the source tree because each has a declared
license in `meta` and a row in the table above. Keeping this document
current is part of adding or updating any bundled module.

## Third-party non-module assets

- RUAccent dictionaries (`assets/voice/ru/*.tsv`) and model —
  `LICENSE-ruaccent.txt` in the repo root.
- Teacher encoder `intfloat/multilingual-e5-large` (`semantic-vec`
  build, ADR 0032) — **MIT** (verified on the HuggingFace model card
  and API 2026-10-19). Runs offline at build time only; the model is
  never bundled or shipped — the module carries only derived numeric
  vectors computed from already-licensed corpus texts.
- Fonts, engine dependencies — `deny.toml` / `cargo deny`, and the
  licenses of vendored web decoders (`web/zstd/`, BSD-3 @bokuweb).

## Planned external sources (not yet modules)

- **BibleAquifer** resources (`github.com/BibleAquifer`, long-term
  "own study Bible" track — DECISIONS 2026-10-13): study notes,
  book intros, key terms, dictionaries, maps/images — mostly
  **CC BY-SA 4.0**, © Biblica Inc. / Tyndale House Publishers /
  unfoldingWord / UBS, adaptations © Mission Mutual. Derived `.sb`
  modules require attribution in `meta` and stay under CC BY-SA.
  `ACAI` entity data likewise CC BY-SA © Mission Mutual.
- **Berean Annotated Bible (BAB)** draft (`bab.txt`/`bab.xlsx`,
  AnnotatedBible.com) — **public domain**: ~52k inline emphasis/
  originals/variants/literal-translation/cross-reference marks and
  plural markers for the `engbsb-bab.sbz` layer (DECISIONS
  2026-10-15).
- **Nave's Topical Bible** (O. J. Nave, 1896) and **Torrey's New
  Topical Textbook** (R. A. Torrey, 1897) — **public domain**
  (pre-1929 publications; verified by publication date, source
  copies recorded under `sources/` at fetch time). Used as eval gold
  for `semantic-vec` (ADR 0032) — build-time only, never shipped.
  Thompson Chain-Reference — dropped (no public-domain
  machine-readable source).
