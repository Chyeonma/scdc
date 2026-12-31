import base64
import io
import unittest

from fastapi.testclient import TestClient
from PIL import Image, ImageDraw, ImageFont

from app import app
from language import LABELS, chat_text, normalize, unaccented
from vision import IMAGE_LABELS, Vision
from unittest.mock import patch
import numpy as np


def sample(text):
    image = Image.new("RGB", (780, 128), color="white")
    if text:
        font = ImageFont.truetype("DejaVuSans.ttf", 42)
        ImageDraw.Draw(image).text((20, 27), text, fill="black", font=font)
    stream = io.BytesIO()
    image.save(stream, "PNG")
    return base64.b64encode(stream.getvalue()).decode()


class InferenceTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.client = TestClient(app).__enter__()

    @classmethod
    def tearDownClass(cls):
        cls.client.__exit__(None, None, None)

    def check(self, **body):
        response = self.client.post("/v1/check", json=body)
        self.assertEqual(response.status_code, 200)
        return response.json()

    def test_model_classes(self):
        self.assertEqual(LABELS, ("CLEAN", "OFFENSIVE", "HATE"))
        self.assertEqual(app.state.model[1].classes_.tolist(), [0, 1, 2])
        self.assertEqual(IMAGE_LABELS, ("NSFL", "NSFW", "SFW"))
        self.assertEqual(
            set(self.check(image=sample(""))["image"]["scores"]), set(IMAGE_LABELS)
        )

    def test_text(self):
        self.assertEqual(normalize("  XIN\u200b CHÀO "), "xin chào")
        self.assertEqual(self.check(text="Chúc bạn một ngày tốt lành")["text"], "CLEAN")
        self.assertIn(
            self.check(text="mày là thằng ngu")["text"], ("OFFENSIVE", "HATE")
        )

    def test_ocr_and_classification(self):
        text = "Xin chào Việt Nam"
        result = self.check(text="Xin chào", image=sample(text))
        self.assertEqual(result["image"]["label"], "SFW")
        self.assertAlmostEqual(sum(result["image"]["scores"].values()), 1, places=4)
        self.assertEqual(normalize(result["ocr"]["text"]), normalize(text))
        self.assertEqual(result["ocr"]["label"], self.check(text=text)["text"])
        self.assertEqual(result["text"], "CLEAN")
        self.assertTrue(base64.b64decode(result["jpeg"]).startswith(b"\xff\xd8"))

    def test_ocr_moderation(self):
        result = self.check(image=sample("mày là thằng ngu"))
        self.assertIn(result["ocr"]["label"], ("OFFENSIVE", "HATE"))

    def test_blank(self):
        self.assertEqual(self.check(image=sample(""))["ocr"]["label"], "NO_TEXT")

    def test_invalid(self):
        for data in (
            {},
            {"image": "AAAA"},
            {"image": "!"},
            {"text": "a" * 2001},
            {"text": "a", "label": "CLEAN"},
        ):
            self.assertEqual(self.client.post("/v1/check", json=data).status_code, 422)


class PreprocessingTests(unittest.TestCase):
    def test_chat_features(self):
        self.assertEqual(chat_text("Ko  đc  N.G.U!!!"), "không được ngu!!!")
        self.assertEqual(chat_text("NGUUUU"), "ngu")
        self.assertEqual(chat_text("a.b.c"), "a.b.c")
        self.assertEqual(unaccented("Đừng xúc phạm"), "dung xuc pham")
        self.assertEqual(normalize("Ko đc"), "ko đc")

    def test_skip_full_contrast_or_blank(self):
        vision = object.__new__(Vision)
        pixels = np.zeros((80, 100, 3), dtype=np.uint8)
        original = ("abc", 0.8)
        self.assertEqual(vision.retry_line(pixels, original), original)
        pixels[:40] = 255
        self.assertEqual(vision.retry_line(pixels, original), original)

    def test_blank_small_patch_does_not_mask_uncertain_text(self):
        vision = object.__new__(Vision)
        image = Image.new("RGB", (440, 280), "white")
        small = np.float32([[0, 0], [20, 0], [20, 16], [0, 16]])
        with patch.object(vision, "boxes", return_value=[small]) as boxes, patch.object(
            vision, "read_line", return_value=("", 0.0)
        ) as read:
            self.assertEqual(vision.ocr(image), ("", False))
            read.return_value = ("abc", 0.42)
            self.assertEqual(vision.ocr(image), ("", True))
            read.return_value = ("", 0.0)
            boxes.return_value = [small * 5]
            self.assertEqual(vision.ocr(image), ("", True))
            boxes.return_value = [small] * 25
            self.assertEqual(vision.ocr(image), ("", True))

    def test_retry_guard(self):
        vision = object.__new__(Vision)
        pixels = np.full((80, 100, 3), 100, dtype=np.uint8)
        pixels[:40] = 160
        original = ("chao ban", 0.8)
        with (
            patch.object(vision, "boxes", return_value=[None]),
            patch.object(
                vision,
                "read_line",
                side_effect=[("chào bạn", 0.9), ("chào", 0.99), ("chào bạn", 0.7)],
            ),
        ):
            self.assertEqual(vision.retry_line(pixels, original), ("chào bạn", 0.9))
            self.assertEqual(vision.retry_line(pixels, original), original)
            self.assertEqual(vision.retry_line(pixels, original), original)
