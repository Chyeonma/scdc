"""CPU-only SwiftFormer-S and PP-OCRv5 mobile inference."""
import io
import math

import cv2
import numpy as np
import onnxruntime as ort
import yaml
from PIL import Image, ImageOps

from assets import MODELS

cv2.setNumThreads(1)
IMAGE_LABELS = ("NSFL", "NSFW", "SFW")
MAX_PIXELS = 8_000_000


def decode(raw):
    with Image.open(io.BytesIO(raw), formats=["JPEG", "PNG", "WEBP"]) as im:
        if im.width * im.height > MAX_PIXELS or max(im.size) > 6000 or getattr(im, "n_frames", 1) != 1:
            raise ValueError("Unsupported dimensions or animation")
        image = ImageOps.exif_transpose(im).convert("RGBA")
        canvas = Image.new("RGB", image.size, "white")
        canvas.paste(image, mask=image.getchannel("A"))
        canvas.thumbnail((1600, 1600))
        return canvas


def session(name):
    opts = ort.SessionOptions()
    opts.log_severity_level = 3
    opts.intra_op_num_threads = 2
    opts.inter_op_num_threads = 1
    opts.enable_cpu_mem_arena = False
    return ort.InferenceSession(str(MODELS/name), opts, providers=["CPUExecutionProvider"])


def run(model, pixels):
    tensor = pixels.transpose(2, 0, 1)[None].astype(np.float32)
    return model.run(None, {model.get_inputs()[0].name: tensor})[0][0]


class Vision:
    def __init__(self):
        self.swift = session("image.onnx")
        self.det = session("det.onnx")
        self.rec = session("vi.onnx")
        letters = yaml.safe_load((MODELS/"vi.yml").read_text())["PostProcess"]["character_dict"]
        self.alphabet = [""] + letters + [" "]

    def classify(self, image):
        pixels = np.asarray(image.resize((224, 224), Image.Resampling.BILINEAR))
        # Normalization and softmax are already part of this specific ONNX graph.
        scores = run(self.swift, pixels)
        if scores.shape != (3,) or not np.isfinite(scores).all():
            raise RuntimeError("Unexpected classifier output")
        return {"label": IMAGE_LABELS[scores.argmax()],
                "scores": dict(zip(IMAGE_LABELS, map(float, scores)))}

    def boxes(self, bgr):
        h, w = bgr.shape[:2]
        scale = min(960 / max(w, h), 2)
        width, height = [max(32, round(x * scale / 32) * 32) for x in (w, h)]
        pixels = cv2.resize(bgr, (width, height)).astype(np.float32) / 255
        scores = run(self.det, (pixels - [0.485, 0.456, 0.406]) / [0.229, 0.224, 0.225])[0]
        contours, _ = cv2.findContours((scores > .3).astype("uint8"), cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
        boxes = []
        for contour in contours[:1000]:
            (cx, cy), (a, b), angle = cv2.minAreaRect(contour)
            if min(a, b) < 3:
                continue
            mask = np.zeros(scores.shape, np.uint8)
            cv2.drawContours(mask, [contour], -1, 1, cv2.FILLED)
            if cv2.mean(scores, mask)[0] < .6:
                continue
            extra = 1.5 * a * b / (a + b)
            corners = cv2.boxPoints(((cx, cy), (a + extra, b + extra), angle))
            corners *= [w / scores.shape[1], h / scores.shape[0]]
            boxes.append(corners)
        return sorted(boxes, key=lambda pts: (round(pts[:, 1].mean() / 12), pts[:, 0].mean()))

    def read_line(self, bgr, points):
        # Leave horizontal context for the first and last glyphs and room for tone marks.
        center = points.mean(axis=0)
        points = (points - center) * [1.08, 1.12] + center
        left, right = np.split(points[points[:, 0].argsort()], 2)
        tl, bl = left[left[:, 1].argsort()]
        tr, br = right[right[:, 1].argsort()]
        ratio = np.linalg.norm(tr - tl) / max(1, np.linalg.norm(bl - tl))
        width = min(1280, max(12, math.ceil(48 * ratio)))
        matrix = cv2.getPerspectiveTransform(np.float32([tl, tr, br, bl]),
                                             np.float32([[0, 0], [width-1, 0], [width-1, 47], [0, 47]]))
        crop = cv2.warpPerspective(bgr, matrix, (width, 48), borderMode=cv2.BORDER_REPLICATE)
        pixels = np.zeros((48, max(width, 320), 3), dtype=np.float32)
        pixels[:, :width] = crop.astype(np.float32) / 127.5 - 1
        tokens = run(self.rec, pixels)
        if tokens.shape[1] != len(self.alphabet):
            raise RuntimeError(f"OCR vocabulary mismatch: {tokens.shape[1]} / {len(self.alphabet)}")
        ids = tokens.argmax(axis=1)
        keep = (ids != 0) & (ids != np.roll(ids, 1))
        keep[0] = ids[0] != 0
        result = "".join(self.alphabet[i] for i in ids[keep]).strip()
        confidence = float(tokens.max(axis=1)[keep].mean()) if result else 0.
        return result, confidence

    def retry_line(self, bgr, original):
        # Only run the extra detection pass on small, low-contrast images.
        if bgr.shape[0] * bgr.shape[1] > 250_000:
            return original
        gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
        lo, hi = np.percentile(gray, (.3, 99.7))
        if not 16 <= hi - lo <= 110:
            return original
        gray = cv2.bilateralFilter(gray, 5, 10, 2)
        pixels = np.clip((gray.astype(np.float32) - lo) * (230 / (hi - lo)) + 12, 0, 255)
        enlarged = cv2.resize(pixels.astype(np.uint8), None, fx=1.5, fy=1.5,
                              interpolation=cv2.INTER_CUBIC)
        enhanced = cv2.cvtColor(enlarged, cv2.COLOR_GRAY2BGR)
        boxes = self.boxes(enhanced)
        if len(boxes) == 1:
            text, score = self.read_line(enhanced, boxes[0])
            if score > original[1] and len(text) >= .85 * len(original[0]):
                return text, score
        return original

    def ocr(self, image):
        bgr = cv2.cvtColor(np.asarray(image), cv2.COLOR_RGB2BGR)
        boxes = self.boxes(bgr)
        lines = [self.read_line(bgr, box) for box in boxes[:24]]
        if len(lines) == 1:
            lines[0] = self.retry_line(bgr, lines[0])
        text = " ".join(t for t, score in lines if score >= .65)
        # Small patches of solid colour can trigger the detector with no glyphs.
        # Keep warnings for faint text, large unreadable regions and truncated pages.
        uncertain = len(boxes) > 24 or any(
            score < .65 and (bool(value) or max(cv2.minAreaRect(box)[1]) > 48)
            for box, (value, score) in zip(boxes, lines)
        )
        return text, uncertain
