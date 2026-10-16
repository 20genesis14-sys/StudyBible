# 0023. Cross-references as a shared layer module

**English** | [Русский](0023-xrefs-layer.ru.md)

Status: accepted (2026-10-10).

## Context

Cross-references (parallel passages) are links to other Bible verses
that editors or scholars consider related to a given passage — by topic,
wording, events, quotation, or allusion. The original text carried no
such apparatus: readers kept these associations in memory and made the
connections themselves.

The OpenBible set (~29.4 K links) used to be embedded
into each module at build time by `inject_xrefs`, duplicating the same
dataset into every translation: ~2 MB of `x` spans per module, a build
step per module, and the links baked into `content_hash`. A translation
without native parallels could only get them by rebuilding.

Conceptually, cross-references are not part of a translation's text —
they are a separate data layer, like a dictionary. The format already
has `meta.kind="layer"` (ADR 0016) for modules without their own text.

## Decision

1. **`openbible-xrefs` layer module** — a `.sb` with `kind="layer"`,
   `features="xrefs"`, no chapters/verses of its own. Links live as
   ordinary `x` spans: `(book_id, chapter, verse, seq, kind='x',
   caller='+', text)`, `block=0`. `text` stores language-neutral OSIS
   references (`Ps.104.30-Ps.104.31`); UI localizes labels via the
   book-name profile at display time.
2. **Reader merge** — when a module has no `x` spans of its own and the
   layer is enabled (setting `xrefLayer`, default on), `chapter_doc`
   injects the layer's links as `Note{x}` spans at the end of each
   verse. Modules that carry their own `x` spans keep them untouched —
   the layer only fills the gap.
3. **Bundled**: `openbible-xrefs.sbz` ships in `assets/modules` and is
   seeded to the data dir like the bundled Bibles; it is hidden from
   translation pickers (`kind="layer"`).
4. **Build**: `studybible module xrefs <cross_references.txt> --top N`
   produces the layer; `inject_xrefs` stays for modules that want links
   embedded (native parallels of a translation still belong inside it).
5. Module coordinates are `eng`; conversion to the target module's
   versification happens at read time via `Versification::convert`.

## Consequences

- Each shipped module drops ~2 MB of duplicate links; `russyn`/`KJV`
  rebuilds no longer need `inject_xrefs`.
- One dataset update refreshes every translation.
- Without the layer file a module simply shows no parallels — same as a
  module without `x` spans today. Links no longer enter `content_hash`
  (they are not part of the reading stream's text).
- The layer's OSIS labels (`Ps.104.30`) are re-rendered into the UI
  locale by the app; the stored form stays language-neutral.

## Update 2026-10-16 — consensus layer and panel tier

1. **`xrefs-consensus` replaces `openbible-xrefs`** as the bundled
   layer: 18 sources deduplicated into ~199 K displayed targets after
   family-aware scoring, verdict application and class filtering
   (details — `docs/DECISIONS.md` «Консенсус параллельных мест»).
   `openbible-xrefs` remains a fallback for old data dirs.
2. **Two tiers**: `xrefs-consensus` (inline) +
   `xrefs-consensus-plus` (weak edges — single-family thematic/name
   links). The plus layer is not injected into the chapter text; the
   bridge exposes it lazily via `chapter_xrefs_panel` and the UI shows
   it behind «Ещё ссылки» in the notes sheet and the note card.
3. **Structured targets win**: when the layer has `xrefs_pack`, the
   reader builds labels from `xref_targets` and converts *target*
   coordinates `eng → module vrs` (e.g. `Ps 33:6` → `Ps 32:6` under
   `rsc`), keeping `to_seg` letters (`Ps 22:16b`). The pre-rendered
   `spans` text stays only as a fallback for layers without packed
   targets.
4. **`xrefs_meta` sidecar table** (additive, ignored by old readers):
   per verse a JSON array `{tb, tc, tv, s?, k:[kinds], v}` carrying the
   multi-kind vector (`quote`, `para`, `verbal`, `historical`,
   `thematic`, …) and the family score. The bridge exposes
   `chapter_xrefs_meta`; the UI filters layer references with kind
   chips without touching the binary pack format.
5. `votes` remains `round(score*100)`; kind bits are intentionally
   not packed into the blob — metadata lives in `xrefs_meta` so the
   format does not change.
6. **Web parity**: the web bridge performs the same
   `eng → module vrs` conversion through the Dart port
   (`vrs_parser.dart`, golden-tested against the Rust core) — packed
   targets, panel and `xrefs_meta` labels included. Earlier the web
   applied layer coordinates as-is; that limitation is removed.
