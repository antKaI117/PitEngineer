from __future__ import annotations

import asyncio
import json
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import uuid
import wave
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

import httpx
import numpy as np

from .contracts import VoiceQueryTelemetry, VoiceToolBundle
from .chinese_text import simplified_radio_text


_DECIMAL_PATTERN = re.compile(r"(?<![\w.])(-?)(\d+)\.(\d+)(?!\w|\.\d)")
_LAP_TIME_PATTERN = re.compile(r"(?<![\w.])(\d+):(\d{1,2})(?:\.(\d+))?(?!\w|\.\d)")
_DIGIT_WORDS = ("zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine")


def prepare_english_tts_text(text: str) -> str:
    """Make telemetry decimals and lap times explicit before English phonemization."""

    def lap_time(match: re.Match[str]) -> str:
        minutes = int(match.group(1))
        seconds = int(match.group(2))
        fraction_digits = match.group(3)
        fraction = " ".join(_DIGIT_WORDS[int(digit)] for digit in fraction_digits) if fraction_digits else ""
        minute_unit = "minute" if minutes == 1 else "minutes"
        base = f"{_integer_to_english(minutes)} {minute_unit} {_integer_to_english(seconds)}"
        return f"{base} point {fraction}" if fraction else base

    def decimal(match: re.Match[str]) -> str:
        sign = "minus " if match.group(1) else ""
        whole = _integer_to_english(int(match.group(2)))
        fraction = " ".join(_DIGIT_WORDS[int(digit)] for digit in match.group(3))
        return f"{sign}{whole} point {fraction}"

    return _DECIMAL_PATTERN.sub(decimal, _LAP_TIME_PATTERN.sub(lap_time, text))


def _integer_to_english(value: int) -> str:
    if value < 10:
        return _DIGIT_WORDS[value]
    small = (
        "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen",
    )
    if value < 20:
        return small[value]
    tens = ("", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety")
    if value < 100:
        return tens[value // 10] + (f" {small[value % 10]}" if value % 10 else "")
    if value < 1000:
        return f"{small[value // 100]} hundred" + (f" {_integer_to_english(value % 100)}" if value % 100 else "")
    if value < 1_000_000:
        return f"{_integer_to_english(value // 1000)} thousand" + (f" {_integer_to_english(value % 1000)}" if value % 1000 else "")
    return " ".join(_DIGIT_WORDS[int(digit)] for digit in str(value))


@dataclass(frozen=True)
class Settings:
    shared_token: str
    stt_model: str
    stt_device: str
    stt_compute_type: str
    stt_cpu_threads: int
    stt_beam_size: int
    stt_timeout_seconds: int
    stt_diagnostics_path: str
    stt_engine: str
    sherpa_model_dir: str
    sherpa_hotwords_path: str
    sherpa_hotwords_score: float
    sherpa_cpu_threads: int
    sensevoice_model_dir: str
    fire_red_asr2_ctc_model_dir: str
    llm_base_url: str
    llm_api_key: str
    llm_model: str
    piper_executable: str
    piper_model: str
    piper_model_zh: str
    piper_model_en: str
    ffmpeg_executable: str
    piper_length_scale: float
    piper_noise_scale: float
    piper_noise_w_scale: float
    english_tts_engine: str
    kokoro_model: str
    kokoro_voice: str
    kokoro_tokenizer: str
    kokoro_speed: float
    chinese_tts_engine: str = "piper"
    melo_python: str = ""
    melo_source: str = ""
    melo_data: str = ""
    moss_model_dir: str = ""
    moss_cpu_threads: int = 4
    moss_voice: str = "zh_1"

    @classmethod
    def from_environment(cls) -> "Settings":
        return cls(
            chinese_tts_engine=os.getenv("CHINESE_TTS_ENGINE", "piper").strip().lower(),
            moss_model_dir=os.getenv("MOSS_MODEL_DIR", str(Path(__file__).resolve().parents[1] / "models" / "moss-tts-nano")),
            moss_cpu_threads=_bounded_int(os.getenv("MOSS_CPU_THREADS", "4"), 1, 8, 4),
            moss_voice=os.getenv("MOSS_VOICE", "zh_1"),
            melo_python=os.getenv("MELO_PYTHON", ""),
            melo_source=os.getenv("MELO_SOURCE_DIR", ""),
            melo_data=os.getenv("MELO_DATA_DIR", ""),
            shared_token=os.getenv("RACE_ENGINEER_SHARED_TOKEN", ""),
            stt_model=os.getenv("STT_MODEL", "small"),
            stt_device=os.getenv("STT_DEVICE", "cpu"),
            stt_compute_type=os.getenv("STT_COMPUTE_TYPE", "int8"),
            stt_cpu_threads=_bounded_int(os.getenv("STT_CPU_THREADS", "2"), 1, 64, 2),
            stt_beam_size=_bounded_int(os.getenv("STT_BEAM_SIZE", "1"), 1, 5, 1),
            stt_timeout_seconds=_bounded_int(os.getenv("STT_TIMEOUT_SECONDS", "20"), 5, 60, 20),
            stt_diagnostics_path=os.getenv("STT_DIAGNOSTICS_PATH", ""),
            stt_engine=_normalize_stt_engine(os.getenv("STT_ENGINE", "faster-whisper")),
            sherpa_model_dir=os.getenv("SHERPA_MODEL_DIR", ""),
            sherpa_hotwords_path=os.getenv("SHERPA_HOTWORDS_PATH", ""),
            sherpa_hotwords_score=_bounded_float(os.getenv("SHERPA_HOTWORDS_SCORE", "2.0"), 0.0, 10.0, 2.0),
            sherpa_cpu_threads=_bounded_int(os.getenv("SHERPA_CPU_THREADS", "4"), 1, 8, 4),
            sensevoice_model_dir=os.getenv("SENSEVOICE_MODEL_DIR", ""),
            fire_red_asr2_ctc_model_dir=os.getenv("FIRE_RED_ASR2_CTC_MODEL_DIR", ""),
            llm_base_url=os.getenv("LLM_BASE_URL", "").rstrip("/"),
            llm_api_key=os.getenv("LLM_API_KEY", ""),
            llm_model=os.getenv("LLM_MODEL", ""),
            piper_executable=os.getenv("PIPER_EXE", "piper"),
            piper_model=os.getenv("PIPER_MODEL", ""),
            piper_model_zh=os.getenv("PIPER_MODEL_ZH", ""),
            piper_model_en=os.getenv("PIPER_MODEL_EN", ""),
            ffmpeg_executable=os.getenv("FFMPEG_EXE", "ffmpeg"),
            # Danny-low is rather abrupt at its stock settings. A little more
            # phoneme length and variation makes short radio calls less robotic.
            piper_length_scale=_bounded_float(os.getenv("PIPER_LENGTH_SCALE", "1.08"), 0.75, 1.40, 1.08),
            piper_noise_scale=_bounded_float(os.getenv("PIPER_NOISE_SCALE", "0.72"), 0.0, 1.5, 0.72),
            piper_noise_w_scale=_bounded_float(os.getenv("PIPER_NOISE_W_SCALE", "0.86"), 0.0, 1.5, 0.86),
            english_tts_engine=os.getenv("ENGLISH_TTS_ENGINE", "kokoro").strip().lower(),
            kokoro_model=os.getenv(
                "KOKORO_MODEL",
                "models/kokoro-v1.0-bm-george/model_q8f16.onnx",
            ),
            kokoro_voice=os.getenv(
                "KOKORO_VOICE",
                "models/kokoro-v1.0-bm-george/bm_george.bin",
            ),
            kokoro_tokenizer=os.getenv(
                "KOKORO_TOKENIZER",
                "models/kokoro-v1.0-bm-george/tokenizer.json",
            ),
            kokoro_speed=_bounded_float(os.getenv("KOKORO_SPEED", "1.04"), 0.5, 2.0, 1.04),
        )


class SpeechToTextService:
    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._model = None
        self._speech_client = None
        self._lock = asyncio.Lock()
        self._diagnostic_lock = threading.Lock()
        self.last_diagnostic: dict[str, object] | None = None
        self._requires_restart = False

    @property
    def is_ready(self) -> bool:
        return self._model is not None

    @property
    def requires_restart(self) -> bool:
        return self._requires_restart

    async def warmup(self) -> None:
        await self._get_model()

    async def transcribe(self, wav_path: str, language: str) -> str:
        if self._requires_restart:
            raise RuntimeError("STT runtime restart required after a previous timeout")
        started = time.perf_counter()
        model_was_loaded = self._model is not None
        audio_duration_ms = _wav_duration_ms(wav_path)
        lang = resolve_stt_language(language)
        initial_prompt = racing_initial_prompt(lang or "auto")

        try:
            model = await self._get_model()
        except Exception as exc:
            self._record_diagnostic({
                "outcome": "model_error",
                "error": type(exc).__name__,
                "requestedLanguage": language,
                "audioDurationMs": audio_duration_ms,
                "modelWasLoaded": model_was_loaded,
                "elapsedMs": _elapsed_ms(started),
            })
            raise

        def run() -> tuple[str, dict[str, object], str | None]:
            segments, info = model.transcribe(
                wav_path,
                language=lang,
                beam_size=self._settings.stt_beam_size,
                vad_filter=True,
                condition_on_previous_text=False,
                initial_prompt=initial_prompt,
            )
            all_segments = list(segments)
            detected = [segment for segment in all_segments if segment.text.strip() and segment.no_speech_prob < 0.65]
            average_log_probability = (
                sum(segment.avg_logprob for segment in detected) / len(detected) if detected else None
            )
            raw_text = " ".join(segment.text.strip() for segment in detected).strip()
            text = normalize_racing_transcript(raw_text)
            rejection = None
            if not detected or average_log_probability is None or average_log_probability < -1.2:
                rejection = "Speech recognition confidence is too low"
            diagnostic: dict[str, object] = {
                "outcome": "success" if rejection is None else "low_confidence",
                "requestedLanguage": language,
                "detectedLanguage": getattr(info, "language", None),
                "languageProbability": getattr(info, "language_probability", None),
                "audioDurationMs": audio_duration_ms,
                "durationAfterVadMs": _optional_ms(getattr(info, "duration_after_vad", None)),
                "segmentCount": len(all_segments),
                "acceptedSegmentCount": len(detected),
                "averageLogProbability": average_log_probability,
                "confidenceApprox": math.exp(average_log_probability) if average_log_probability is not None else None,
                "averageNoSpeechProbability": (
                    sum(segment.no_speech_prob for segment in all_segments) / len(all_segments)
                    if all_segments else None
                ),
                "transcriptCharacters": len(text),
                "racingTermsNormalized": text != raw_text,
                "modelWasLoaded": model_was_loaded,
            }
            return text, diagnostic, rejection

        try:
            text, diagnostic, rejection = await asyncio.wait_for(
                asyncio.to_thread(run), timeout=self._settings.stt_timeout_seconds
            )
        except asyncio.CancelledError:
            self._requires_restart = True
            await self.close()
            raise
        except Exception as exc:
            if isinstance(exc, TimeoutError):
                # asyncio cannot cancel native CTranslate2 work already running in
                # a worker thread. Poison this process so a second request cannot
                # run concurrently with the timed-out inference.
                self._requires_restart = True
                await self.close()
            self._record_diagnostic({
                "outcome": "timeout" if isinstance(exc, TimeoutError) else "error",
                "error": type(exc).__name__,
                "requestedLanguage": language,
                "audioDurationMs": audio_duration_ms,
                "modelWasLoaded": model_was_loaded,
                "elapsedMs": _elapsed_ms(started),
            })
            raise

        elapsed_ms = _elapsed_ms(started)
        diagnostic["elapsedMs"] = elapsed_ms
        diagnostic["realTimeFactor"] = elapsed_ms / audio_duration_ms if audio_duration_ms > 0 else None
        self._record_diagnostic(diagnostic)
        if rejection is not None:
            raise ValueError(rejection)
        return text

    def _record_diagnostic(self, diagnostic: dict[str, object]) -> None:
        record = {
            "timestampUtc": datetime.now(timezone.utc).isoformat(),
            "model": self._settings.stt_model,
            "device": self._settings.stt_device,
            "computeType": self._settings.stt_compute_type,
            "cpuThreads": self._settings.stt_cpu_threads,
            "beamSize": self._settings.stt_beam_size,
            **diagnostic,
        }
        self.last_diagnostic = record
        path = self._settings.stt_diagnostics_path
        if not path:
            return
        try:
            destination = Path(path)
            destination.parent.mkdir(parents=True, exist_ok=True)
            line = json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n"
            with self._diagnostic_lock, destination.open("a", encoding="utf-8") as output:
                output.write(line)
        except OSError:
            pass

    async def _get_model(self):
        if self._model is not None:
            return self._model
        async with self._lock:
            if self._model is None:
                from .speech_client import RemoteWhisperModel, SpeechRuntimeClient

                self._speech_client = SpeechRuntimeClient()

                self._model = await asyncio.to_thread(
                    RemoteWhisperModel,
                    self._settings.stt_model,
                    client=self._speech_client,
                    device=self._settings.stt_device,
                    compute_type=self._settings.stt_compute_type,
                    cpu_threads=self._settings.stt_cpu_threads,
                    num_workers=1,
                )
        return self._model

    async def close(self) -> None:
        if self._speech_client is not None:
            await asyncio.to_thread(self._speech_client.close)
        if self._model is not None and hasattr(self._model, "close"):
            await asyncio.to_thread(self._model.close)


@dataclass
class SherpaStreamState:
    stream: object
    started: float
    streaming: bool
    audio_samples: int = 0


class SherpaSpeechToTextService:
    """CPU streaming bilingual STT backed by sherpa-onnx Zipformer."""

    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._recognizer = None
        self._lock = asyncio.Lock()
        self._diagnostic_lock = threading.Lock()
        self.last_diagnostic: dict[str, object] | None = None

    @property
    def is_ready(self) -> bool:
        return self._recognizer is not None

    @property
    def requires_restart(self) -> bool:
        return False

    @property
    def supports_streaming(self) -> bool:
        return True

    async def warmup(self) -> None:
        recognizer = await self._get_recognizer()

        def run() -> None:
            stream = recognizer.create_stream()
            stream.accept_waveform(16000, np.zeros(1600, dtype=np.float32))
            stream.input_finished()
            while recognizer.is_ready(stream):
                recognizer.decode_stream(stream)

        await asyncio.to_thread(run)

    async def transcribe(self, wav_path: str, language: str) -> str:
        del language  # The selected model is bilingual and handles code-switching directly.
        state = await self.start_stream(streaming=False)
        with wave.open(wav_path, "rb") as source:
            while data := source.readframes(1600):
                await self.accept_pcm(state, data)
        return await self.finish_stream(state)

    async def start_stream(self, streaming: bool = True) -> SherpaStreamState:
        recognizer = await self._get_recognizer()
        return SherpaStreamState(recognizer.create_stream(), time.perf_counter(), streaming)

    async def accept_pcm(self, state: SherpaStreamState, pcm16: bytes) -> None:
        if not pcm16:
            return
        if len(pcm16) % 2:
            raise ValueError("Streaming PCM must contain complete 16-bit samples")
        samples = np.frombuffer(pcm16, dtype="<i2").astype(np.float32) / 32768.0
        state.audio_samples += len(samples)
        recognizer = await self._get_recognizer()

        def run() -> None:
            state.stream.accept_waveform(16000, samples)
            while recognizer.is_ready(state.stream):
                recognizer.decode_stream(state.stream)

        await asyncio.to_thread(run)

    async def finish_stream(self, state: SherpaStreamState) -> str:
        recognizer = await self._get_recognizer()
        finalization_started = time.perf_counter()

        def run():
            # This 480 ms right-context model needs about one second of trailing
            # silence to flush its final token. With 0.5 seconds it consistently
            # drops the last Chinese character (for example, 油量 -> 油).
            state.stream.accept_waveform(16000, np.zeros(16000, dtype=np.float32))
            state.stream.input_finished()
            while recognizer.is_ready(state.stream):
                recognizer.decode_stream(state.stream)
            return recognizer.get_result(state.stream)

        result = await asyncio.to_thread(run)
        if isinstance(result, str):
            try:
                parsed_result = json.loads(result)
            except json.JSONDecodeError:
                parsed_result = {"text": result, "ys_probs": []}
            raw_text = str(parsed_result.get("text", "")).strip()
            raw_probabilities = parsed_result.get("ys_probs", [])
        else:
            raw_text = result.text.strip()
            raw_probabilities = getattr(result, "ys_probs", [])
        text = normalize_racing_transcript(raw_text)
        total_elapsed_ms = _elapsed_ms(state.started)
        finalization_ms = _elapsed_ms(finalization_started)
        audio_duration_ms = round(state.audio_samples * 1000.0 / 16000.0, 1)
        probabilities = [float(value) for value in raw_probabilities]
        confidence = min(1.0, max(0.0, math.exp(sum(probabilities) / len(probabilities)))) if probabilities else None
        diagnostic: dict[str, object] = {
            "outcome": "success" if text else "low_confidence",
            "engine": "sherpa-onnx",
            "model": self._settings.sherpa_model_dir,
            "requestedLanguage": "zh-en",
            "detectedLanguage": "zh-en",
            "languageProbability": None,
            "audioDurationMs": audio_duration_ms,
            "durationAfterVadMs": audio_duration_ms,
            "segmentCount": 1 if text else 0,
            "acceptedSegmentCount": 1 if text else 0,
            "confidenceApprox": confidence,
            "transcriptCharacters": len(text),
            "racingTermsNormalized": text != raw_text,
            "modelWasLoaded": True,
            "streaming": state.streaming,
            "streamingTotalElapsedMs": total_elapsed_ms,
            "finalizationElapsedMs": finalization_ms,
            "tailPaddingMs": 1000,
            "elapsedMs": finalization_ms if state.streaming else total_elapsed_ms,
            "realTimeFactor": total_elapsed_ms / audio_duration_ms if audio_duration_ms > 0 else None,
        }
        self._record_diagnostic(diagnostic)
        if not text:
            raise ValueError("No speech was recognized; hold F9 until the listening cue, then speak for at least one second")
        return text

    async def _get_recognizer(self):
        if self._recognizer is not None:
            return self._recognizer
        async with self._lock:
            if self._recognizer is None:
                self._recognizer = await asyncio.to_thread(self._load_recognizer)
        return self._recognizer

    def _load_recognizer(self):
        import sentencepiece as spm
        import sherpa_onnx

        model_dir = Path(self._settings.sherpa_model_dir)
        encoder = model_dir / "encoder.int8.onnx"
        decoder = model_dir / "decoder.onnx"
        joiner = model_dir / "joiner.int8.onnx"
        tokens = model_dir / "tokens.txt"
        bpe_model = model_dir / "bpe.model"
        for required in (encoder, decoder, joiner, tokens, bpe_model):
            if not required.is_file():
                raise FileNotFoundError(f"Sherpa model asset is missing: {required}")

        bpe_vocab = model_dir / "bpe.vocab"
        if not bpe_vocab.is_file():
            processor = spm.SentencePieceProcessor(model_file=str(bpe_model))
            with bpe_vocab.open("w", encoding="utf-8", newline="\n") as output:
                for index in range(processor.get_piece_size()):
                    output.write(f"{processor.id_to_piece(index)} {processor.get_score(index)}\n")

        hotwords = self._settings.sherpa_hotwords_path
        if hotwords and not Path(hotwords).is_file():
            raise FileNotFoundError(f"Sherpa hotwords file is missing: {hotwords}")

        return sherpa_onnx.OnlineRecognizer.from_transducer(
            tokens=str(tokens),
            encoder=str(encoder),
            decoder=str(decoder),
            joiner=str(joiner),
            num_threads=self._settings.sherpa_cpu_threads,
            sample_rate=16000,
            decoding_method="modified_beam_search",
            max_active_paths=4,
            hotwords_file=hotwords,
            hotwords_score=self._settings.sherpa_hotwords_score,
            model_type="zipformer2",
            modeling_unit="bpe",
            bpe_vocab=str(bpe_vocab),
            provider="cpu",
        )

    def _record_diagnostic(self, diagnostic: dict[str, object]) -> None:
        record = {
            "timestampUtc": datetime.now(timezone.utc).isoformat(),
            "device": "cpu",
            "computeType": "int8",
            "cpuThreads": self._settings.sherpa_cpu_threads,
            "beamSize": 0,
            **diagnostic,
        }
        self.last_diagnostic = record
        path = self._settings.stt_diagnostics_path
        if not path:
            return
        try:
            destination = Path(path)
            destination.parent.mkdir(parents=True, exist_ok=True)
            line = json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n"
            with self._diagnostic_lock, destination.open("a", encoding="utf-8") as output:
                output.write(line)
        except OSError:
            pass


class SenseVoiceSpeechToTextService:
    """Fast full-utterance bilingual STT backed by SenseVoiceSmall INT8."""

    engine_name = "sensevoice-onnx"
    worker_engine = "sensevoice"
    model_label = "SenseVoice"

    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._model_dir = Path(self._resolve_model_directory(settings))
        self._worker: subprocess.Popen[str] | None = None
        self._worker_directory: Path | None = None
        self._diagnostic_lock = threading.Lock()
        self.last_diagnostic: dict[str, object] | None = None
        self._requires_restart = False
        if (self._model_dir / "model.int8.onnx").is_file() and (self._model_dir / "tokens.txt").is_file():
            self._start_worker()

    @staticmethod
    def _resolve_model_directory(settings: Settings) -> str:
        return settings.sensevoice_model_dir

    @property
    def is_ready(self) -> bool:
        return self._worker is not None and self._worker.poll() is None

    @property
    def requires_restart(self) -> bool:
        return self._requires_restart

    @property
    def supports_streaming(self) -> bool:
        return False

    async def warmup(self) -> None:
        self._get_worker()

    async def close(self) -> None:
        worker = self._worker
        worker_directory = self._worker_directory
        self._worker = None
        self._worker_directory = None
        if worker is None or worker.poll() is not None:
            if worker_directory is not None:
                shutil.rmtree(worker_directory, ignore_errors=True)
            return
        try:
            if worker_directory is not None:
                (worker_directory / "stop").touch()
            worker.wait(timeout=2)
        except (OSError, subprocess.TimeoutExpired):
            worker.kill()
        finally:
            if worker_directory is not None:
                shutil.rmtree(worker_directory, ignore_errors=True)

    async def transcribe(self, wav_path: str, language: str) -> str:
        if self._requires_restart:
            raise RuntimeError("STT runtime restart required after a previous timeout")
        started = time.perf_counter()
        model_was_loaded = self.is_ready
        audio_duration_ms = _wav_duration_ms(wav_path)
        del language  # Auto language keeps mixed Chinese/English radio available.

        try:
            raw_text, detected_language = await asyncio.wait_for(
                self._transcribe_with_worker(wav_path),
                timeout=self._settings.stt_timeout_seconds,
            )
        except Exception as exc:
            self._requires_restart = True
            self._record_diagnostic({
                "outcome": "timeout" if isinstance(exc, TimeoutError) else "error",
                "error": type(exc).__name__,
                "audioDurationMs": audio_duration_ms,
                "modelWasLoaded": model_was_loaded,
                "elapsedMs": _elapsed_ms(started),
            })
            raise

        text = normalize_racing_transcript(raw_text, self._settings.sherpa_hotwords_path)
        elapsed_ms = _elapsed_ms(started)
        diagnostic: dict[str, object] = {
            "outcome": "success" if text else "low_confidence",
            "engine": self.engine_name,
            "model": str(self._model_dir),
            "requestedLanguage": "zh-en",
            "detectedLanguage": detected_language,
            "languageProbability": None,
            "audioDurationMs": audio_duration_ms,
            "durationAfterVadMs": audio_duration_ms,
            "segmentCount": 1 if text else 0,
            "acceptedSegmentCount": 1 if text else 0,
            "confidenceApprox": None,
            "transcriptCharacters": len(text),
            "racingTermsNormalized": text != raw_text,
            "hotwordMode": "shared_post_normalization",
            "modelWasLoaded": model_was_loaded,
            "streaming": False,
            "elapsedMs": elapsed_ms,
            "realTimeFactor": elapsed_ms / audio_duration_ms if audio_duration_ms > 0 else None,
        }
        self._record_diagnostic(diagnostic)
        if not text:
            raise ValueError("No speech was recognized; hold F9 until the listening cue, then speak for at least one second")
        return text

    async def _transcribe_with_worker(self, wav_path: str) -> tuple[str, str | None]:
        worker = self._get_worker()
        worker_directory = self._worker_directory
        if worker_directory is None:
            raise RuntimeError(f"{self.model_label} worker directory is unavailable")
        request_id = uuid.uuid4().hex
        request_path = worker_directory / f"{request_id}.request.json"
        response_path = worker_directory / f"{request_id}.response.json"
        temporary_path = worker_directory / f"{request_id}.request.tmp"
        temporary_path.write_text(json.dumps({"wavPath": wav_path}, ensure_ascii=False), encoding="utf-8")
        temporary_path.replace(request_path)
        try:
            response: dict[str, object] | None = None
            while response is None:
                if worker.poll() is not None:
                    raise RuntimeError(f"{self.model_label} worker stopped unexpectedly")
                if response_path.is_file():
                    try:
                        response = json.loads(response_path.read_text(encoding="utf-8"))
                    except (OSError, json.JSONDecodeError):
                        response = None
                await asyncio.sleep(0.01)
            if response.get("error"):
                raise RuntimeError(str(response["error"]))
            return str(response.get("text", "")).strip(), response.get("language")
        finally:
            request_path.unlink(missing_ok=True)
            temporary_path.unlink(missing_ok=True)
            response_path.unlink(missing_ok=True)

    def _get_worker(self) -> subprocess.Popen[str]:
        if self._worker is None or self._worker.poll() is not None:
            self._start_worker()
        assert self._worker is not None
        return self._worker

    def _start_worker(self) -> None:
        model_dir = self._model_dir
        model = model_dir / "model.int8.onnx"
        tokens = model_dir / "tokens.txt"
        for required in (model, tokens):
            if not required.is_file():
                raise FileNotFoundError(f"{self.model_label} model asset is missing: {required}")
        hotwords = self._settings.sherpa_hotwords_path
        if hotwords and not Path(hotwords).is_file():
            raise FileNotFoundError(f"Racing hotwords file is missing: {hotwords}")
        ipc_parent = (
            Path(self._settings.stt_diagnostics_path).parent
            if self._settings.stt_diagnostics_path
            else Path.cwd()
        )
        ipc_parent.mkdir(parents=True, exist_ok=True)
        worker_directory = Path(tempfile.mkdtemp(prefix="race-engineer-sensevoice-", dir=ipc_parent))
        worker = subprocess.Popen(
            [
                sys.executable,
                "-X",
                "utf8",
                "-m",
                "voice_server.sensevoice_worker",
                "--engine",
                self.worker_engine,
                "--model-dir",
                str(model_dir),
                "--threads",
                str(self._settings.sherpa_cpu_threads),
                "--ipc-dir",
                str(worker_directory),
            ],
            stdin=subprocess.DEVNULL,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            cwd=str(Path(__file__).resolve().parents[1]),
        )
        ready_path = worker_directory / "ready.json"
        for _ in range(400):
            if ready_path.is_file():
                break
            if worker.poll() is not None:
                shutil.rmtree(worker_directory, ignore_errors=True)
                raise RuntimeError(f"{self.model_label} worker failed during startup")
            time.sleep(0.05)
        else:
            worker.kill()
            shutil.rmtree(worker_directory, ignore_errors=True)
            raise TimeoutError(f"{self.model_label} worker did not become ready")
        ready = json.loads(ready_path.read_text(encoding="utf-8"))
        if not ready.get("ready"):
            worker.kill()
            shutil.rmtree(worker_directory, ignore_errors=True)
            raise RuntimeError(str(ready.get("error", f"{self.model_label} worker failed during startup")))
        self._worker = worker
        self._worker_directory = worker_directory

    def _record_diagnostic(self, diagnostic: dict[str, object]) -> None:
        record = {
            "timestampUtc": datetime.now(timezone.utc).isoformat(),
            "device": "cpu",
            "computeType": "int8",
            "cpuThreads": self._settings.sherpa_cpu_threads,
            "beamSize": 0,
            **diagnostic,
        }
        self.last_diagnostic = record
        path = self._settings.stt_diagnostics_path
        if not path:
            return
        try:
            destination = Path(path)
            destination.parent.mkdir(parents=True, exist_ok=True)
            line = json.dumps(record, ensure_ascii=False, separators=(",", ":")) + "\n"
            with self._diagnostic_lock, destination.open("a", encoding="utf-8") as output:
                output.write(line)
        except OSError:
            pass


class FireRedAsr2CtcSpeechToTextService(SenseVoiceSpeechToTextService):
    """Fast full-utterance bilingual STT backed by FireRedASR2 CTC INT8."""

    engine_name = "fire-red-asr2-ctc-int8"
    worker_engine = "fire-red-asr2-ctc"
    model_label = "FireRedASR2 CTC"

    @staticmethod
    def _resolve_model_directory(settings: Settings) -> str:
        return settings.fire_red_asr2_ctc_model_dir


def create_speech_to_text_service(settings: Settings):
    if settings.stt_engine == "sherpa-onnx":
        return SherpaSpeechToTextService(settings)
    if settings.stt_engine == "sensevoice-onnx":
        return SenseVoiceSpeechToTextService(settings)
    if settings.stt_engine == "fire-red-asr2-ctc-int8":
        return FireRedAsr2CtcSpeechToTextService(settings)
    return SpeechToTextService(settings)


def normalize_racing_transcript(text: str, hotwords_path: str = "") -> str:
    """Correct high-frequency ASR homophones that are unambiguous on race radio."""
    normalized = text.strip()
    replacements = (
        ("近战时机", "雨势情况"),
        ("近戰時機", "雨勢情況"),
        ("女士", "雨势"),
        ("浴室", "雨势"),
        ("流量检测", "油量检测"),
        ("流量檢測", "油量檢測"),
        ("trap temperature", "track temperature"),
        ("steam 跑了多少圈", "stint 跑了多少圈"),
    )
    for mistaken, racing_term in replacements:
        normalized = normalized.replace(mistaken, racing_term)
    # Offline recognizers cannot use transducer decoding hotwords. Apply the
    # same racing vocabulary after recognition, but only in an unmistakable
    # tyre/pace context so normal Chinese speech is not rewritten globally.
    enabled_hotwords = _read_hotwords(hotwords_path)
    if re.search(r"(?:每圈|圈速|快|慢|差|換胎|换胎|輪胎|轮胎|tyres?|tires?)", normalized, re.IGNORECASE):
        if not enabled_hotwords or "雨胎" in enabled_hotwords:
            for mistaken in ("語態", "语态", "與胎", "与胎"):
                normalized = normalized.replace(mistaken, "雨胎")
        if not enabled_hotwords or "乾胎" in enabled_hotwords:
            for mistaken in ("乾態", "干态", "乾苔", "干苔"):
                normalized = normalized.replace(mistaken, "乾胎")
    # Mandarin ASR often renders "圈速是" (quan su shi) as the near-homophone
    # Chinese name "勸蘇軾". Correct it only when a car/position target is
    # present, so genuine lap-count questions containing "圈數" remain intact.
    lap_time_target = (
        r"(?:P\s*\d+|第[一二三四五六七八九十\d]+名|"
        r"組別(?:第一|領先)|组别(?:第一|领先)|頭車|头车|前車|前车|後車|后车|"
        r"class\s+leader|car\s+ahead|car\s+behind)"
    )
    lap_time_homophone = r"(?:勸蘇軾|劝苏轼|券速是|券數是|券数是|勸速是|劝速是|圈蘇軾|圈苏轼)"
    normalized = re.sub(
        rf"(?P<prefix>{lap_time_target}[^，。！？?]{{0,8}}?){lap_time_homophone}(?=\s*(?:多少|幾多|几多|多久|$))",
        lambda match: f"{match.group('prefix')}圈速是",
        normalized,
        flags=re.IGNORECASE,
    )
    return normalized


def _read_hotwords(path: str) -> set[str]:
    if not path:
        return set()
    try:
        return {
            line.strip()
            for line in Path(path).read_text(encoding="utf-8").splitlines()
            if line.strip() and not line.lstrip().startswith("#")
        }
    except OSError:
        return set()


def _normalize_stt_engine(value: str | None) -> str:
    normalized = (value or "").strip().lower()
    if normalized in {"sherpa", "sherpa-onnx"}:
        return "sherpa-onnx"
    if normalized in {"sensevoice", "sensevoice-onnx"}:
        return "sensevoice-onnx"
    if normalized in {"firered", "fireredasr2", "fire-red-asr2-ctc", "fire-red-asr2-ctc-int8"}:
        return "fire-red-asr2-ctc-int8"
    return "faster-whisper"


def resolve_stt_language(language: str | None) -> str | None:
    normalized = (language or "").strip().lower()
    if normalized.startswith("en"):
        return "en"
    if normalized.startswith("zh"):
        return "zh"
    return None


def _wav_duration_ms(wav_path: str) -> float:
    try:
        with wave.open(wav_path, "rb") as source:
            return round(source.getnframes() * 1000.0 / source.getframerate(), 1)
    except (wave.Error, OSError, ZeroDivisionError):
        return 0.0


def _optional_ms(value: object) -> float | None:
    return round(float(value) * 1000.0, 1) if isinstance(value, (int, float)) else None


def _elapsed_ms(started: float) -> float:
    return round((time.perf_counter() - started) * 1000.0, 1)


def racing_initial_prompt(language: str) -> str:
    if language == "en":
        return (
            "iRacing race engineer radio. P1, P2, P3, car number, class leader, car ahead, "
            "car behind, front gap, pace, lap time, top speed, maximum speed, delta, fuel, pit, pit window, box, tyres, "
            "wet tyres, slicks, traffic, repairs, push, save fuel."
            " headwind, tailwind, crosswind, wind direction, which corners, faster through the corner, attack, defend."
        )
    return (
        "iRacing 賽車工程師無線電。P1、P2、P3、車號、組別第一、頭車、前車、後車、差距、圈速、配速、"
        "油量、省油、進站、維修、輪胎、乾胎、雨胎、雨勢、風向、逆風、順風、側風、賽道、交通、最高尾速、極速、"
        "push、pace、fuel、gap、pit、box、headwind、tailwind、crosswind、哪些彎、哪個彎、進攻、防守。"
    )


class LlmService:
    def __init__(self, settings: Settings) -> None:
        self._settings = settings

    @property
    def configured(self) -> bool:
        return bool(self._settings.llm_base_url and self._settings.llm_model)

    async def classify(self, question: str, tool_keys: list[str]) -> str | None:
        system = "Select the one matching race-engineer tool key. Return only the key or unknown. Never calculate telemetry."
        result = await self._complete(system, json.dumps({"question": question, "toolKeys": tool_keys}, ensure_ascii=False), 24)
        key = result.strip().strip('"').lower()
        return key if key in tool_keys else None

    async def answer(self, transcript: str, telemetry: VoiceQueryTelemetry, bundle: VoiceToolBundle) -> str:
        language = "English" if telemetry.language.lower().startswith("en") else "Simplified Chinese (zh-CN), standard Mandarin"
        system = (
            f"Follow the bot's configured race-engineer name, persona and speaking style. Answer in {language}. Return only one short spoken radio reply. "
            "For identity questions, persona details may come from the bot configuration, but capabilities must match toolResult. "
            "For race questions, use only toolResult. raceContext is background only. Never calculate, infer, round, or invent numbers. "
            "Do not announce wet-tyre permission or official wet declarations such as 'wet tyres are permitted' or '已允许使用雨胎'. Report actual rain and track conditions or the supplied tyre advice instead. "
            "get_top_speed contains player-only observed speeds in km/h, not lap pace. Follow scope exactly; session peaks cover only since recording started, current lap is unfinished, and previous_lap_complete false means a partial observed peak. Compare only the supplied absolute difference and direction. Never substitute player speed for an opponent or straight-specific query or infer the cause. "
            "Fuel-derived earliest_lap/latest_lap are estimated fuel timing, not pit-lane access or an official service deadline. Never claim the pits, pit lane or pit window are closing or closed. "
            "In English say 'Based on fuel range, plan to pit by lap ...'. 中文应说『按剩余燃油估算，预计最迟第…圈进站』，不得说『进站窗口即将关闭』或『维修区关闭』。 Opponent pit patterns are estimates, not mandatory stops. "
            "If toolResult contains decision, preserve that local conclusion, reasons, and uncertainty exactly; never reverse it. "
            "conversationContext identifies only the topic of a short follow-up; never reuse facts or numbers from a previous turn. "
            "Every number must exactly match an acceptedForms value in allowedNumbers. If none are allowed, use no numbers. "
            "Use Arabic digits for race numbers. Never verbalize fields ending in _raw. Say 'track', never 'start-finish', when describing rain. Treat null as unknown."
        )
        user = {
            "driverQuestion": transcript,
            "raceContext": telemetry.race_context.model_dump(by_alias=True),
            "toolResult": bundle.tool_result.model_dump(by_alias=True),
            "allowedNumbers": [number.model_dump(by_alias=True) for number in bundle.allowed_numbers],
            "conversationContext": [turn.model_dump(by_alias=True) for turn in telemetry.conversation_context],
        }
        return (await self._complete(system, json.dumps(user, ensure_ascii=False, separators=(",", ":")), 120)).strip()

    async def _complete(self, system: str, user: str, max_tokens: int) -> str:
        if not self.configured:
            raise RuntimeError("LLM is not configured")
        headers = {"Authorization": f"Bearer {self._settings.llm_api_key}"} if self._settings.llm_api_key else {}
        body = {
            "model": self._settings.llm_model,
            "temperature": 0.1,
            "max_tokens": max_tokens,
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
        }
        async with httpx.AsyncClient(timeout=5) as client:
            response = await client.post(f"{self._settings.llm_base_url}/chat/completions", headers=headers, json=body)
            response.raise_for_status()
            return response.json()["choices"][0]["message"]["content"]


class SpeechSynthesisService:
    def __init__(self, settings: Settings) -> None:
        if settings.chinese_tts_engine not in {"piper", "melo", "moss"}:
            raise ValueError("Unsupported Chinese TTS engine")
        from .speech_client import SpeechRuntimeClient
        from .moss_tts import MossSpeechService
        self._moss = MossSpeechService(settings.moss_model_dir, settings.moss_cpu_threads, settings.moss_voice)
        self._settings = settings
        self._client = SpeechRuntimeClient()
        self._configured = False
        self._config_lock = asyncio.Lock()

    async def _configure(self):
        from .speech_client import SPEECH_FIELDS
        async with self._config_lock:
            if not self._configured:
                config = {key: getattr(self._settings, key) for key in SPEECH_FIELDS}
                if self._settings.chinese_tts_engine == "moss":
                    # This worker only handles English in MOSS mode.
                    config.update(chinese_tts_engine="piper", piper_model_zh="")
                await self._client.invoke("configure", {"settings": config})
                self._configured = True

    async def synthesize(self, text: str, output_path: str, language: str) -> None:
        from .melo_tts import prepare_melo_text
        if not language.lower().startswith("en") and self._settings.chinese_tts_engine == "moss":
            await self._moss.synthesize(text, output_path)
            return
        text = simplified_radio_text(text, language)
        if language.lower().startswith("en"):
            text = prepare_english_tts_text(text)
        elif self._settings.chinese_tts_engine == "melo":
            text = prepare_melo_text(text)
        await self._configure()
        await self._client.invoke("synthesize", {"text": text, "output_path": str(Path(output_path).resolve()), "language": language})

    async def warmup(self) -> None:
        if self._settings.chinese_tts_engine == "moss":
            await self._moss.warmup()
        await self._configure()
        await self._client.invoke("warmup_tts", timeout=90)

    async def close(self) -> None:
        await self._moss.close()
        await asyncio.to_thread(self._client.close)

    def _select_model(self, language: str) -> str:
        return (self._settings.piper_model_en if language.lower().startswith("en") else self._settings.piper_model_zh) or self._settings.piper_model

    @property
    def english_engine(self) -> str:
        return self._settings.english_tts_engine

    @property
    def kokoro_available(self) -> bool:
        return all(Path(path).is_file() for path in (self._settings.kokoro_model, self._settings.kokoro_voice, self._settings.kokoro_tokenizer))


class RadioFxService:
    def __init__(self, settings: Settings) -> None:
        from .speech_client import SpeechRuntimeClient
        self._settings = settings
        self._client = SpeechRuntimeClient()
        self._configured = False
        self._config_lock = asyncio.Lock()

    async def apply(self, voice_path: str, reply_path: str, mode: str = "full") -> None:
        async with self._config_lock:
            if not self._configured:
                await self._client.invoke("configure", {"settings": {"ffmpeg_executable": self._settings.ffmpeg_executable}})
                self._configured = True
        await self._client.invoke("fx", {"input_path": str(Path(voice_path).resolve()),
            "output_path": str(Path(reply_path).resolve()), "mode": mode}, timeout=15)

    async def close(self) -> None:
        await asyncio.to_thread(self._client.close)

    @property
    def available(self) -> bool:
        configured = self._settings.ffmpeg_executable
        try:
            return Path(configured).is_file() if Path(configured).is_absolute() else shutil.which(configured) is not None
        except OSError:
            return False


def _bounded_int(value: str, minimum: int, maximum: int, fallback: int) -> int:
    try:
        return min(maximum, max(minimum, int(value)))
    except ValueError:
        return fallback


def _bounded_float(value: str, minimum: float, maximum: float, fallback: float) -> float:
    try:
        return min(maximum, max(minimum, float(value)))
    except ValueError:
        return fallback
