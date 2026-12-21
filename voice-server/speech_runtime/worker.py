"""Standalone JSON-lines speech process. No telemetry, intent, LLM or race DTOs."""
from __future__ import annotations

import asyncio
import contextlib
import json
import sys
from pathlib import Path
from types import SimpleNamespace

# Works from an exported directory containing only speech_runtime, under python -I.
sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
from speech_runtime.engines import SpeechSynthesisService, RadioFxService

CONFIG_DEFAULTS = dict(stt_cpu_threads=2, english_tts_engine="piper", chinese_tts_engine="piper",
    piper_model="", piper_model_en="", piper_model_zh="", piper_length_scale=1.08,
    piper_noise_scale=0.72, piper_noise_w_scale=0.86, kokoro_model="", kokoro_voice="",
    kokoro_tokenizer="", kokoro_speed=1.04, melo_python="", melo_source="", melo_data="",
    ffmpeg_executable="ffmpeg")
FIELDS = {
    "health": set(), "configure": {"settings"}, "close": set(),
    "warmup_tts": set(), "synthesize": {"text", "output_path", "language"},
    "fx": {"input_path", "output_path", "mode"},
    "load_stt": {"model", "device", "compute_type", "cpu_threads", "num_workers"},
    "transcribe": {"input_path", "language", "beam_size", "initial_prompt"},
}


def validate(request):
    if not isinstance(request, dict) or set(request) != {"version", "id", "operation", "payload"}:
        raise ValueError("Invalid envelope")
    if request["version"] != "1.0" or not isinstance(request["id"], str) or len(request["id"]) > 80:
        raise ValueError("Invalid version or ID")
    operation, payload = request["operation"], request["payload"]
    if operation not in FIELDS or not isinstance(payload, dict) or set(payload) != FIELDS[operation]:
        raise ValueError("Unsupported operation or fields")
    if operation == "configure":
        settings = payload["settings"]
        if not isinstance(settings, dict) or set(settings) - CONFIG_DEFAULTS.keys():
            raise ValueError("Non-speech setting")
        for key, value in settings.items():
            default = CONFIG_DEFAULTS[key]
            if isinstance(default, str):
                if not isinstance(value, str) or len(value) > 4096: raise ValueError("Invalid setting")
            elif not isinstance(value, (int, float)) or isinstance(value, bool):
                raise ValueError("Invalid setting")
    return operation, payload


class Runtime:
    def __init__(self):
        self.settings = SimpleNamespace(**CONFIG_DEFAULTS)
        self.tts = SpeechSynthesisService(self.settings)
        self.fx = RadioFxService(self.settings)
        self.model = None
        self.configured = False

    async def dispatch(self, operation, payload):
        if operation == "health":
            return {"protocolVersion": "1.0", "sttLoaded": self.model is not None,
                    "capabilities": ["transcribe", "synthesize", "fx"]}
        if operation == "configure":
            if self.configured: raise ValueError("Already configured")
            self.settings = SimpleNamespace(**(CONFIG_DEFAULTS | payload["settings"]))
            self.tts = SpeechSynthesisService(self.settings)
            self.fx = RadioFxService(self.settings)
            self.configured = True
            return {}
        if operation == "close":
            await self.tts.close()
            return {}
        if operation == "load_stt":
            if self.model is not None: raise ValueError("STT already loaded")
            from faster_whisper import WhisperModel
            options = dict(payload)
            model_path = options.pop("model")
            self.model = await asyncio.to_thread(WhisperModel, model_path, **options)
            return {}
        if operation == "transcribe":
            if self.model is None: raise ValueError("STT not loaded")
            def run():
                segments, info = self.model.transcribe(payload["input_path"], language=payload["language"],
                    beam_size=payload["beam_size"], initial_prompt=payload["initial_prompt"],
                    vad_filter=True, condition_on_previous_text=False)
                return {"segments": [{"text": segment.text, "avg_logprob": segment.avg_logprob,
                    "no_speech_prob": segment.no_speech_prob} for segment in segments],
                    "info": {key: getattr(info, key, None) for key in ("language", "language_probability", "duration_after_vad")}}
            return await asyncio.to_thread(run)
        if operation == "warmup_tts":
            await self.tts.warmup()
        elif operation == "synthesize":
            if not isinstance(payload["text"], str) or not payload["text"].strip() or len(payload["text"]) > 8000:
                raise ValueError("Invalid text")
            await self.tts.synthesize(payload["text"], payload["output_path"], payload["language"])
        elif operation == "fx":
            if payload["mode"] not in ("full", "open", "close", "none"): raise ValueError("Invalid FX mode")
            await self.fx.apply(payload["input_path"], payload["output_path"], payload["mode"])
        return {}


async def serve():
    protocol = sys.stdout
    protocol.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout = sys.stderr  # native-library output cannot corrupt the protocol
    runtime = Runtime()
    try:
        while line := sys.stdin.readline(1024 * 1024 + 1):
            if len(line) > 1024 * 1024 or not line.endswith("\n"): break
            request_id = None
            operation = None
            try:
                request = json.loads(line)
                request_id = request.get("id") if isinstance(request, dict) else None
                operation, payload = validate(request)
                result = await runtime.dispatch(operation, payload)
                response = {"version": "1.0", "id": request_id, "ok": True, "result": result}
            except Exception as error:
                response = {"version": "1.0", "id": request_id, "ok": False, "error": type(error).__name__}
            protocol.write(json.dumps(response, ensure_ascii=False) + "\n")
            protocol.flush()
            if operation == "close": break
    finally:
        with contextlib.suppress(Exception): await runtime.tts.close()


if __name__ == "__main__":
    asyncio.run(serve())
