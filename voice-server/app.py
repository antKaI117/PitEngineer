from __future__ import annotations

import asyncio
import base64
import hmac
import json
import logging
import shutil
import tempfile
import wave
from contextlib import asynccontextmanager
from pathlib import Path

from fastapi import FastAPI, File, Form, Header, HTTPException, UploadFile, WebSocket, WebSocketDisconnect
from fastapi.responses import FileResponse
from pydantic import BaseModel, Field
from starlette.background import BackgroundTask

from voice_server.contracts import VOICE_TELEMETRY_SCHEMA_VERSION, VoiceQueryTelemetry
from voice_server.pipeline import VoicePipeline
from voice_server.services import Settings
from voice_server.semantic_intent import SemanticIntentService


MAX_RECORDING_SECONDS = 8.5
MAX_AUDIO_BYTES = 1024 * 1024
MAX_STREAMING_PCM_BYTES = int(16000 * 2 * MAX_RECORDING_SECONDS)
MAX_SYNTH_AUDIO_BYTES = 16 * 1024 * 1024
MAX_TELEMETRY_BYTES = 256 * 1024

settings = Settings.from_environment()
pipeline = VoicePipeline(settings)
semantic_intent = SemanticIntentService()
work_queue = asyncio.Semaphore(1)
logger = logging.getLogger("uvicorn.error")


@asynccontextmanager
async def lifespan(_: FastAPI):
    try:
        await pipeline.warmup()
        await asyncio.to_thread(semantic_intent.warmup)
        yield
    finally:
        await pipeline.close()


app = FastAPI(title="iRacing Race Engineer Voice Runtime", version="1.4.0", lifespan=lifespan)


class SpeechRequest(BaseModel):
    text: str = Field(min_length=1, max_length=600)
    language: str = Field(default="zh-HK", max_length=16)


class IntentRequest(BaseModel):
    question: str = Field(min_length=1, max_length=600)


def speech_identity(language: str) -> dict[str, str]:
    english = language.lower().startswith("en")
    engine = pipeline.english_tts_engine if english else settings.chinese_tts_engine
    voice = ("bm_george" if engine == "kokoro" else "configured-piper") if english else (
        settings.moss_voice if engine == "moss" else "configured-" + engine)
    return {"X-TTS-Engine": engine, "X-TTS-Voice": voice}


@app.get("/health")
async def health() -> dict[str, object]:
    return {
        "status": "ok",
        "apiVersion": "1.4",
        "voiceContractVersion": VOICE_TELEMETRY_SCHEMA_VERSION,
        "queueAvailable": not work_queue.locked(),
        "sttEngine": settings.stt_engine,
        "sttModel": (
            settings.sherpa_model_dir if settings.stt_engine == "sherpa-onnx"
            else settings.sensevoice_model_dir if settings.stt_engine == "sensevoice-onnx"
            else settings.fire_red_asr2_ctc_model_dir if settings.stt_engine == "fire-red-asr2-ctc-int8"
            else settings.stt_model
        ),
        "sttBeamSize": settings.stt_beam_size,
        "sttDevice": settings.stt_device,
        "sttComputeType": settings.stt_compute_type,
        "sttReady": pipeline.stt_ready,
        "sttStreaming": pipeline.stt_supports_streaming,
        "sttRestartRequired": pipeline.stt_requires_restart,
        "radioFxAvailable": pipeline.radio_fx_available,
        "englishTtsEngine": pipeline.english_tts_engine,
        "chineseTtsEngine": settings.chinese_tts_engine,
        "kokoroAvailable": pipeline.kokoro_available,
        "semanticIntentAvailable": semantic_intent.available,
        "semanticIntentStatus": semantic_intent.status,
    }


@app.post("/v1/intent/classify")
async def classify_intent(
    request: IntentRequest,
    x_race_engineer_token: str | None = Header(default=None),
) -> dict[str, object]:
    verify_token(x_race_engineer_token)
    result = await asyncio.to_thread(semantic_intent.classify, request.question)
    return {
        "intent": result.intent,
        "score": result.score,
        "margin": result.margin,
        "accepted": result.accepted,
        "elapsedMs": result.elapsed_ms,
        "candidates": [
            {"intent": intent, "score": score}
            for intent, score in result.candidates
        ],
    }


@app.post("/v1/audio/transcriptions")
async def transcribe(
    audio: UploadFile = File(...),
    language: str = Form(default="zh-HK"),
    x_race_engineer_token: str | None = Header(default=None),
) -> dict[str, object]:
    verify_token(x_race_engineer_token)
    data = await read_audio(audio)
    directory = tempfile.mkdtemp(prefix="race-engineer-stt-")
    wav_path = str(Path(directory) / "ptt.wav")
    Path(wav_path).write_bytes(data)
    try:
        validate_wav(wav_path)
        async with work_queue:
            if pipeline.stt_requires_restart:
                raise HTTPException(
                    status_code=503,
                    detail="STT runtime restart required after a previous timeout",
                    headers={"X-Voice-Runtime-Restart-Required": "true"},
                )
            text = await pipeline.transcribe(wav_path, language)
        return {"text": text, "diagnostic": pipeline.last_stt_diagnostic}
    except TimeoutError as exc:
        logger.exception("local_transcription_timed_out")
        raise HTTPException(
            status_code=503,
            detail="STT timed out; local voice runtime restart required",
            headers={"X-Voice-Runtime-Restart-Required": "true"},
        ) from exc
    except HTTPException:
        raise
    except ValueError as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    except Exception as exc:
        logger.exception("local_transcription_failed")
        raise HTTPException(status_code=503, detail=f"STT unavailable: {type(exc).__name__}") from exc
    finally:
        shutil.rmtree(directory, ignore_errors=True)


@app.websocket("/v1/audio/transcriptions/stream")
async def transcribe_stream(websocket: WebSocket) -> None:
    supplied_token = websocket.headers.get("x-race-engineer-token")
    if not settings.shared_token or supplied_token is None or not hmac.compare_digest(supplied_token, settings.shared_token):
        await websocket.close(code=1008, reason="Invalid shared token")
        return
    if not pipeline.stt_supports_streaming:
        await websocket.close(code=1003, reason="Configured STT engine does not support streaming")
        return

    await websocket.accept()
    received_bytes = 0
    try:
        async with work_queue:
            stream = await pipeline.start_stt_stream()
            while True:
                message = await websocket.receive()
                if message["type"] == "websocket.disconnect":
                    return
                pcm = message.get("bytes")
                if pcm is not None:
                    received_bytes += len(pcm)
                    if received_bytes > MAX_STREAMING_PCM_BYTES:
                        await websocket.close(code=1009, reason="Streaming audio is too large")
                        return
                    await pipeline.accept_stt_pcm(stream, pcm)
                    continue
                payload = message.get("text")
                if payload:
                    request = json.loads(payload)
                    if request.get("end") is True:
                        text = await pipeline.finish_stt_stream(stream)
                        await websocket.send_json({"text": text, "diagnostic": pipeline.last_stt_diagnostic})
                        await websocket.close(code=1000)
                        return
                    raise ValueError("Streaming request must end with {\"end\":true}")
    except WebSocketDisconnect:
        return
    except (ValueError, json.JSONDecodeError) as exc:
        logger.warning("streaming_transcription_rejected reason=%s", type(exc).__name__)
        await websocket.send_json({"error": str(exc)[:240]})
        await websocket.close(code=1007)
    except Exception as exc:
        logger.exception("streaming_transcription_failed")
        try:
            await websocket.send_json({"error": f"Streaming STT unavailable: {type(exc).__name__}"})
            await websocket.close(code=1011)
        except RuntimeError:
            pass


@app.post("/v1/audio/speech", response_class=FileResponse)
async def speech(
    request: SpeechRequest,
    x_race_engineer_token: str | None = Header(default=None),
) -> FileResponse:
    verify_token(x_race_engineer_token)
    text = request.text.strip()
    if not text:
        raise HTTPException(status_code=422, detail="Speech text cannot be blank")
    directory = tempfile.mkdtemp(prefix="race-engineer-tts-")
    try:
        async with work_queue:
            reply_path = await pipeline.synthesize(text, request.language, directory)
    except Exception as exc:
        shutil.rmtree(directory, ignore_errors=True)
        logger.exception("local_speech_failed")
        raise HTTPException(status_code=503, detail=f"TTS unavailable: {type(exc).__name__}: {str(exc)[:240]}") from exc
    return FileResponse(
        reply_path,
        media_type="audio/wav",
        filename="reply.wav",
        headers={
            **speech_identity(request.language),
            "X-Radio-FX": "applied",
        },
        background=BackgroundTask(shutil.rmtree, directory, ignore_errors=True),
    )


@app.post("/v1/audio/speech/raw", response_class=FileResponse)
async def speech_raw(
    request: SpeechRequest,
    x_race_engineer_token: str | None = Header(default=None),
) -> FileResponse:
    verify_token(x_race_engineer_token)
    text = request.text.strip()
    if not text:
        raise HTTPException(status_code=422, detail="Speech text cannot be blank")
    directory = tempfile.mkdtemp(prefix="race-engineer-tts-raw-")
    voice_path = str(Path(directory) / "voice.wav")
    try:
        async with work_queue:
            await pipeline.synthesize_raw(text, request.language, voice_path)
    except Exception as exc:
        shutil.rmtree(directory, ignore_errors=True)
        logger.exception("local_raw_speech_failed")
        raise HTTPException(status_code=503, detail=f"TTS unavailable: {type(exc).__name__}: {str(exc)[:240]}") from exc
    return FileResponse(
        voice_path,
        media_type="audio/wav",
        filename="voice.wav",
        headers={
            **speech_identity(request.language),
            "X-Radio-FX": "not-applied",
        },
        background=BackgroundTask(shutil.rmtree, directory, ignore_errors=True),
    )


@app.post("/v1/audio/radio-fx", response_class=FileResponse)
async def radio_fx(
    audio: UploadFile = File(...),
    mode: str = Form(default="full"),
    x_race_engineer_token: str | None = Header(default=None),
) -> FileResponse:
    verify_token(x_race_engineer_token)
    if mode not in {"full", "open", "middle", "close"}:
        raise HTTPException(status_code=422, detail="Invalid radio FX segment mode")
    data = await read_audio(audio, MAX_SYNTH_AUDIO_BYTES)
    directory = tempfile.mkdtemp(prefix="race-engineer-radio-fx-")
    voice_path = str(Path(directory) / "voice.wav")
    reply_path = str(Path(directory) / "reply.wav")
    Path(voice_path).write_bytes(data)
    try:
        # Piper commonly emits 22.05 kHz, Kokoro 24 kHz, and MOSS native
        # ONNX output is 48 kHz stereo. FFmpeg normalizes all of them below.
        validate_wav(voice_path, max_seconds=60.0,
                     allowed_sample_rates={16000, 22050, 24000, 48000}, allowed_channels={1, 2})
        async with work_queue:
            await pipeline.apply_radio_fx(voice_path, reply_path, mode)
    except Exception as exc:
        shutil.rmtree(directory, ignore_errors=True)
        logger.exception("local_radio_fx_failed")
        raise HTTPException(status_code=503, detail=f"Radio FX unavailable: {type(exc).__name__}: {str(exc)[:240]}") from exc
    return FileResponse(
        reply_path,
        media_type="audio/wav",
        filename="reply.wav",
        headers={"X-Radio-FX": "applied"},
        background=BackgroundTask(shutil.rmtree, directory, ignore_errors=True),
    )


@app.post("/v1/race-engineer/query", response_class=FileResponse)
async def query(
    audio: UploadFile = File(...),
    telemetry: str = Form(...),
    x_request_id: str | None = Header(default=None),
    x_race_engineer_token: str | None = Header(default=None),
) -> FileResponse:
    verify_token(x_race_engineer_token)
    telemetry_bytes = telemetry.encode("utf-8")
    if len(telemetry_bytes) > MAX_TELEMETRY_BYTES:
        raise HTTPException(status_code=413, detail="Telemetry payload is too large")
    try:
        contract = VoiceQueryTelemetry.model_validate_json(telemetry)
        contract.ensure_supported()
    except (ValueError, json.JSONDecodeError) as exc:
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    if x_request_id and x_request_id != contract.request_id:
        raise HTTPException(status_code=400, detail="Request IDs do not match")

    data = await read_audio(audio)
    directory = tempfile.mkdtemp(prefix="race-engineer-")
    wav_path = str(Path(directory) / "ptt.wav")
    Path(wav_path).write_bytes(data)
    try:
        validate_wav(wav_path)
        async with work_queue:
            result = await pipeline.process(wav_path, contract, directory)
    except ValueError as exc:
        shutil.rmtree(directory, ignore_errors=True)
        logger.warning("request_rejected request_id=%s reason=%s", contract.request_id, type(exc).__name__)
        raise HTTPException(status_code=422, detail=str(exc)) from exc
    except Exception as exc:
        shutil.rmtree(directory, ignore_errors=True)
        logger.exception("request_failed request_id=%s", contract.request_id)
        raise HTTPException(status_code=503, detail=f"Voice pipeline unavailable: {type(exc).__name__}") from exc

    headers = {
        "X-Request-Id": result.request_id,
        "X-Transcript-B64": encode_header(result.transcript),
        "X-Engineer-Text-B64": encode_header(result.engineer_text),
        "X-Total-Latency-Ms": f"{result.timings_ms['total']:.1f}",
    }
    logger.info("request_completed request_id=%s timings_ms=%s", result.request_id, result.timings_ms)
    return FileResponse(
        result.reply_wav_path,
        media_type="audio/wav",
        filename="reply.wav",
        headers=headers,
        background=BackgroundTask(shutil.rmtree, directory, ignore_errors=True),
    )


def verify_token(value: str | None) -> None:
    if not settings.shared_token:
        raise HTTPException(status_code=503, detail="RACE_ENGINEER_SHARED_TOKEN is not configured")
    if value is None or not hmac.compare_digest(value, settings.shared_token):
        raise HTTPException(status_code=401, detail="Invalid shared token")


async def read_audio(audio: UploadFile, max_bytes: int = MAX_AUDIO_BYTES) -> bytes:
    if audio.content_type not in {"audio/wav", "audio/x-wav", "application/octet-stream"}:
        raise HTTPException(status_code=415, detail="Only PCM WAV audio is accepted")
    data = await audio.read(max_bytes + 1)
    if len(data) > max_bytes:
        raise HTTPException(status_code=413, detail="WAV audio is too large")
    return data


def validate_wav(
    path: str,
    max_seconds: float = MAX_RECORDING_SECONDS,
    allowed_sample_rates: set[int] | None = None,
    allowed_channels: set[int] | None = None,
) -> None:
    sample_rates = allowed_sample_rates or {16000}
    channels = allowed_channels or {1}
    try:
        with wave.open(path, "rb") as source:
            if source.getnchannels() not in channels or source.getsampwidth() != 2 or source.getframerate() not in sample_rates:
                expected = "/".join(f"{rate / 1000:g}" for rate in sorted(sample_rates))
                expected_channels = "mono" if channels == {1} else "mono/stereo"
                raise ValueError(f"WAV must be {expected} kHz, 16-bit, {expected_channels} PCM")
            duration = source.getnframes() / source.getframerate()
            if duration <= 0.1 or duration > max_seconds:
                raise ValueError("WAV duration is outside the allowed range")
    except wave.Error as exc:
        raise ValueError("Invalid WAV file") from exc


def encode_header(value: str) -> str:
    return base64.b64encode(value.encode("utf-8")).decode("ascii")
