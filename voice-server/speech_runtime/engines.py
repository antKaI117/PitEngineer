from __future__ import annotations
import asyncio
import json
import shutil
import subprocess
import wave
from pathlib import Path

class SpeechSynthesisService:
    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._kokoro = KokoroSynthesisService(settings)
        self._piper_voices: dict[str, object] = {}
        self._piper_lock = asyncio.Lock()
        from .melo_tts import MeloSpeechService
        self._melo = MeloSpeechService(settings.melo_python, settings.melo_source, settings.melo_data)

    async def synthesize(self, text: str, output_path: str, language: str) -> None:
        if not language.lower().startswith("en") and self._settings.chinese_tts_engine == "melo":
            await self._melo.synthesize(text, output_path)
            return
        if language.lower().startswith("en") and self._settings.english_tts_engine == "kokoro":
            await self._kokoro.synthesize(text, output_path)
            return

        model = self._select_model(language)
        if not model:
            raise RuntimeError(f"Piper model is not configured for {language}")

        async with self._piper_lock:
            voice = await self._get_piper_voice(model)
            synthesis_text = text

            def run() -> None:
                from piper.config import SynthesisConfig

                synthesis = SynthesisConfig(
                    length_scale=self._settings.piper_length_scale,
                    noise_scale=self._settings.piper_noise_scale,
                    noise_w_scale=self._settings.piper_noise_w_scale,
                )
                with wave.open(output_path, "wb") as wav:
                    first_chunk = True
                    silence = bytes(int(voice.config.sample_rate * 0.16 * 2))
                    for chunk in voice.synthesize(synthesis_text, synthesis):
                        if first_chunk:
                            wav.setframerate(chunk.sample_rate)
                            wav.setsampwidth(chunk.sample_width)
                            wav.setnchannels(chunk.sample_channels)
                            first_chunk = False
                        else:
                            wav.writeframes(silence)
                        wav.writeframes(chunk.audio_int16_bytes)
                if first_chunk:
                    raise RuntimeError("Piper produced no audio")

            await asyncio.wait_for(asyncio.to_thread(run), timeout=15)

    async def warmup(self) -> None:
        if self._settings.chinese_tts_engine == "melo":
            await self._melo.warmup()
        elif self._settings.piper_model_zh:
            await asyncio.wait_for(self._get_piper_voice(self._settings.piper_model_zh), timeout=15)
        if self._settings.english_tts_engine == "kokoro":
            await self._kokoro.warmup()
        elif self._settings.piper_model_en:
            await asyncio.wait_for(self._get_piper_voice(self._settings.piper_model_en), timeout=15)

    async def close(self) -> None:
        await self._melo.close()

    async def _get_piper_voice(self, model: str):
        voice = self._piper_voices.get(model)
        if voice is None:
            from piper import PiperVoice

            voice = await asyncio.to_thread(PiperVoice.load, model)
            self._piper_voices[model] = voice
        return voice

    def _select_model(self, language: str) -> str:
        if language.lower().startswith("en"):
            return self._settings.piper_model_en or self._settings.piper_model
        return self._settings.piper_model_zh or self._settings.piper_model

    @property
    def english_engine(self) -> str:
        return self._settings.english_tts_engine

    @property
    def kokoro_available(self) -> bool:
        return self._kokoro.available


class KokoroSynthesisService:
    """Lazy, CPU-only Kokoro ONNX runtime for the British bm_george voice."""

    sample_rate = 24_000

    def __init__(self, settings: Settings) -> None:
        self._settings = settings
        self._runtime = None
        self._lock = asyncio.Lock()

    @property
    def available(self) -> bool:
        return all(
            Path(path).is_file()
            for path in (
                self._settings.kokoro_model,
                self._settings.kokoro_voice,
                self._settings.kokoro_tokenizer,
            )
        )

    async def synthesize(self, text: str, output_path: str) -> None:
        runtime = await self._get_runtime()

        def run() -> None:
            import numpy as np

            session, tokenizer, voice = runtime
            phonemes = tokenizer.phonemize(text, "en-gb")
            tokens = tokenizer.tokenize(phonemes)
            if not tokens:
                raise RuntimeError("Kokoro produced no English phonemes")
            if len(tokens) > 510:
                raise RuntimeError("Kokoro reply is longer than 510 phonemes")

            style = voice[min(len(tokens), voice.shape[0] - 1)]
            audio = session.run(
                None,
                {
                    "input_ids": np.array([[0, *tokens, 0]], dtype=np.int64),
                    "style": style.astype(np.float32),
                    "speed": np.array([self._settings.kokoro_speed], dtype=np.float32),
                },
            )[0].reshape(-1)
            pcm = (np.clip(audio, -1.0, 1.0) * 32767).astype(np.int16)
            with wave.open(output_path, "wb") as wav:
                wav.setnchannels(1)
                wav.setsampwidth(2)
                wav.setframerate(self.sample_rate)
                wav.writeframes(pcm.tobytes())

        await asyncio.wait_for(asyncio.to_thread(run), timeout=20)

    async def warmup(self) -> None:
        await asyncio.wait_for(self._get_runtime(), timeout=15)

    async def _get_runtime(self):
        if self._runtime is not None:
            return self._runtime
        async with self._lock:
            if self._runtime is None:
                self._runtime = await asyncio.to_thread(self._load_runtime)
        return self._runtime

    def _load_runtime(self):
        if not self.available:
            raise RuntimeError(
                "Kokoro bm_george files are missing; check KOKORO_MODEL, KOKORO_VOICE and KOKORO_TOKENIZER"
            )

        import numpy as np
        import onnxruntime as ort
        from kokoro_onnx.tokenizer import Tokenizer

        options = ort.SessionOptions()
        # Graph optimisation increases inference latency for this quantized
        # Kokoro model on the tested Threadripper system. Keeping it disabled
        # also avoids multi-minute EXTENDED/ALL initialisation on some CPUs.
        options.graph_optimization_level = ort.GraphOptimizationLevel.ORT_DISABLE_ALL
        options.execution_mode = ort.ExecutionMode.ORT_SEQUENTIAL
        options.intra_op_num_threads = self._settings.stt_cpu_threads
        options.inter_op_num_threads = 1
        session = ort.InferenceSession(
            self._settings.kokoro_model,
            sess_options=options,
            providers=["CPUExecutionProvider"],
        )
        with open(self._settings.kokoro_tokenizer, encoding="utf-8") as source:
            vocab = json.load(source)["model"]["vocab"]
        tokenizer = Tokenizer(vocab=vocab)
        voice = np.fromfile(self._settings.kokoro_voice, dtype=np.float32).reshape(-1, 1, 256)
        return session, tokenizer, voice


class RadioFxService:
    def __init__(self, settings: Settings) -> None:
        self._settings = settings

    async def apply(self, voice_path: str, reply_path: str, mode: str = "full") -> None:
        # Simulate a motorsport intercom rather than only a telephone EQ:
        # narrow-band microphone, hard compression, mild codec breakup,
        # audible carrier/static, and short push/release squelch chirps.
        audio_filter = (
            "[0:a]aresample=16000,aformat=sample_fmts=fltp:channel_layouts=mono,"
            "highpass=f=360,lowpass=f=3100,"
            "acompressor=threshold=-24dB:ratio=8:attack=2:release=45:makeup=4,"
            "acrusher=bits=7:mix=0.18,volume=1.35[voice];"
            "[1:a]highpass=f=500,lowpass=f=3400,volume=0.16[static];"
            "[voice][static]amix=inputs=2:duration=first:weights='1 0.22':normalize=0,"
            "alimiter=limit=0.90[radio]"
        )
        if mode == "full":
            audio_filter += ";[2:a]afade=t=out:st=0:d=0.055,volume=0.20[open];[3:a]afade=t=in:st=0:d=0.045,volume=0.16[close];[open][radio][close]concat=n=3:v=0:a=1[out]"
            output_label = "out"
        elif mode == "open":
            audio_filter += ";[2:a]afade=t=out:st=0:d=0.055,volume=0.20[open];[open][radio]concat=n=2:v=0:a=1[out]"
            output_label = "out"
        elif mode == "close":
            audio_filter += ";[3:a]afade=t=in:st=0:d=0.045,volume=0.16[close];[radio][close]concat=n=2:v=0:a=1[out]"
            output_label = "out"
        else:
            output_label = "radio"

        def run() -> None:
            try:
                result = subprocess.run(
                    [
                        self._settings.ffmpeg_executable,
                        "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
                        "-i", voice_path,
                        "-f", "lavfi", "-i", "anoisesrc=color=pink:amplitude=0.10:sample_rate=16000",
                        "-f", "lavfi", "-i", "sine=frequency=1250:sample_rate=16000:duration=0.055",
                        "-f", "lavfi", "-i", "sine=frequency=850:sample_rate=16000:duration=0.045",
                        "-filter_complex", audio_filter, "-map", f"[{output_label}]",
                        "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", reply_path,
                    ],
                    check=True,
                    timeout=8,
                    capture_output=True,
                )
                if not Path(reply_path).is_file() or Path(reply_path).stat().st_size < 44:
                    raise RuntimeError("FFmpeg produced no valid radio audio")
            except FileNotFoundError as exc:
                raise RuntimeError(f"FFmpeg was not found: {self._settings.ffmpeg_executable}") from exc
            except subprocess.TimeoutExpired as exc:
                raise RuntimeError("FFmpeg radio effect timed out") from exc
            except subprocess.CalledProcessError as exc:
                detail = exc.stderr.decode("utf-8", errors="replace").strip() if exc.stderr else "unknown error"
                raise RuntimeError(f"FFmpeg radio effect failed: {detail[:240]}") from exc

        await asyncio.to_thread(run)

    @property
    def available(self) -> bool:
        configured = self._settings.ffmpeg_executable
        candidate = Path(configured)
        try:
            return candidate.is_file() if candidate.is_absolute() else shutil.which(configured) is not None
        except OSError:
            # A restricted host may deny probing a WinGet link. Report the
            # capability as unavailable without breaking the health endpoint.
            return False
