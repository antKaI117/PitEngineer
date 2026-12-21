from __future__ import annotations

import argparse
import asyncio
import json
from dataclasses import replace
from pathlib import Path

from voice_server.services import Settings, SpeechToTextService


async def run(args: argparse.Namespace) -> None:
    wav_path = Path(args.wav).resolve()
    if not wav_path.is_file():
        raise FileNotFoundError(wav_path)

    base = Settings.from_environment()
    for model in args.models:
        service = SpeechToTextService(replace(
            base,
            stt_model=model,
            stt_beam_size=args.beam_size,
            stt_diagnostics_path="",
        ))
        for run_number in range(1, args.runs + 1):
            transcript = None
            error = None
            try:
                transcript = await service.transcribe(str(wav_path), args.language)
            except Exception as exc:  # The diagnostic still records rejected runs.
                error = f"{type(exc).__name__}: {exc}"
            print(json.dumps({
                "run": run_number,
                "transcript": transcript,
                "error": error,
                **(service.last_diagnostic or {}),
            }, ensure_ascii=False))


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(description="Benchmark one WAV against one or more faster-whisper models.")
    parser.add_argument("wav", help="16 kHz, mono, 16-bit PCM WAV file")
    parser.add_argument("--models", nargs="+", required=True, help="Local model directories or faster-whisper model names")
    parser.add_argument("--language", default="auto", choices=("auto", "zh-HK", "en"))
    parser.add_argument("--beam-size", type=int, default=1, choices=range(1, 6))
    parser.add_argument("--runs", type=int, default=3)
    return parser.parse_args()


if __name__ == "__main__":
    asyncio.run(run(parse_args()))
