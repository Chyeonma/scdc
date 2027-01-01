import base64
import io
from contextlib import asynccontextmanager
from threading import BoundedSemaphore

import joblib
from fastapi import FastAPI, HTTPException
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse, FileResponse
from pathlib import Path
from PIL import Image
from pydantic import BaseModel, ConfigDict, Field

from assets import MODELS
from config import MAX_CONCURRENT_CHECKS, QUEUE_TIMEOUT_SECONDS
from language import classify
from vision import Vision, decode


@asynccontextmanager
async def lifespan(app):
    app.state.model = joblib.load(MODELS/"svm.joblib")
    app.state.vision = Vision()
    yield


app = FastAPI(lifespan=lifespan)
slots = BoundedSemaphore(MAX_CONCURRENT_CHECKS)


class Request(BaseModel):
    model_config = ConfigDict(extra="forbid")
    text: str = Field(default="", max_length=2000)
    image: str | None = Field(default=None, max_length=2_796_204)


@app.exception_handler(RequestValidationError)
async def invalid_request(request, exc):
    return JSONResponse(status_code=422, content={"detail": "Invalid input"})


@app.get("/health")
def health():
    return {"ready": True, "version": "svm-swift-s-ppocr5-v3"}


@app.post("/v1/check")
def check(body: Request):
    if not body.text.strip() and body.image is None:
        raise HTTPException(422, "Empty message")
    if not slots.acquire(timeout=QUEUE_TIMEOUT_SECONDS):
        raise HTTPException(503, "Busy")
    try:
        result = {"text": None, "image": None, "ocr": None, "jpeg": None}
        if body.text.strip():
            result["text"] = classify(app.state.model, [body.text])[0]
        if body.image is not None:
            try:
                raw = base64.b64decode(body.image, validate=True)
                if len(raw) > 2 * 1024 * 1024:
                    raise ValueError()
                image = decode(raw)
            except (ValueError, OSError, SyntaxError, Image.DecompressionBombError):
                raise HTTPException(422, "Invalid image") from None
            stream = io.BytesIO()
            image.save(stream, format="JPEG", quality=90)
            # Only the sanitized pixels actually delivered to chat are scanned.
            image = Image.open(io.BytesIO(stream.getvalue())).convert("RGB")
            result["jpeg"] = base64.b64encode(stream.getvalue()).decode()
            result["image"] = app.state.vision.classify(image)
            text, uncertain = app.state.vision.ocr(image)
            label = classify(app.state.model, [text])[0] if text else "NO_TEXT"
            result["ocr"] = {"text": text, "label": label, "uncertain": uncertain}
        return result
    finally:
        slots.release()


@app.get("/", include_in_schema=False)
def demo():
    return FileResponse(Path(__file__).with_name("demo.html"))
