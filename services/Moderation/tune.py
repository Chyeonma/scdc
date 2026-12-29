"""Select the single TF-IDF + Linear SVM on ViHSD validation, then evaluate once."""

import json
from collections import Counter
from itertools import product

import joblib
import numpy as np
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.metrics import classification_report, confusion_matrix
from sklearn.pipeline import FeatureUnion
from sklearn.svm import LinearSVC

from assets import ROOT
from language import LABELS, chat_text, unaccented
from retrain import extra
from train import split

FOLDER = ROOT / "round3"
# C, weight of extra offensive/hateful examples, weight of extra clean examples,
# and exponent for inverse class frequency weighting.
TRIALS = [
    (0.20, 0.60, 0.16, 1),
    (0.10, 0.30, 0.1, 0.85),
    (0.45, 0.5, 0.12, 0.9),
    (0.14, 0.7, 0.4, 1),
    (0.15, 0.9, 0.75, 0.85),
    (0.08, 0.3, 0.2, 1),
]


def vectorizers():
    common = dict(sublinear_tf=True, dtype=np.float32)
    words = dict(ngram_range=(1, 2), token_pattern=r"(?u)\b\w+\b")
    return FeatureUnion(
        [
            (
                "words",
                TfidfVectorizer(preprocessor=chat_text, min_df=2, **words, **common),
            ),
            (
                "chars",
                TfidfVectorizer(
                    preprocessor=chat_text,
                    min_df=3,
                    analyzer="char_wb",
                    ngram_range=(3, 5),
                    max_features=160000,
                    **common,
                ),
            ),
            (
                "fold",
                TfidfVectorizer(preprocessor=unaccented, min_df=3, **words, **common),
            ),
        ],
        transformer_weights={"chars": 0.9, "fold": 0.55},
    )


def sample_weights(y, original, sensitive, clean, power):
    weights = np.ones(len(y))
    weights[original:] = np.where(y[original:] == 0, clean, sensitive)
    totals = np.bincount(y, weights=weights)
    return weights * (totals.sum() / (3 * totals))[y] ** power


def select_offsets(scores, truth, short):
    # Keep the same validation false-positive limits as the previous release.
    best = None
    for off, hate in product(range(-80, 26, 5), repeat=2):
        delta = [0, off / 100, hate / 100]
        pairs = truth * 3 + (scores + delta).argmax(1)
        cm = np.bincount(pairs, minlength=9).reshape(3, 3)
        if cm[0, 1:].sum() > 102 or cm[0, 2] > 73:
            continue
        subset = np.bincount(pairs[short], minlength=9).reshape(3, 3)
        recall = (subset.diagonal() / subset.sum(1)).mean()
        macro = (2 * cm.diagonal() / (cm.sum(0) + cm.sum(1))).mean()
        acc = cm.trace() / len(truth)
        score = 0.5 * macro + 0.3 * acc + 0.2 * recall
        if best is None or score > best["score"]:
            best = dict(
                score=float(score),
                macro_f1=float(macro),
                accuracy=float(acc),
                short_balanced_accuracy=float(recall),
                offsets=delta,
                confusion=cm.tolist(),
            )
    return best


def train():
    FOLDER.mkdir(parents=True, exist_ok=True)
    seen = set()
    x, y = split("train", seen)
    dx, dy = split("validation", seen)
    tx, ty = split("test", seen)
    original = len(x)
    rows = extra(seen, clean_limit=32000)
    x.extend(row[0] for row in rows)
    y.extend(row[1] for row in rows)
    info = dict(
        counts=[len(x), len(dx), len(tx)],
        original=original,
        extra=len(rows),
        source=dict(Counter(row[2] for row in rows)),
        classes=dict(Counter(y)),
        labels=LABELS,
        augmented=0,
        validation=[],
    )
    y, dy = np.array(y), np.array(dy)
    short = np.array([10 <= len(s) <= 42 for s in dx])
    features = vectorizers()
    for _, vector in features.transformer_list:
        vector.fit(x)
        # Dampen the influence of rare spellings while preserving IDF order.
        vector.idf_ = vector.idf_**0.48
    training = features.transform(x)
    validation = features.transform(dx)
    best = None
    for c, sensitive, clean, power in TRIALS:
        weights = sample_weights(y, original, sensitive, clean, power)
        svm = LinearSVC(C=c, dual=True, random_state=42, max_iter=2500)
        svm.fit(training, y, sample_weight=weights)
        result = select_offsets(svm.decision_function(validation), dy, short)
        if result is None:
            continue
        result.update(
            variant="norm",
            C=c,
            extra_sensitive=sensitive,
            extra_clean=clean,
            power=power,
        )
        info["validation"].append(result)
        print(result, flush=True)
        if best is None or result["score"] > info["chosen"]["score"]:
            info["chosen"] = result
            svm.intercept_ += np.array(result["offsets"])
            best = svm
    if best is None:
        raise ValueError("No model passed the validation limits")
    joblib.dump((features, best), FOLDER / "candidate.joblib", compress=2)
    pred = best.predict(features.transform(tx))
    info.update(
        report=classification_report(ty, pred, target_names=LABELS, output_dict=True),
        confusion=confusion_matrix(ty, pred).tolist(),
    )
    (FOLDER / "metrics.json").write_text(json.dumps(info, indent=2) + "\n")
    print(info["report"], flush=True)


if __name__ == "__main__":
    train()
