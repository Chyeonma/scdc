"""Train a candidate with additional Vietnamese comments, never overwrite deployed weights."""

import json
import random
import re
import shutil
from collections import Counter
from itertools import product
from urllib.request import urlopen

import duckdb
import joblib
import numpy as np
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.metrics import classification_report, confusion_matrix, f1_score
from sklearn.pipeline import FeatureUnion
from sklearn.svm import LinearSVC

from assets import ROOT, check
from language import LABELS, normalize
from train import split

OUT = ROOT / "round2"
URL = (
    "https://huggingface.co/datasets/BonTori/ViHatePhoBERT-TDTU/resolve/"
    "536916d299cb9a69f0c6525dae308b1db4c58026/data/train-00000-of-00001.parquet"
)
SHA = "9c48e9805da6adbaea323189858713b456b8b30b533292e7f2d9a529fa08ab7b"


def key(s):
    return re.sub(r"[\W_]+", "", normalize(s))


def extra(seen, clean_limit=10000):
    path = OUT / "tdtu.parquet"
    if not path.exists():
        with urlopen(URL, timeout=90) as response, path.open("wb") as output:
            shutil.copyfileobj(response, output)
    if not check(path, SHA):
        raise ValueError("Unexpected parquet checksum")
    blocked = {key(s) for s in seen}
    db = duckdb.connect(config={"threads": 1, "memory_limit": "180MB"})
    rows = db.execute(
        """SELECT text, label, source FROM read_parquet(?)
        WHERE source IN ('tdtu_youtube','tdtu_voz') AND length(text) BETWEEN 4 AND 300""",
        [str(path)],
    ).fetchall()
    db.close()
    candidates = {}
    for text, label, source in rows:
        if label not in range(len(LABELS)):
            raise ValueError("Unexpected class in training data")
        text = normalize(text)
        k = key(text)
        if k in blocked or len(k) < 4 or not any(c.isalpha() for c in k):
            continue
        if k in candidates and candidates[k][1] != label:
            del candidates[k]
            blocked.add(k)
            continue
        candidates.setdefault(k, (text, label, source))
    # Cap the majority class and keep both minority classes.
    rows = sorted(candidates.values())
    selected = random.Random(42).sample([r for r in rows if r[1] == 0], clean_limit)
    selected.extend(r for r in rows if r[1] in (1, 2))
    return selected


def train():
    OUT.mkdir(parents=True, exist_ok=True)
    seen = set()
    x, y = split("train", seen)
    dx, dy = split("validation", seen)
    tx, ty = split("test", seen)
    rows = extra(seen)
    orig = len(x)
    x.extend(r[0] for r in rows)
    y.extend(r[1] for r in rows)
    if set(y) != set(range(len(LABELS))):
        raise ValueError("Expected just the three ViHSD labels")
    info = dict(
        counts=[len(y), len(dy), len(ty)],
        original=orig,
        extra=len(rows),
        source=dict(Counter(r[2] for r in rows)),
        classes=dict(Counter(y)),
        labels=LABELS,
        validation=[],
    )
    print(info, flush=True)
    best = -1
    y = np.array(y)
    for mode in ("char_wb", "char"):
        opts = dict(sublinear_tf=True, dtype=np.float32)
        features = FeatureUnion(
            [
                (
                    "words",
                    TfidfVectorizer(min_df=2, ngram_range=(1, 2), token_pattern=r"(?u)\b\w+\b", **opts),
                ),
                (
                    "chars",
                    TfidfVectorizer(
                        min_df=3, analyzer=mode, ngram_range=(3, 5), max_features=160000, **opts
                    ),
                ),
            ]
        )
        train_x = features.fit_transform(x)
        dev = features.transform(dx)
        print(mode, train_x.shape, flush=True)
        for c, weight in product((0.05, 0.15, 0.45), (0.25, 0.7)):
            weights = np.ones(len(y))
            weights[orig:] = weight
            totals = np.bincount(y, weights=weights)
            weights *= (totals.sum() / (3 * totals))[y]
            svm = LinearSVC(C=c, dual=True, random_state=42, max_iter=2500)
            svm.fit(train_x, y, sample_weight=weights)
            scores = svm.decision_function(dev)
            # Choose class offsets only from validation, never from test or OCR labels.
            score, b1, b2 = max(
                (float(f1_score(dy, (scores + [0, u, v]).argmax(1), average="macro")), u, v)
                for u, v in product((-0.08, 0, 0.08, 0.16), repeat=2)
            )
            trial = dict(mode=mode, C=c, weight=weight, offsets=[0, b1, b2], macro_f1=score)
            print(trial, flush=True)
            info["validation"].append(trial)
            if score > best:
                best = score
                info["chosen"] = trial
                svm.intercept_ += np.array([0, b1, b2])
                joblib.dump((features, svm), OUT / "candidate.tmp", compress=2)
                (OUT / "candidate.tmp").replace(OUT / "candidate.joblib")
        del train_x, dev, features
    features, model = joblib.load(OUT / "candidate.joblib")
    pred = model.predict(features.transform(tx))
    info.update(
        report=classification_report(ty, pred, target_names=LABELS, output_dict=True),
        confusion=confusion_matrix(ty, pred).tolist(),
    )
    (OUT / "metrics.json").write_text(json.dumps(info, indent=2) + "\n")
    print("selected", info["chosen"], info["report"], flush=True)


if __name__ == "__main__":
    train()
