#!/usr/bin/env python3
"""Validate synthetic search-query drafts without treating them as user evidence."""

from __future__ import annotations

import argparse
import csv
import html
import json
import os
import re
import sqlite3
import sys
import unicodedata
from collections import Counter
from pathlib import Path
from typing import Any


CATEGORIES = {
    "everyday_life",
    "remembered_passage",
    "biblical_theological",
    "named_entity_event",
}
REVIEW_STATUSES = {"needs_owner_review", "approved_by_owner", "rejected"}
CANDIDATE_SPLITS = {"unassigned", "train", "held_out"}
COORDINATE_RE = re.compile(r"^([1-4]?[A-Za-z][A-Za-z0-9]*)\.(\d+)\.(\d+)$")
TAG_RE = re.compile(r"<[^>]*>")
SPACE_RE = re.compile(r"\s+")


def normalize_text(value: str) -> str:
    """Normalize text for duplicate detection and source-excerpt comparison."""
    value = html.unescape(TAG_RE.sub(" ", value))
    return SPACE_RE.sub(" ", unicodedata.normalize("NFKC", value).casefold()).strip()


def load_coordinate_catalog(repo_root: Path) -> dict[str, dict[int, int]]:
    """Return OSIS book -> chapter -> max verse from the checked-in eng.vrs."""
    profile_path = repo_root / "data" / "profiles" / "books.tsv"
    vrs_path = repo_root / "data" / "versification" / "eng.vrs"

    osis_by_usfm: dict[str, str] = {}
    with profile_path.open(encoding="utf-8-sig", newline="") as handle:
        for row in csv.DictReader(handle, delimiter="\t"):
            if row.get("canon") != "canonical":
                continue
            osis = row.get("osis", "").strip()
            usfm = row.get("usfm", "").strip().upper()
            if osis and usfm:
                osis_by_usfm[usfm] = osis.lower()

    chapters_by_osis: dict[str, dict[int, int]] = {}
    for line in vrs_path.read_text(encoding="utf-8-sig").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" in line:
            continue
        fields = line.split()
        osis = osis_by_usfm.get(fields[0].upper())
        if osis is None:
            continue
        chapters: dict[int, int] = {}
        for item in fields[1:]:
            match = re.fullmatch(r"(\d+):(\d+)", item)
            if match:
                chapters[int(match.group(1))] = int(match.group(2))
        if chapters:
            chapters_by_osis[osis] = chapters
    return chapters_by_osis


def load_source_texts(
    module_path: Path, repo_root: Path
) -> dict[str, str]:
    """Read verses from the local public-domain module using a read-only DB."""
    profile_path = repo_root / "data" / "profiles" / "books.tsv"
    osis_by_usfm: dict[str, str] = {}
    with profile_path.open(encoding="utf-8-sig", newline="") as handle:
        for row in csv.DictReader(handle, delimiter="\t"):
            if row.get("canon") != "canonical":
                continue
            osis = row.get("osis", "").strip()
            usfm = row.get("usfm", "").strip().upper()
            if osis and usfm:
                osis_by_usfm[usfm] = osis.lower()

    source_uri = module_path.resolve().as_uri() + "?mode=ro&immutable=1"
    connection = sqlite3.connect(source_uri, uri=True)
    try:
        texts: dict[str, str] = {}
        rows = connection.execute(
            "SELECT b.code, v.chapter, v.verse, v.text "
            "FROM verses AS v JOIN books AS b USING (book_id)"
        )
        for code, chapter, verse, text in rows:
            osis = osis_by_usfm.get(str(code).upper())
            if osis is not None:
                texts[f"{osis}.{chapter}.{verse}"] = str(text or "")
        return texts
    finally:
        connection.close()


def _is_text(value: Any) -> bool:
    return isinstance(value, str) and bool(value.strip())


def _check_ref(
    value: Any,
    location: str,
    catalog: dict[str, dict[int, int]] | None,
    errors: list[str],
) -> str | None:
    if not _is_text(value):
        errors.append(f"{location}: OSIS coordinate must be a non-empty string")
        return None
    match = COORDINATE_RE.fullmatch(value.strip())
    if match is None:
        errors.append(f"{location}: invalid OSIS coordinate {value!r}")
        return None
    osis, chapter_text, verse_text = match.groups()
    key = osis.lower()
    chapter, verse = int(chapter_text), int(verse_text)
    if chapter < 1 or verse < 1:
        errors.append(f"{location}: chapter and verse numbers must be positive")
        return None
    if catalog is not None:
        chapter_map = catalog.get(key)
        if chapter_map is None:
            errors.append(f"{location}: book {osis!r} is absent from eng.vrs/catalog")
        elif chapter not in chapter_map:
            errors.append(f"{location}: chapter {chapter} is absent for {osis}")
        elif verse < 1 or verse > chapter_map[chapter]:
            errors.append(
                f"{location}: verse {verse} is outside {osis}.{chapter} "
                f"(1..{chapter_map[chapter]})"
            )
    return f"{key}.{chapter}.{verse}"


def validate_document(
    document: Any,
    catalog: dict[str, dict[int, int]] | None = None,
    source_texts: dict[str, str] | None = None,
    *,
    enforce_query_count: bool = True,
) -> list[str]:
    """Return validation errors; `catalog` and `source_texts` are injectable."""
    errors: list[str] = []
    if not isinstance(document, dict):
        return ["document: expected a JSON object"]

    required_flags = {
        "draft_status": "generated_for_owner_review",
        "synthetic_only": True,
        "real_user_evidence": False,
        "frozen": False,
        "held_out_corpus": False,
        "aliases_tuned_from_queries": False,
    }
    for key, expected in required_flags.items():
        actual = document.get(key)
        if isinstance(expected, bool):
            valid = isinstance(actual, bool) and actual is expected
        else:
            valid = actual == expected
        if not valid:
            errors.append(f"document.{key}: must be {expected!r}")
    if (
        isinstance(document.get("schema_version"), bool)
        or document.get("schema_version") != 1
    ):
        errors.append("document.schema_version: expected 1")

    rubric = document.get("relevance_rubric")
    if not isinstance(rubric, dict) or any(
        not _is_text(rubric.get(str(score))) for score in (0, 1, 2)
    ):
        errors.append("document.relevance_rubric: define non-empty meanings for 0, 1, and 2")

    source = document.get("source_evidence")
    if not isinstance(source, dict):
        errors.append("document.source_evidence: expected an object")
    else:
        for key in ("module_id", "file", "license_note", "versification"):
            if not _is_text(source.get(key)):
                errors.append(f"document.source_evidence.{key}: required")
        if source.get("module_id") != "eng-kjv2006":
            errors.append("document.source_evidence.module_id: expected eng-kjv2006")
        if source.get("versification") != "eng":
            errors.append("document.source_evidence.versification: expected eng")

    queries = document.get("queries")
    if not isinstance(queries, list):
        return errors + ["document.queries: expected an array"]
    if enforce_query_count and not 30 <= len(queries) <= 50:
        errors.append(f"document.queries: expected 30-50 queries, found {len(queries)}")

    ids: dict[str, int] = {}
    normalized_queries: dict[str, int] = {}
    category_counts: Counter[str] = Counter()
    language_counts: Counter[str] = Counter()
    assigned: dict[str, dict[str, int]] = {"train": {}, "held_out": {}}

    for index, query in enumerate(queries):
        location = f"queries[{index}]"
        if not isinstance(query, dict):
            errors.append(f"{location}: expected an object")
            continue

        query_id = query.get("id")
        if not _is_text(query_id):
            errors.append(f"{location}.id: required")
        else:
            query_id = query_id.strip()
            if query_id in ids:
                errors.append(f"{location}.id: duplicate ID {query_id!r}")
            ids[query_id] = index

        language = query.get("language")
        if not isinstance(language, str) or language not in {"ru", "en"}:
            errors.append(f"{location}.language: expected 'ru' or 'en'")
        else:
            language_counts[language] += 1
            if _is_text(query_id) and not query_id.upper().startswith(
                "RU-" if language == "ru" else "EN-"
            ):
                errors.append(f"{location}.id: prefix does not match language {language!r}")

        text = query.get("query")
        if not _is_text(text):
            errors.append(f"{location}.query: required non-empty query")
        else:
            normalized = normalize_text(text)
            if normalized in normalized_queries:
                errors.append(
                    f"{location}.query: duplicate normalized query "
                    f"(also queries[{normalized_queries[normalized]}])"
                )
            normalized_queries[normalized] = index

        category = query.get("category")
        if not isinstance(category, str) or category not in CATEGORIES:
            errors.append(f"{location}.category: unsupported category {category!r}")
        else:
            category_counts[category] += 1

        provenance = query.get("provenance")
        if not isinstance(provenance, dict):
            errors.append(f"{location}.provenance: expected an object")
        else:
            if provenance.get("kind") != "synthetic_generated":
                errors.append(f"{location}.provenance.kind: must be synthetic_generated")
            if provenance.get("not_user_evidence") is not True:
                errors.append(f"{location}.provenance.not_user_evidence: must be true")
            if not _is_text(provenance.get("description")):
                errors.append(f"{location}.provenance.description: required")

        review_status = query.get("review_status")
        if not isinstance(review_status, str) or review_status not in REVIEW_STATUSES:
            errors.append(f"{location}.review_status: required supported review status")

        candidate_split = query.get("candidate_split", "unassigned")
        if not isinstance(candidate_split, str) or candidate_split not in CANDIDATE_SPLITS:
            errors.append(f"{location}.candidate_split: unsupported value {candidate_split!r}")
        elif candidate_split in assigned and _is_text(text):
            normalized = normalize_text(text)
            previous = assigned[candidate_split].get(normalized)
            if previous is not None:
                errors.append(
                    f"{location}.candidate_split: duplicate query within "
                    f"{candidate_split} (also queries[{previous}])"
                )
            assigned[candidate_split][normalized] = index

        sensitivity = query.get("sensitivity_flags", [])
        if not isinstance(sensitivity, list) or any(not _is_text(item) for item in sensitivity):
            errors.append(f"{location}.sensitivity_flags: expected an array of non-empty strings")
        elif sensitivity and not _is_text(query.get("review_note")):
            errors.append(f"{location}.review_note: required when sensitivity is flagged")

        expected = query.get("expected_passages")
        valid_expected_refs: set[str] = set()
        if not isinstance(expected, list) or not 3 <= len(expected) <= 8:
            errors.append(f"{location}.expected_passages: expected 3-8 passages")
            expected = expected if isinstance(expected, list) else []
        for passage_index, passage in enumerate(expected):
            passage_location = f"{location}.expected_passages[{passage_index}]"
            if not isinstance(passage, dict):
                errors.append(f"{passage_location}: expected an object")
                continue
            canonical_ref = _check_ref(
                passage.get("osis"), passage_location, catalog, errors
            )
            if canonical_ref is not None:
                if canonical_ref in valid_expected_refs:
                    errors.append(f"{passage_location}: duplicate expected coordinate {canonical_ref}")
                valid_expected_refs.add(canonical_ref)
                evidence = passage.get("evidence_source")
                if not isinstance(evidence, dict):
                    errors.append(f"{passage_location}.evidence_source: expected an object")
                else:
                    if evidence.get("module_id") != "eng-kjv2006":
                        errors.append(
                            f"{passage_location}.evidence_source.module_id: expected eng-kjv2006"
                        )
                    evidence_ref = evidence.get("osis")
                    if not _is_text(evidence_ref) or evidence_ref.lower() != canonical_ref:
                        errors.append(
                            f"{passage_location}.evidence_source.osis: must match passage coordinate"
                        )
                if source_texts is not None and canonical_ref not in source_texts:
                    errors.append(
                        f"{passage_location}: {canonical_ref} is missing from the local source module"
                    )
            score = passage.get("relevance")
            if isinstance(score, bool) or score not in (1, 2):
                errors.append(f"{passage_location}.relevance: expected 1 or 2")
            if not _is_text(passage.get("basis")):
                errors.append(f"{passage_location}.basis: required")

        misleading = query.get("misleading_hits")
        if not isinstance(misleading, list) or not 1 <= len(misleading) <= 3:
            errors.append(f"{location}.misleading_hits: expected 1-3 examples")
            misleading = misleading if isinstance(misleading, list) else []
        misleading_refs: set[str] = set()
        for hit_index, hit in enumerate(misleading):
            hit_location = f"{location}.misleading_hits[{hit_index}]"
            if not isinstance(hit, dict):
                errors.append(f"{hit_location}: expected an object")
                continue
            canonical_ref = _check_ref(hit.get("osis"), hit_location, catalog, errors)
            if canonical_ref is not None:
                if canonical_ref in valid_expected_refs:
                    errors.append(
                        f"{hit_location}: misleading coordinate is also an expected passage"
                    )
                if canonical_ref in misleading_refs:
                    errors.append(f"{hit_location}: duplicate misleading coordinate {canonical_ref}")
                misleading_refs.add(canonical_ref)
                if source_texts is not None and canonical_ref not in source_texts:
                    errors.append(
                        f"{hit_location}: {canonical_ref} is missing from the local source module"
                    )
            if hit.get("relevance") != 0:
                errors.append(f"{hit_location}.relevance: misleading hits must have relevance 0")
            if not _is_text(hit.get("reason")):
                errors.append(f"{hit_location}.reason: required")

    if queries and category_counts.keys() < CATEGORIES:
        missing = sorted(CATEGORIES - category_counts.keys())
        errors.append(f"document.queries: missing categories {', '.join(missing)}")

    train_queries = assigned["train"]
    held_out_queries = assigned["held_out"]
    split_overlap = train_queries.keys() & held_out_queries.keys()
    for normalized in sorted(split_overlap):
        errors.append(
            "document.queries: candidate train/held_out split overlap for "
            f"queries[{train_queries[normalized]}] and queries[{held_out_queries[normalized]}]"
        )

    if enforce_query_count and language_counts:
        total = sum(language_counts.values())
        russian_share = language_counts["ru"] / total
        if not 0.55 <= russian_share <= 0.65:
            errors.append(
                "document.queries: Russian/English mix should be approximately 60/40 "
                f"(found {language_counts['ru']}/{total} Russian)"
            )
    return errors


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("input", type=Path, help="JSON draft to validate")
    parser.add_argument(
        "--repo-root",
        type=Path,
        default=Path(__file__).resolve().parents[3],
        help="repository root (default: inferred from this script)",
    )
    parser.add_argument(
        "--data-dir",
        type=Path,
        default=Path(os.environ["STUDYBIBLE_DATA"]) if os.environ.get("STUDYBIBLE_DATA") else None,
        help="external data directory (defaults to STUDYBIBLE_DATA)",
    )
    parser.add_argument(
        "--show-source-text",
        action="store_true",
        help="print unique expected source verses from the local module",
    )
    args = parser.parse_args(argv)

    document = json.loads(args.input.read_text(encoding="utf-8"))
    catalog = load_coordinate_catalog(args.repo_root)
    source_texts: dict[str, str] | None = None
    source_path: Path | None = None
    if args.data_dir is not None:
        source_path = args.data_dir / "modules" / "eng-kjv2006.sb"
        if source_path.is_file():
            source_texts = load_source_texts(source_path, args.repo_root)

    if args.show_source_text and source_texts is not None:
        seen: set[str] = set()
        for query in document.get("queries", []):
            if not isinstance(query, dict):
                continue
            for passage in query.get("expected_passages", []):
                if not isinstance(passage, dict) or not _is_text(passage.get("osis")):
                    continue
                ref = passage["osis"]
                key = ref.lower()
                if key not in seen:
                    seen.add(key)
                    print(f"{ref}\t{source_texts.get(key, '')}")

    errors = validate_document(document, catalog, source_texts)
    if errors:
        for error in errors:
            print(f"ERROR: {error}", file=sys.stderr)
        return 1

    queries = document["queries"]
    counts = Counter(query["language"] for query in queries)
    categories = Counter(query["category"] for query in queries)
    print(
        f"VALID draft: {len(queries)} synthetic queries "
        f"(RU {counts['ru']}, EN {counts['en']}); "
        f"{len(categories)} categories"
    )
    print("Coordinate catalog: data/profiles/books.tsv + data/versification/eng.vrs")
    if source_texts is not None:
        print(
            f"Source evidence: checked against read-only {source_path} "
            f"({len(source_texts)} verse records available)"
        )
    else:
        print("Source evidence: catalog coordinates checked; local module text check skipped")

    for category, count in sorted(categories.items()):
        print(f"  {category}: {count}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
