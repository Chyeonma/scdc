import re
import unicodedata

LABELS = ("CLEAN", "OFFENSIVE", "HATE")


def normalize(text):
    text = unicodedata.normalize("NFC", text).lower()
    text = re.sub(r"[\u200b-\u200f\ufeff]", "", text)
    text = re.sub(r"https?://\S+|www\.\S+", " url ", text)
    return " ".join(text.split())


def classify(model, texts):
    features, svm = model
    values = features.transform([normalize(t) for t in texts])
    scores = svm.decision_function(values)
    return [
        LABELS[int(row.argmax())] if values[i].nnz else "UNCERTAIN"
        for i, row in enumerate(scores)
    ]


# Keep corpus normalization stable. Only the new vectorizers use these transforms.
_CHAT = {
    "ko": "không",
    "khum": "không",
    "khong": "không",
    "hok": "không",
    "k0": "không",
    "kô": "không",
    "hông": "không",
    "khg": "không",
    "dc": "được",
    "đc": "được",
    "đk": "đk",
    "ntn": "như thế nào",
    "mn": "mọi người",
    "ae": "anh em",
    "mk": "mình",
    "mik": "mình",
    "j": "gì",
    "zậy": "vậy",
    "vcl": "vcl",
    "vkl": "vcl",
    "đm": "đm",
    "đmm": "đm",
    "đcm": "đm",
    "dcm": "đm",
    "đkm": "đm",
    "đéo": "đéo",
    "đếch": "đéo",
    "đek": "đéo",
    "cút": "cút",
    "ngu": "ngu",
    "loz": "lồn",
    "l0n": "lồn",
    "cc": "cc",
    "vl": "vl",
    "clm": "clm",
    "óc": "óc",
}
_SPELLING = re.compile(r"\b\w(?:[.*_\-·]+\w){1,6}\b")
_STRETCH = re.compile(r"(\w)\1{2,}", re.UNICODE)
_WORD = re.compile(r"\b\w+\b")


def chat_text(text):
    def join_known(match):
        joined = re.sub(r"[.*_\-·]", "", match[0])
        return joined if joined in _CHAT else match[0]

    text = _STRETCH.sub(r"\1", normalize(text))
    text = _SPELLING.sub(join_known, text)
    return _WORD.sub(lambda m: _CHAT.get(m[0], m[0]), text)


def unaccented(text):
    text = unicodedata.normalize("NFD", chat_text(text)).replace("đ", "d")
    return "".join(ch for ch in text if not unicodedata.combining(ch))
