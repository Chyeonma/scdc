"""Compare a single SVM trained with extra Facebook examples against v3."""

import argparse
import json
from collections import Counter
from itertools import product

import joblib
import numpy as np
from sklearn.metrics import classification_report, confusion_matrix
from sklearn.svm import LinearSVC

from assets import ROOT
from facebook import OUT, unique_splits
from language import LABELS
from retrain import extra
from train import split
from tune import vectorizers, sample_weights
from scipy.sparse import csr_matrix, hstack

# (regularization C, Facebook weight, TDTU sensitive, TDTU clean, balance)
TRIALS = [
    (0.15, 0.25, 0.9, 0.75, 0.85),
    (0.15, 0.65, 0.9, 0.75, 0.85),
    (0.20, 1, 0.6, 0.16, 1),
    (0.10, 0.45, 0.4, 0.2, 0.9),
    (0.20, 1.35, 0.9, 0.75, 0.85),
    (0.15, 0.8, 0.7, 0.4, 1),
]


def make_data():
    seen = set()
    x, y = split("train", seen)
    split("validation", seen)
    split("test", seen)
    rows = extra(seen, 32000)
    x.extend(s for s, c, r in rows)
    y.extend(c for s, c, r in rows)
    fb = unique_splits(seen.union(x))
    x.extend(s for s, c in fb["train"])
    y.extend(c for s, c in fb["train"])
    features = vectorizers()
    for _, vector in features.transformer_list:
        vector.fit(x)
        vector.idf_ = vector.idf_**0.48
    return features, features.transform(x), y, fb


def scores(y, pred):
    cm = np.bincount(y * 3 + pred, minlength=9).reshape(3, 3)
    macro = (2 * cm.diagonal() / (cm.sum(0) + cm.sum(1))).mean()
    return cm, float(macro), float(cm.trace() / len(y))


def quality(pred, dy, short, fy):
    cm, macro, acc = scores(dy, pred[: len(dy)])
    subset, _, _ = scores(dy[short], pred[: len(dy)][short])
    recall = float((subset.diagonal() / subset.sum(1)).mean())
    ext, fmacro, facc = scores(fy, pred[len(dy) :])
    primary = 0.5 * macro + 0.3 * acc + 0.2 * recall
    return dict(
        score=0.8 * primary + 0.2 * fmacro,
        primary=primary,
        macro_f1=macro,
        accuracy=acc,
        short_balanced_accuracy=recall,
        confusion=cm.tolist(),
        facebook_macro_f1=fmacro,
        facebook_accuracy=facc,
        facebook_confusion=ext.tolist(),
    )


def select(decision, dy, short, fy, minimum=None):
    best = None
    clean = decision[: len(dy)][dy == 0]
    steps = range(-80, 21, 2) if minimum else range(-85, 26, 5)
    for off, hate in product(steps, repeat=2):
        offsets = [0, off / 100, hate / 100]
        flags = (clean + offsets).argmax(1)
        if np.count_nonzero(flags) > 102 or (flags == 2).sum() > 73:
            continue
        trial = quality((decision + offsets).argmax(1), dy, short, fy)
        if minimum and any(
            trial[k] < minimum[k]
            for k in (
                "accuracy",
                "macro_f1",
                "facebook_macro_f1",
                "short_balanced_accuracy",
            )
        ):
            continue
        if best is None or trial["score"] > best["score"]:
            best = dict(trial, offsets=offsets)
    return best


def report(model, x, y):
    features, svm = model
    pred = svm.predict(features.transform(x))
    return dict(
        report=classification_report(y, pred, target_names=LABELS, output_dict=True),
        confusion=confusion_matrix(y, pred).tolist(),
    )


def source_weights(
    features, training, y, orig, start, validation, dy, short, fy, previous
):
    # Fit two source-specific intercepts so differences in label prevalence
    # between auxiliary corpora need not be explained by word weights.
    columns = np.zeros((len(y), 2), dtype=np.float32)
    columns[orig:start, 0] = 0.2
    columns[start:, 1] = 0.2
    matrix = hstack([training, csr_matrix(columns)], format="csr")
    trials = []
    best = None
    for c, w, off, tdtu, power in [
        (0.15, 0.5, 1, 0.75, 0.85),
        (0.15, 1, 1, 0.75, 0.85),
        (0.2, 0.65, 1.2, 0.3, 1),
        (0.25, 0.35, 1.3, 0.6, 0.95),
        (0.15, 0.18, 1.15, 0.75, 0.85),
    ]:
        base = sample_weights(y[:start], orig, 0.9, tdtu, power)
        weights = np.concatenate((base, np.where(y[start:] == 1, off, 1) * w))
        model = LinearSVC(C=c, dual=True, random_state=42, max_iter=2500)
        model.fit(matrix, y, sample_weight=weights)
        # Incoming messages have neither source marker.
        model.coef_ = model.coef_[:, :-2].copy()
        model.n_features_in_ = training.shape[1]
        trial = select(model.decision_function(validation), dy, short, fy, previous)
        if trial is None:
            continue
        trial.update(C=c, facebook=w, offensive=off, tdtu_clean=tdtu, power=power)
        trials.append(trial)
        if best is None or trial["score"] > best["score"]:
            best = trial
            chosen = model
    (OUT / "weighted_validation.json").write_text(
        json.dumps(dict(trials=trials, chosen=best), indent=2) + "\n"
    )
    if best is None:
        print("No source weighting met all validation criteria.")
        return
    chosen.intercept_ += np.array(best["offsets"])
    joblib.dump((features, chosen), OUT / "weighted.joblib", compress=2)
    return features, chosen


def train(features, training, y, fb, weighted=False):
    seen = set()
    orig = len(split("train", seen)[0])
    dx, dy = split("validation", seen)
    tx, ty = split("test", seen)
    dx_all = dx + [s for s, c in fb["val"]]
    short = np.array([10 <= len(s) <= 42 for s in dx])
    dy, fy = np.array(dy), np.array([c for s, c in fb["val"]])
    baseline = joblib.load(ROOT / "round3/candidate.joblib")
    old = quality(baseline[1].predict(baseline[0].transform(dx_all)), dy, short, fy)
    print("baseline", old, flush=True)
    base_info = json.loads((ROOT / "round3/metrics.json").read_text())
    info = dict(
        counts=[len(y), len(dx), len(tx)],
        original=orig,
        extra=len(y) - orig,
        source=dict(base_info["source"], facebook=len(fb["train"])),
        classes=dict(Counter(y)),
        labels=LABELS,
        facebook_splits={k: len(v) for k, v in fb.items()},
        previous_validation=old,
        validation=[],
    )
    start = len(y) - len(fb["train"])
    y = np.array(y)
    validation = features.transform(dx_all)
    if weighted:
        selected = source_weights(
            features, training, y, orig, start, validation, dy, short, fy, old
        )
        if selected is not None:
            fx, ft = zip(*fb["test"])
            result = report(selected, tx, ty)
            result["facebook_test"] = report(selected, fx, ft)
            (OUT / "weighted_test.json").write_text(json.dumps(result, indent=2) + "\n")
        return
    best = None
    for c, facebook, sensitive, clean, power in TRIALS:
        weights = np.ones(len(y))
        weights[orig:start] = np.where(y[orig:start] == 0, clean, sensitive)
        weights[start:] = facebook
        totals = np.bincount(y, weights=weights)
        weights *= (totals.sum() / (3 * totals))[y] ** power
        model = LinearSVC(C=c, dual=True, random_state=42, max_iter=2500)
        model.fit(training, y, sample_weight=weights)
        trial = select(model.decision_function(validation), dy, short, fy)
        if trial is None:
            continue
        trial.update(
            C=c,
            facebook=facebook,
            extra_clean=clean,
            extra_sensitive=sensitive,
            power=power,
        )
        print(trial, flush=True)
        info["validation"].append(trial)
        if best is None or trial["score"] > info["chosen"]["score"]:
            model.intercept_ += np.array(trial["offsets"])
            best = (features, model)
            info["chosen"] = trial
    if best is None:
        raise ValueError("No model passed the validation limits")
    joblib.dump(best, OUT / "candidate.joblib", compress=2)
    print("chosen", info["chosen"], flush=True)
    info.update(report(best, tx, ty))
    fx, ft = zip(*fb["test"])
    info["facebook_test"] = {
        name: report(m, fx, ft)
        for name, m in [("previous", baseline), ("candidate", best)]
    }
    (OUT / "metrics.json").write_text(json.dumps(info, indent=2) + "\n")
    print(info["confusion"], info["report"]["accuracy"], flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--source-weights", action="store_true")
    args = parser.parse_args()
    train(*make_data(), weighted=args.source_weights)
