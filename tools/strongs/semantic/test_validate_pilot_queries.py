"""Unit tests for synthetic pilot-query validation."""

from __future__ import annotations

import unittest

from validate_pilot_queries import validate_document


def sample_document() -> dict:
    queries = []
    for index, category in enumerate(
        (
            "everyday_life",
            "remembered_passage",
            "biblical_theological",
            "named_entity_event",
        ),
        start=1,
    ):
        queries.append(
            {
                "id": f"RU-EL-{index:03}",
                "language": "ru",
                "query": f"Синтетический запрос {index}",
                "category": category,
                "provenance": {
                    "kind": "synthetic_generated",
                    "not_user_evidence": True,
                    "description": "Unit-test sample; not supplied by a user.",
                },
                "review_status": "needs_owner_review",
                "candidate_split": "unassigned",
                "sensitivity_flags": [],
                "expected_passages": [
                    {
                        "osis": f"Gen.1.{verse}",
                        "relevance": 2 if verse == 1 else 1,
                        "evidence_source": {
                            "module_id": "eng-kjv2006",
                            "osis": f"Gen.1.{verse}",
                        },
                        "basis": "Synthetic test evidence.",
                    }
                    for verse in (1, 2, 3)
                ],
                "misleading_hits": [
                    {
                        "osis": "Gen.2.1",
                        "relevance": 0,
                        "reason": "Test example of an unrelated coordinate.",
                    }
                ],
            }
        )
    return {
        "schema_version": 1,
        "draft_status": "generated_for_owner_review",
        "synthetic_only": True,
        "real_user_evidence": False,
        "frozen": False,
        "held_out_corpus": False,
        "aliases_tuned_from_queries": False,
        "source_evidence": {
            "module_id": "eng-kjv2006",
            "file": "modules/eng-kjv2006.sb",
            "license_note": "Local KJV 1769 module; public domain outside the UK.",
            "versification": "eng",
        },
        "relevance_rubric": {
            "0": "Not relevant or misleading.",
            "1": "Related context, but not a direct answer.",
            "2": "Directly relevant passage.",
        },
        "queries": queries,
    }


CATALOG = {
    "gen": {1: 31, 2: 25},
}
SOURCE_TEXTS = {
    f"gen.1.{verse}": "Sample fixture text for a verse."
    for verse in range(1, 4)
}
SOURCE_TEXTS["gen.2.1"] = "Sample fixture text for a misleading example."


class ValidatePilotQueriesTests(unittest.TestCase):
    def errors(self, document: dict) -> list[str]:
        return validate_document(
            document,
            CATALOG,
            SOURCE_TEXTS,
            enforce_query_count=False,
        )

    def test_valid_synthetic_draft(self) -> None:
        self.assertEqual(self.errors(sample_document()), [])

    def test_missing_required_provenance_and_review_status(self) -> None:
        document = sample_document()
        del document["queries"][0]["provenance"]
        del document["queries"][0]["review_status"]
        errors = self.errors(document)
        self.assertTrue(any("provenance" in error for error in errors))
        self.assertTrue(any("review_status" in error for error in errors))

    def test_rejects_bad_language_and_invalid_eng_coordinate(self) -> None:
        document = sample_document()
        document["queries"][0]["language"] = "fr"
        document["queries"][0]["expected_passages"][0]["osis"] = "Gen.99.1"
        errors = self.errors(document)
        self.assertTrue(any("language" in error for error in errors))
        self.assertTrue(any("chapter 99" in error for error in errors))

    def test_rejects_duplicate_ids_and_normalized_queries(self) -> None:
        document = sample_document()
        document["queries"][1]["id"] = document["queries"][0]["id"]
        document["queries"][1]["query"] = "  СИНТЕТИЧЕСКИЙ   ЗАПРОС 1 "
        errors = self.errors(document)
        self.assertTrue(any("duplicate ID" in error for error in errors))
        self.assertTrue(any("duplicate normalized query" in error for error in errors))

    def test_candidate_train_and_held_out_are_disjoint(self) -> None:
        document = sample_document()
        document["queries"][0]["candidate_split"] = "train"
        document["queries"][1]["candidate_split"] = "held_out"
        document["queries"][1]["query"] = document["queries"][0]["query"]
        errors = self.errors(document)
        self.assertTrue(any("train/held_out split overlap" in error for error in errors))

    def test_rejects_malformed_expected_and_misleading_examples(self) -> None:
        document = sample_document()
        document["queries"][0]["expected_passages"] = []
        document["queries"][0]["misleading_hits"][0]["relevance"] = 1
        errors = self.errors(document)
        self.assertTrue(any("expected 3-8 passages" in error for error in errors))
        self.assertTrue(any("misleading hits must have relevance 0" in error for error in errors))

    def test_source_evidence_coordinate_must_match_passage(self) -> None:
        document = sample_document()
        document["queries"][0]["expected_passages"][0]["evidence_source"]["osis"] = "Gen.1.4"
        errors = self.errors(document)
        self.assertTrue(any("must match passage coordinate" in error for error in errors))

    def test_sensitive_query_requires_review_note(self) -> None:
        document = sample_document()
        document["queries"][0]["sensitivity_flags"] = ["mental_health"]
        errors = self.errors(document)
        self.assertTrue(any("review_note: required" in error for error in errors))

    def test_malformed_rows_do_not_crash(self) -> None:
        document = sample_document()
        document["queries"][0]["expected_passages"][1] = None
        self.assertTrue(self.errors(document))


if __name__ == "__main__":
    unittest.main()
