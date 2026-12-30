"""Choose SVM class offsets on validation with a false-positive budget from the old classifier."""

import json
from itertools import product

import joblib
import numpy as np
from sklearn.metrics import classification_report, confusion_matrix, f1_score

from assets import ROOT
from language import LABELS
from train import split


def main():
    folder = ROOT / "round2"
    seen = set()
    split("train", seen)
    dx, dy = split("validation", seen)
    old_features, old_model = joblib.load(folder / "baseline.joblib")
    features, model = joblib.load(folder / "candidate.joblib")
    y = np.array(dy)
    original = old_model.predict(old_features.transform(dx))
    limit = int(np.count_nonzero(original[y == 0]))
    reject_limit = int(np.sum(original[y == 0] == 2))
    scores = model.decision_function(features.transform(dx))

    def candidates():
        for off, hate in product(range(0, 61, 2), repeat=2):
            adjusted = scores - [0, off / 100, hate / 100]
            labels = adjusted.argmax(axis=1)
            clean = labels[y == 0]
            if np.count_nonzero(clean) <= limit and np.sum(clean == 2) <= reject_limit:
                yield (
                    float(f1_score(y, labels, average="macro")),
                    float((labels == y).mean()),
                    off,
                    hate,
                )

    macro, acc, off, hate = max(candidates())
    model.intercept_ -= np.array([0, off / 100, hate / 100])
    params = dict(
        validation_macro=macro,
        validation_accuracy=acc,
        max_clean_flags=limit,
        max_clean_rejections=reject_limit,
        adjustment=[0, -off / 100, -hate / 100],
    )
    print(params, flush=True)
    joblib.dump((features, model), folder / "calibrated.joblib", compress=2)
    tx, ty = split("test", seen)
    pred = model.predict(features.transform(tx))
    info = json.loads((folder / "metrics.json").read_text())
    info.update(
        calibration=params,
        report=classification_report(ty, pred, target_names=LABELS, output_dict=True),
        confusion=confusion_matrix(ty, pred).tolist(),
    )
    (folder / "calibrated.json").write_text(json.dumps(info, indent=2) + "\n")
    print(info["report"], info["confusion"])


if __name__ == "__main__":
    main()
