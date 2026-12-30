"""Download only public, revision-pinned data and models. No user content is uploaded."""
import hashlib
import os
import shutil
import sys
from pathlib import Path
from urllib.request import urlopen

ROOT = Path(os.environ["SCDC_AI_HOME"]) if "SCDC_AI_HOME" in os.environ else Path(__file__).resolve().parents[2] / ".local/ai"
MODELS = ROOT / "models"
DATA = ROOT / "data"
VIHSD = "datasets/htdung167/ViHSD/resolve/4f746543e14e5acdbc260edf6a77609b96641e8b/"
REC = "meomeo163/PP-OCRv5-vi-latin-rec-v4/resolve/ddff1130d4fc32d5d75db4515983f5b9a071ae00/inference/"
FILES = {
    DATA/"train.csv": (VIHSD+"train.csv", "516a4ac12bcfd64720a6de352b3c30d019377f90a5907eff80e91d0ae2526360"),
    DATA/"validation.csv": (VIHSD+"validation.csv", "1d42bc7e78b796f9a61bb30490171e5d48cbdee41f97c1235754894d28402ff7"),
    DATA/"test.csv": (VIHSD+"test.csv", "ba8ae9b62c40caebcbe8af9a09590296bca286e83e22dd639de31a62ed16f5a5"),
    MODELS/"image.onnx": ("OwenElliott/image-safety-classifier-s/resolve/68667681a0a99593d9d1abcc70d83b6a400e6406/onnx/image-safety-classifier-s.onnx", "fef443ed68ae25ed693b6fef9e456071692ed3963cff4168acb39c3de6f017e7"),
    MODELS/"det.onnx": ("PaddlePaddle/PP-OCRv5_mobile_det_onnx/resolve/e6f4fa85f00e168c862bc462aebca69eef9b3d3d/inference.onnx", "a431985659dc921974177a95adcfbb90fd9e51989a5e04d70d0b75f597b6e61d"),
    ROOT/"vi/inference.json": (REC+"inference.json", "305f8ad90ce1b4b6a916e1e312780cf955c69cd8f60b5e4f3ec009185b815347"),
    ROOT/"vi/inference.pdiparams": (REC+"inference.pdiparams", "c8a32e57cd2a49692f2e3fe882e456d05889dbe4dcf48d017756bc1e500ced56"),
    ROOT/"vi/inference.yml": (REC+"inference.yml", "5683216231f479022b9370da55eef9828ed99f5b89d9fbbf74c520c13c738dc4"),
}


def check(path, expected):
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest() == expected


if __name__ == "__main__":
    for path, (url, digest) in FILES.items():
        if path.exists() and check(path, digest):
            continue
        if "--check" in sys.argv:
            raise SystemExit(f"Missing or corrupt: {path}")
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_suffix(".part")
        with urlopen("https://huggingface.co/" + url, timeout=90) as response, tmp.open("wb") as out:
            shutil.copyfileobj(response, out)
        if not check(tmp, digest):
            raise SystemExit(f"Checksum mismatch: {path}")
        tmp.replace(path)
        print(path)
