"""Replay a balanced OCR benchmark through the actual SCDC endpoint."""

import argparse
import base64
import io
import json
import random
import unicodedata
from collections import Counter

import joblib
import numpy as np
from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from app import app
from assets import ROOT
from language import LABELS, classify
from train import split


def distance(a, b):
    row = list(range(len(b) + 1))
    for i, x in enumerate(a, 1):
        prev = row
        row = [i]
        for j, y in enumerate(b, 1):
            row.append(min(row[-1] + 1, prev[j] + 1, prev[j - 1] + (x != y)))
    return row[-1]


def render(s, i):
    font = ImageFont.truetype(
        ["DejaVuSans.ttf", "LiberationSans-Regular.ttf"][i % 2], [20, 26, 32][i % 3]
    )
    dark = (i // 2) % 2
    img = Image.new(
        "RGB", (int(font.getlength(s)) + 48, 80), "#172331" if dark else "#f5f8fb"
    )
    ImageDraw.Draw(img).text(
        (23, 39), s, font=font, anchor="lm", fill="#f1f8ff" if dark else "#10232c"
    )
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return base64.b64encode(buf.getvalue()).decode()


def challenge(s, i):
    font = ImageFont.truetype(
        ["DejaVuSans.ttf", "LiberationSans-Regular.ttf"][i % 2], [14, 17, 22][i % 3]
    )
    bg = 150 if i % 4 < 2 else 75
    fg = bg + (-1 if bg > 120 else 1) * [34, 53, 68][i % 3]
    img = Image.new("L", (int(font.getlength(s)) + 42, 80), bg)
    ImageDraw.Draw(img).text((20, 40), s, font=font, anchor="lm", fill=fg)
    pixels = np.array(img).astype(float)
    pixels += np.random.default_rng(12 + i).normal(0, 3, pixels.shape)
    img = Image.fromarray(pixels.clip(0, 255).astype("uint8")).convert("RGB")
    buf = io.BytesIO()
    img.save(buf, "PNG")
    return base64.b64encode(buf.getvalue()).decode()


def sample_ids(x, y, seed, per_class, omit=()):
    rng = random.Random(seed)
    ids = []
    for cls in range(3):
        candidates = [
            i
            for i, (s, t) in enumerate(zip(x, y))
            if i not in omit
            and t == cls
            and 10 <= len(s) <= 42
            and any(c.isalpha() for c in s)
            and all(c.isalnum() or c in " .,?!" for c in s)
        ]
        ids += rng.sample(candidates, per_class)
    rng.shuffle(ids)
    return ids


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--facebook",
        action="store_true",
        help="Compare the Facebook candidate against v3",
    )
    parser.add_argument(
        "--source-weights",
        action="store_true",
        help="Compare the source-weighted Facebook model against v3",
    )
    args = parser.parse_args()
    if args.source_weights:
        args.facebook = True
    folder = ROOT / ("round4" if args.facebook else "round3")
    seen = set()
    for name in ("train", "validation", "test"):
        x, y = split(name, seen)
    original = sample_ids(x, y, 20261228, 30)
    other = sample_ids(x, y, 1234, 60, set(original))
    difficult = sample_ids(x, y, 927, 12, set(original + other))
    groups = [("original", original), ("new", other), ("low_contrast", difficult)]
    if args.facebook:
        from facebook import unique_splits
        from retrain import extra

        rows = extra(seen, 32000)
        holdout = unique_splits(seen.union(s for s, c, r in rows))["test"]
        fx, fy = zip(*holdout)
        groups.append(("facebook", sample_ids(fx, fy, 491, 15)))
    info = {}
    with TestClient(app) as client:
        app.state.model = joblib.load(
            folder / ("weighted.joblib" if args.source_weights else "candidate.joblib")
        )
        baseline = joblib.load(
            ROOT
            / (
                "round3/candidate.joblib"
                if args.facebook
                else "round2/calibrated.joblib"
            )
        )
        pred = classify(app.state.model, x)
        info["runtime"] = {
            k: dict(Counter(p for p, t in zip(pred, y) if t == i))
            for i, k in enumerate(LABELS)
        }
        print("runtime", info["runtime"], flush=True)
        for name, ids in groups:
            if name == "facebook":
                x, y = fx, fy
                pred = classify(app.state.model, x)
            total = Counter()
            for n, i in enumerate(ids):
                s = x[i]
                draw = challenge if name == "low_contrast" else render
                response = client.post("/v1/check", json={"image": draw(s, n)})
                response.raise_for_status()
                o = response.json()["ocr"]
                found = " ".join(
                    unicodedata.normalize("NFC", o["text"]).lower().split()
                )
                old = classify(baseline, [o["text"]])[0] if o["text"] else "NO_TEXT"
                total.update(
                    count=1,
                    exact=int(found == s),
                    chars=len(s),
                    edits=distance(s, found),
                    uncertain=int(o["uncertain"]),
                    old_correct=int(old == LABELS[y[i]]),
                    correct=int(o["label"] == LABELS[y[i]]),
                    direct=int(pred[i] == LABELS[y[i]]),
                    same_as_direct=int(pred[i] == o["label"]),
                )
                if n % 30 == 29:
                    print(name, total, flush=True)
            info[name] = dict(total)
            (
                folder / ("weighted_ocr.json" if args.source_weights else "ocr.json")
            ).write_text(json.dumps(info, indent=2) + "\n")


if __name__ == "__main__":
    main()
