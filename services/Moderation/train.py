"""Fit a single multi-class linear SVM, selecting C on validation only."""
import csv
import json
import joblib
import numpy as np
from sklearn.feature_extraction.text import TfidfVectorizer
from sklearn.metrics import classification_report, confusion_matrix, f1_score
from sklearn.pipeline import FeatureUnion
from sklearn.svm import LinearSVC

from assets import DATA, MODELS
from language import LABELS, normalize


def split(name, seen):
    texts, labels = [], []
    with (DATA / (name + ".csv")).open(encoding="utf-8-sig", newline="") as f:
        for row in csv.DictReader(f):
            text = normalize(row["free_text"])
            if text and text not in seen:
                texts.append(text)
                labels.append(int(row["label_id"]))
    seen.update(texts)
    return texts, labels


def train():
    seen = set()
    train_x, train_y = split("train", seen)
    dev_x, dev_y = split("validation", seen)
    test_x, test_y = split("test", seen)
    params = dict(min_df=2, sublinear_tf=True, dtype=np.float32)
    features = FeatureUnion([
        ("words", TfidfVectorizer(ngram_range=(1, 2), token_pattern=r"(?u)\b\w+\b", **params)),
        ("chars", TfidfVectorizer(analyzer="char_wb", ngram_range=(3, 5), **params)),
    ])
    train_matrix = features.fit_transform(train_x)
    dev_matrix = features.transform(dev_x)
    validation = {}
    best = None
    for c in (0.1, 1.0):
        model = LinearSVC(C=c, class_weight="balanced", dual=True, max_iter=5000, random_state=42)
        model.fit(train_matrix, train_y)
        validation[c] = f1_score(dev_y, model.predict(dev_matrix), average="macro")
        print("C", c, "validation macro-F1", validation[c], flush=True)
        if best is None or validation[c] > validation[best.C]:
            best = model
    predictions = best.predict(features.transform(test_x))
    metrics = dict(counts=[len(train_y), len(dev_y), len(test_y)], validation=validation,
                   C=best.C, labels=LABELS, confusion=confusion_matrix(test_y, predictions).tolist(),
                   report=classification_report(test_y, predictions, target_names=LABELS, output_dict=True))
    MODELS.mkdir(parents=True, exist_ok=True)
    joblib.dump((features, best), MODELS/"svm.tmp", compress=2)
    (MODELS/"svm.tmp").replace(MODELS/"svm.joblib")
    (MODELS/"metrics.json").write_text(json.dumps(metrics, indent=2) + "\n")
    print(json.dumps(metrics, indent=2))


if __name__ == "__main__":
    train()
