from __future__ import annotations

import time
from pathlib import Path

from .contracts import PipelineResult, VoiceQueryTelemetry
from .chinese_text import simplified_radio_text
from .safety import safe_fallback, select_follow_up_tool_key, select_tool_key, select_top_speed_bundle, validate_answer_numbers, validate_decision_consistency
from .services import LlmService, RadioFxService, Settings, SpeechSynthesisService, create_speech_to_text_service


class VoicePipeline:
    def __init__(self, settings: Settings) -> None:
        self.settings = settings
        self._stt = create_speech_to_text_service(settings)
        self._llm = LlmService(settings)
        self._tts = SpeechSynthesisService(settings)
        self._fx = RadioFxService(settings)

    @property
    def radio_fx_available(self) -> bool:
        return self._fx.available

    @property
    def english_tts_engine(self) -> str:
        return self._tts.english_engine

    @property
    def kokoro_available(self) -> bool:
        return self._tts.kokoro_available

    @property
    def stt_ready(self) -> bool:
        return self._stt.is_ready

    @property
    def stt_requires_restart(self) -> bool:
        return self._stt.requires_restart

    @property
    def stt_supports_streaming(self) -> bool:
        return bool(getattr(self._stt, "supports_streaming", False))

    @property
    def last_stt_diagnostic(self) -> dict[str, object] | None:
        return self._stt.last_diagnostic

    async def warmup(self) -> None:
        await self._tts.warmup()
        await self._stt.warmup()

    async def close(self) -> None:
        close_stt = getattr(self._stt, "close", None)
        if close_stt is not None:
            await close_stt()
        await self._tts.close()
        await self._fx.close()

    async def process(self, wav_path: str, telemetry: VoiceQueryTelemetry, output_directory: str) -> PipelineResult:
        timings: dict[str, float] = {}
        total_start = time.perf_counter()

        start = time.perf_counter()
        transcript = await self._stt.transcribe(wav_path, telemetry.language)
        timings["stt"] = elapsed_ms(start)
        if not transcript:
            raise ValueError("No speech detected")

        tool_key = select_tool_key(transcript)
        if tool_key is None:
            tool_key = select_follow_up_tool_key(transcript, telemetry.conversation_context)
        if tool_key is None and self._llm.configured:
            start = time.perf_counter()
            try:
                tool_key = await self._llm.classify(transcript, list(telemetry.tools))
            finally:
                timings["intent"] = elapsed_ms(start)
        bundle = telemetry.tools.get(tool_key or "")
        if bundle is not None:
            bundle = select_top_speed_bundle(bundle, transcript)

        start = time.perf_counter()
        answer = safe_fallback(bundle, telemetry.language)
        if bundle is not None and self._llm.configured:
            try:
                candidate = await self._llm.answer(transcript, telemetry, bundle)
                valid, _ = validate_answer_numbers(candidate, bundle.allowed_numbers)
                if candidate and valid and validate_decision_consistency(candidate, bundle):
                    answer = candidate
            except (http_error_types()):
                pass
        timings["llm"] = elapsed_ms(start)

        answer = simplified_radio_text(answer, telemetry.language)
        voice_path = str(Path(output_directory) / "voice.wav")
        reply_path = str(Path(output_directory) / "reply.wav")
        start = time.perf_counter()
        await self._tts.synthesize(answer, voice_path, telemetry.language)
        timings["tts"] = elapsed_ms(start)
        start = time.perf_counter()
        await self._fx.apply(voice_path, reply_path)
        timings["fx"] = elapsed_ms(start)
        timings["total"] = elapsed_ms(total_start)
        return PipelineResult(
            request_id=telemetry.request_id,
            transcript=transcript,
            engineer_text=answer,
            reply_wav_path=reply_path,
            timings_ms=timings,
        )

    async def transcribe(self, wav_path: str, language: str) -> str:
        transcript = await self._stt.transcribe(wav_path, language)
        if not transcript:
            raise ValueError("No speech detected")
        return transcript

    async def start_stt_stream(self):
        if not self.stt_supports_streaming:
            raise RuntimeError("The configured STT engine does not support streaming")
        return await self._stt.start_stream(streaming=True)

    async def accept_stt_pcm(self, stream, pcm16: bytes) -> None:
        await self._stt.accept_pcm(stream, pcm16)

    async def finish_stt_stream(self, stream) -> str:
        return await self._stt.finish_stream(stream)

    async def synthesize(self, text: str, language: str, output_directory: str) -> str:
        voice_path = str(Path(output_directory) / "voice.wav")
        reply_path = str(Path(output_directory) / "reply.wav")
        await self.synthesize_raw(text, language, voice_path)
        await self.apply_radio_fx(voice_path, reply_path)
        return reply_path

    async def synthesize_raw(self, text: str, language: str, output_path: str) -> None:
        await self._tts.synthesize(text, output_path, language)

    async def apply_radio_fx(self, voice_path: str, reply_path: str, mode: str = "full") -> None:
        await self._fx.apply(voice_path, reply_path, mode)


def elapsed_ms(start: float) -> float:
    return round((time.perf_counter() - start) * 1000, 1)


def http_error_types() -> tuple[type[Exception], ...]:
    # Keep model/network failures at this boundary; STT and TTS failures remain visible to the client.
    import httpx

    return (httpx.HTTPError, TimeoutError, RuntimeError, KeyError, ValueError)
