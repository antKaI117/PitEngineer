"""Persistent worker using the configured official MOSS ONNX deployment."""
from __future__ import annotations

import json
import os
from pathlib import Path
import sys
import wave


class MossRuntime:
    def __init__(self, model_dir: str, threads: int, voice: str):
        config = json.loads(Path(model_dir, "official-runtime.json").read_text(encoding="utf-8"))
        source = Path(config["source"])
        sys.path.insert(0, str(source))
        from onnx_tts_runtime import OnnxTtsRuntime
        from text_normalization_pipeline import WeTextProcessingManager
        self.runtime = OnnxTtsRuntime(
            model_dir=model_dir, thread_count=max(1, min(8, threads)),
            execution_provider="cpu", sample_mode="fixed", max_new_frames=375,
            output_dir=Path(model_dir) / "output")
        if any(session.get_providers() != ["CPUExecutionProvider"]
               for session in self.runtime.sessions.values()):
            raise RuntimeError("MOSS requires CPUExecutionProvider exclusively")
        self.voice = voice
        self.prompt_path = source / "assets" / "audio" / (voice + ".wav")
        if not self.prompt_path.is_file():
            raise RuntimeError("MOSS official reference audio is missing")
        self.normalizer = WeTextProcessingManager()
        status = self.normalizer.ensure_ready()
        if not status.ready:
            raise RuntimeError(status.error or status.message)
        self.runtime._text_normalizer_manager = self.normalizer
        self.runtime.warmup()

    def synthesize(self, text: str, path: str):
        import numpy as np
        from text_normalization_pipeline import prepare_tts_request_texts
        # Match app_onnx.py: normalize once before invoking its ONNX runtime.
        prepared = prepare_tts_request_texts(
            text=text, enable_wetext=True, enable_normalize_tts_text=True,
            text_normalizer_manager=self.normalizer)
        result = self.runtime.synthesize(
            text=str(prepared["text"]), prompt_audio_path=str(self.prompt_path),
            output_audio_path=path, sample_mode="fixed", do_sample=True,
            streaming=False, max_new_frames=375, voice_clone_max_text_tokens=75,
            enable_wetext=False, enable_normalize_tts_text=False, seed=1234)
        audio = np.asarray(result["waveform"])
        if audio.size == 0 or not np.isfinite(audio).all():
            raise RuntimeError("MOSS returned empty or invalid audio")
        for chunk in result["chunk_results"]:
            frames = chunk["generated_frames"]
            if not frames or len(frames) >= 375:
                raise RuntimeError("MOSS generated empty or potentially truncated audio")
        # Match the official web response's PCM conversion (truncation); the
        # lower-level runtime WAV writer rounds instead, differing by one LSB.
        pcm = (np.clip(audio, -1.0, 1.0) * 32767.0).astype("<i2")
        with wave.open(path, "wb") as output:
            output.setnchannels(pcm.shape[1])
            output.setsampwidth(2)
            output.setframerate(int(result["sample_rate"]))
            output.writeframes(pcm.tobytes())
        return {"normalizedText": prepared["text"], "chunks": result["text_chunks"],
                "seed": 1234, "voice": self.voice}


def main():
    protocol = sys.stdout
    protocol.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout = sys.stderr
    runtime = MossRuntime(os.environ["MOSS_MODEL_DIR"], int(os.getenv("MOSS_CPU_THREADS", "4")),
                          os.getenv("MOSS_VOICE", "zh_1"))
    protocol.write(json.dumps({"ready": True, "provider": "CPUExecutionProvider"}) + "\n")
    protocol.flush()
    for line in sys.stdin:
        try:
            request = json.loads(line)
            text = request["text"]
            if not isinstance(text, str) or not text.strip() or len(text) > 2000:
                raise ValueError("Invalid speech text")
            detail = runtime.synthesize(text, request["outputPath"])
            response = {"ok": True, **detail}
        except Exception as exc:
            response = {"ok": False, "error": type(exc).__name__ + ": " + str(exc)[:300]}
        protocol.write(json.dumps(response) + "\n")
        protocol.flush()


if __name__ == "__main__":
    main()
