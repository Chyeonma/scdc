"""Small, offline tests for adding a new corpus without contaminating the evaluation."""

import hashlib
import tempfile
import unittest
import zipfile
from pathlib import Path
from unittest.mock import patch

import numpy as np

import facebook
from expand import select


class CorpusTests(unittest.TestCase):
    def test_holdout_precedence_and_conflicts(self):
        source = {
            "test": "Chào bạn,0.0\n",
            "val": "chao ban!,1.0\nKhông sao,0.0\n",
            "train": (
                "KO SAO!,2.0\nchào bạn,0.0\nXin chào,0.0\n"
                "câu trùng,1.0\ncâu trùng!,2.0\ncâu khác,1.0\nCâu khác,1.0\n"
            ),
        }
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            files = {}
            with zipfile.ZipFile(root / "kag.zip", "w") as z:
                for name, text in source.items():
                    raw = ("cmt_col,labels\n" + text).encode()
                    z.writestr(name + "_df.csv", raw)
                    files[name] = hashlib.sha256(raw).hexdigest()
            with (
                patch.object(facebook, "OUT", root),
                patch.object(facebook, "FILES", files),
            ):
                result = facebook.unique_splits(["xin chao"])
                self.assertEqual(
                    result,
                    {
                        "test": [("chào bạn", 0)],
                        "val": [("không sao", 0)],
                        "train": [("câu khác", 1)],
                    },
                )
                files["train"] = "incorrect"
                with self.assertRaises(ValueError):
                    facebook.unique_splits([])

    def test_reject_high_clean_error(self):
        labels = np.array([0] * 105 + [1, 2])
        scores = np.tile([0.0, 0.0, 3.0], (len(labels) + 3, 1))
        result = select(scores, labels, np.ones_like(labels, dtype=bool), np.arange(3))
        self.assertIsNone(result)
