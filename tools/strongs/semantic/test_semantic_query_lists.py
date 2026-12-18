"""Синхронность служебных списков разбора запроса Rust ↔ Python."""

from __future__ import annotations

import re
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[3]
RUST = ROOT / "apps/studybible-flutter/rust/src/api/semantic.rs"
STEP05 = ROOT / "tools/strongs/semantic/step05_eval.py"
STEP08 = ROOT / "tools/strongs/semantic/step08_gateb.py"


def rust_array(source: str, name: str) -> set[str]:
    block = source.split(f"const {name}: &[&str] = &[", 1)[1].split("];", 1)[0]
    return set(re.findall(r'"([^"]+)"', block))


def py_triple_set(source: str, name: str) -> set[str]:
    block = source.split(f'{name} = set("""', 1)[1].split('""".split())', 1)[0]
    return set(block.split())


class SemanticQueryListsTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.rust = RUST.read_text(encoding="utf-8")
        cls.step05 = STEP05.read_text(encoding="utf-8")
        cls.step08 = STEP08.read_text(encoding="utf-8")

    def test_fn_extra_matches_runtime(self) -> None:
        self.assertEqual(py_triple_set(self.step05, "FN_EXTRA"), rust_array(self.rust, "FN_EXTRA"))

    def test_boilerplate_matches_runtime(self) -> None:
        self.assertEqual(py_triple_set(self.step05, "BOILERPLATE"), rust_array(self.rust, "BOILERPLATE"))

    def test_match_stop_matches_runtime(self) -> None:
        block = re.search(r"MATCH_STOP = \{(.*?)\n\}", self.step05, re.S)
        self.assertIsNotNone(block)
        python_set = set(re.findall(r'"([^"]+)"', block.group(1)))
        self.assertEqual(python_set, rust_array(self.rust, "STOP"))

    def test_gateb_reuses_step05_fn_extra(self) -> None:
        self.assertIn("FN_EXTRA = base.FN_EXTRA", self.step08)


if __name__ == "__main__":
    unittest.main()
