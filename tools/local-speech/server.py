"""Loopback-only local Whisper service used by Sweetch. No transcript history."""
from __future__ import annotations

import asyncio
import gc
import hashlib
import hmac
import json
import logging
import os
import secrets
import socket
import sysconfig
import tempfile
import threading
import time
from contextlib import asynccontextmanager
from logging.handlers import RotatingFileHandler
from pathlib import Path

ROOT = Path(__file__).resolve().parent
CONFIG = json.loads((ROOT / "config.json").read_text(encoding="utf-8-sig"))
MODEL_PATH = Path(CONFIG.get("model_path", "models/large-v3"))
if not MODEL_PATH.is_absolute():
    MODEL_PATH = ROOT / MODEL_PATH
TOKEN_PATH = ROOT / "auth.key"
try:
    with TOKEN_PATH.open("x", encoding="ascii") as token_file:
        token_file.write(secrets.token_hex(32))
except FileExistsError:
    pass
TOKEN = TOKEN_PATH.read_text(encoding="ascii").strip()
os.environ["HF_HUB_OFFLINE"] = "1"
os.environ["HF_HUB_DISABLE_IMPLICIT_TOKEN"] = "1"
_dll_handles = []
if os.name == "nt":
    nvidia = Path(sysconfig.get_paths()["purelib"]) / "nvidia"
    for directory in sorted({p.parent for p in nvidia.rglob("*.dll")}):
        _dll_handles.append(os.add_dll_directory(str(directory)))
        os.environ["PATH"] = str(directory) + os.pathsep + os.environ.get("PATH", "")

from fastapi import FastAPI, File, Form, HTTPException, Request, UploadFile
from fastapi.responses import JSONResponse, PlainTextResponse
from starlette.middleware.trustedhost import TrustedHostMiddleware

(ROOT / "logs").mkdir(exist_ok=True)
logger = logging.getLogger("sweetch.speech")
logger.setLevel(logging.INFO)
handler = RotatingFileHandler(ROOT / "logs" / "server.log", maxBytes=1_000_000, backupCount=2, encoding="utf-8")
handler.setFormatter(logging.Formatter("%(asctime)s %(levelname)s %(message)s"))
logger.addHandler(handler)
_model = None
_lock = threading.Lock()
_last_used = 0.0


class CancelledInference(Exception):
    pass


def get_model():
    global _model, _last_used
    if _model is None:
        from faster_whisper import WhisperModel
        started = time.perf_counter()
        _model = WhisperModel(str(MODEL_PATH), device=CONFIG.get("device", "cuda"),
                              compute_type=CONFIG.get("compute_type", "float16"), local_files_only=True)
        logger.info("Model loaded in %.2fs on %s", time.perf_counter() - started, CONFIG.get("device", "cuda"))
    _last_used = time.monotonic()
    return _model


def timestamp(seconds: float, decimal: str = ",") -> str:
    ms = max(0, round(seconds * 1000))
    hours, rest = divmod(ms, 3_600_000)
    minutes, rest = divmod(rest, 60_000)
    seconds_int, milliseconds = divmod(rest, 1000)
    return f"{hours:02}:{minutes:02}:{seconds_int:02}{decimal}{milliseconds:03}"


def subtitles(segments: list[dict], vtt: bool = False) -> str:
    cues = ["WEBVTT\n"] if vtt else []
    for number, segment in enumerate(segments, 1):
        cues.append(f"{number}\n{timestamp(segment['start'], '.' if vtt else ',')} --> "
                    f"{timestamp(segment['end'], '.' if vtt else ',')}\n{segment['text'].strip()}\n")
    return "\n".join(cues) + "\n"


def infer(path: str, language: str, cancelled: threading.Event) -> dict:
    global _last_used
    started = time.perf_counter()
    with _lock:
        if cancelled.is_set():
            raise CancelledInference()
        model = get_model()
        iterator, info = model.transcribe(path, language=None if language == "auto" else language,
            beam_size=CONFIG.get("beam_size", 5), vad_filter=True,
            vad_parameters={"min_silence_duration_ms": 500}, condition_on_previous_text=False,
            initial_prompt=CONFIG.get("initial_prompt") or None, temperature=0)
        result = []
        for segment in iterator:
            if cancelled.is_set():
                raise CancelledInference()
            result.append({"id": len(result), "start": segment.start, "end": segment.end, "text": segment.text.strip()})
        _last_used = time.monotonic()
    elapsed = time.perf_counter() - started
    text = " ".join(s["text"] for s in result).strip()
    # Metadata only: never log names, audio, prompts or transcript text.
    logger.info("Transcribed %.1fs audio in %.2fs; %d characters", info.duration, elapsed, len(text))
    return {"text": text, "segments": result, "language": info.language,
            "duration": info.duration, "elapsed_seconds": elapsed, "model": "large-v3"}


async def idle_unload():
    global _model
    while True:
        await asyncio.sleep(15)
        if _lock.acquire(blocking=False):
            try:
                if _model is not None and time.monotonic() - _last_used > CONFIG.get("idle_unload_seconds", 120):
                    _model = None
                    gc.collect()
                    logger.info("Model unloaded after idle timeout")
            finally:
                _lock.release()


@asynccontextmanager
async def lifespan(app):
    task = asyncio.create_task(idle_unload())
    yield
    task.cancel()


app = FastAPI(docs_url=None, redoc_url=None, openapi_url=None, lifespan=lifespan)
app.add_middleware(TrustedHostMiddleware, allowed_hosts=["127.0.0.1", "localhost"])


@app.middleware("http")
async def local_clients_only(request: Request, call_next):
    if request.client and request.client.host not in ("127.0.0.1", "::1"):
        return JSONResponse({"error": "Loopback clients only"}, status_code=403)
    if request.headers.get("origin") or request.headers.get("sec-fetch-site"):
        return JSONResponse({"error": "Browser requests are not accepted"}, status_code=403)
    if request.url.path != "/health" and not secrets.compare_digest(request.headers.get("x-sweetch-token", ""), TOKEN):
        return JSONResponse({"error": "Local client authentication required"}, status_code=401)
    return await call_next(request)


@app.get("/health")
async def health(request: Request):
    nonce = request.headers.get("x-sweetch-nonce", "")
    proof = hmac.new(TOKEN.encode(), nonce[:128].encode(), hashlib.sha256).hexdigest() if nonce else ""
    return {"service": "sweetch-speech", "protocol": 1, "model": "large-v3",
            "device": CONFIG.get("device", "cuda"), "loaded": _model is not None,
            "proof": proof,
            "installed": (MODEL_PATH / "model.bin").is_file()}


@app.get("/v1/models")
async def models():
    return {"object": "list", "data": [{"id": "large-v3", "object": "model", "owned_by": "local"}]}


@app.post("/warmup")
async def warmup():
    def load():
        with _lock:
            get_model()
    try:
        await asyncio.to_thread(load)
    except Exception as exc:
        logger.error("Warmup failed: %s", type(exc).__name__)
        raise HTTPException(503, "Local Whisper model could not be loaded") from exc
    return {"ready": True}


@app.post("/v1/audio/transcriptions")
async def transcribe(request: Request, file: UploadFile = File(...), model: str = Form("large-v3"),
                     language: str = Form(""), response_format: str = Form("json")):
    if model not in ("large-v3", "whisper-1"):
        raise HTTPException(400, "Only the installed large-v3 model is available")
    if response_format not in ("json", "verbose_json", "text", "srt", "vtt"):
        raise HTTPException(400, "Unsupported output format")
    language = language or CONFIG.get("language", "ru")
    if language != "auto":
        from faster_whisper.tokenizer import _LANGUAGE_CODES
        if language not in _LANGUAGE_CODES:
            raise HTTPException(400, "Unsupported language code")
    cancelled = threading.Event()
    task = None
    try:
        with tempfile.TemporaryDirectory(prefix="sweetch-speech-") as directory:
            path = Path(directory) / "input.media"
            size = 0
            with path.open("wb") as output:
                while chunk := await file.read(1024 * 1024):
                    size += len(chunk)
                    if size > 2 * 1024**3:
                        raise HTTPException(413, "Audio/video input exceeds 2 GB")
                    output.write(chunk)
            if size == 0:
                raise HTTPException(400, "The input file is empty")
            task = asyncio.create_task(asyncio.to_thread(infer, str(path), language, cancelled))
            try:
                while not task.done():
                    await asyncio.wait({task}, timeout=0.25)
                    if await request.is_disconnected():
                        cancelled.set()
                result = await task
            except asyncio.CancelledError:
                cancelled.set()
                try:
                    await asyncio.shield(task)
                except CancelledInference:
                    pass
                raise
    except CancelledInference:
        raise HTTPException(499, "Transcription cancelled")
    except HTTPException:
        raise
    except Exception as exc:
        logger.error("Transcription failed: %s", type(exc).__name__)
        raise HTTPException(422, "Local transcription failed; check the recording and available GPU memory") from exc
    finally:
        cancelled.set()
        await file.close()
    if response_format == "text":
        return PlainTextResponse(result["text"] + "\n")
    if response_format in ("srt", "vtt"):
        return PlainTextResponse(subtitles(result["segments"], response_format == "vtt"))
    return result if response_format == "verbose_json" else {"text": result["text"]}


def serve():
    import uvicorn
    from filelock import FileLock, Timeout

    logging.getLogger("uvicorn.error").addHandler(handler)
    endpoint = ROOT / "port"
    pending = endpoint.with_suffix(".tmp")
    try:
        with FileLock(ROOT / "server.lock", timeout=5):
            with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
                if os.name == "nt":
                    listener.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
                listener.bind(("127.0.0.1", 0))
                port = listener.getsockname()[1]
                pending.write_text(str(port), encoding="ascii")
                for attempt in range(20):
                    try:
                        pending.replace(endpoint)
                        break
                    except PermissionError:
                        # Windows can refuse replacement while a client reads the previous port.
                        if attempt == 19:
                            raise
                        time.sleep(0.05)
                logger.info("Speech service selected 127.0.0.1:%d", port)
                # pythonw has no stdout/stderr for uvicorn's default handlers.
                config = uvicorn.Config(app, log_level="warning", access_log=False, log_config=None)
                try:
                    uvicorn.Server(config).run(sockets=[listener])
                finally:
                    endpoint.unlink(missing_ok=True)
    except Timeout:
        # Another Sweetch process already owns the local service.
        return
    except Exception:
        logger.exception("Speech service startup failed")
        raise


if __name__ == "__main__":
    serve()
