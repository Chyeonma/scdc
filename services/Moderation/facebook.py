"""Load the pinned Facebook splits for academic model comparison."""

import csv
import hashlib
import io
import shutil
import zipfile
from collections import Counter
from urllib.request import urlopen

from assets import ROOT
from language import normalize, unaccented
from retrain import key

OUT = ROOT / "round4"
URL = "https://www.kaggle.com/api/v1/datasets/download/cthng123/hate-speech-detection-vietnamese?datasetVersionNumber=1"
FILES = {
    "test": "6803584a1ce4d6992b9d68fbf1093c1f2b35a1023aaf26f883f1775ab09f9a25",
    "val": "2f06c97d03d4502555964d5a20d80d96156fea0be73740ba5b81a33d3bf723e4",
    "train": "021ce0cc00a3b7bc87f1c58b2a3a3509b620975f578d4788e997a592155ea0e4",
}


def unique_splits(existing):
    # Hold out test and validation keys before admitting any training examples.
    used = {key(unaccented(s)) for s in existing}
    OUT.mkdir(parents=True, exist_ok=True)
    archive = OUT / "kag.zip"
    if not archive.exists():
        temp = archive.with_suffix(".tmp")
        with urlopen(URL, timeout=60) as source, temp.open("wb") as dest:
            shutil.copyfileobj(source, dest)
        temp.replace(archive)
    splits = {}
    with zipfile.ZipFile(archive) as z:
        for name, digest in FILES.items():
            path = name + "_df.csv"
            if z.getinfo(path).file_size > 1_000_000:
                raise ValueError("Unexpected CSV size")
            data = z.read(path)
            if hashlib.sha256(data).hexdigest() != digest:
                raise ValueError(f"Unexpected contents in {path}")
            examples = {}
            dropped = Counter()
            for row in csv.DictReader(io.StringIO(data.decode("utf-8"))):
                label = {"0.0": 0, "1.0": 1, "2.0": 2}[row["labels"]]
                text = normalize(row["cmt_col"])
                k = key(unaccented(text))
                if len(k) < 4 or not any(ch.isalpha() for ch in k):
                    dropped["short_or_empty"] += 1
                elif k in used:
                    dropped["other_split_or_source"] += 1
                elif k in examples:
                    dropped["duplicate"] += 1
                    if examples[k] and examples[k][1] != label:
                        examples[k] = None
                        dropped["conflict"] += 1
                else:
                    examples[k] = (text, label)
            used.update(examples)
            splits[name] = [r for r in examples.values() if r]
            print(
                name,
                len(splits[name]),
                Counter(t for s, t in splits[name]),
                dropped,
                flush=True,
            )
    return splits
