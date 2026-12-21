from __future__ import annotations

import argparse
import asyncio
import json
import os
import time
from pathlib import Path

from voice_server.services import Settings, create_speech_to_text_service


async def main(service, wav_paths: list[str]) -> int:
    try:
        for value in wav_paths:
            path = str(Path(value).resolve())
            started = time.perf_counter()
            text = await service.transcribe(path, "auto")
            print(json.dumps({
                "path": path,
                "text": text,
                "wallMs": round((time.perf_counter() - started) * 1000, 1),
                "diagnostic": service.last_diagnostic,
            }, ensure_ascii=False), flush=True)
    finally:
        close = getattr(service, "close", None)
        if close is not None:
            await close()
    return 0


def run() -> int:
    parser = argparse.ArgumentParser(description="Benchmark an offline sherpa-onnx STT runtime.")
    parser.add_argument(
        "--engine",
        choices=("sensevoice-onnx", "fire-red-asr2-ctc-int8"),
        default="sensevoice-onnx",
    )
    parser.add_argument("wav", nargs="+")
    args = parser.parse_args()
    os.environ["STT_ENGINE"] = args.engine
    # Construct the native worker before starting the Windows asyncio loop.
    print(f"Starting {args.engine} worker...", flush=True)
    service = create_speech_to_text_service(Settings.from_environment())
    print(f"{args.engine} worker ready.", flush=True)
    return asyncio.run(main(service, args.wav))


if __name__ == "__main__":
    raise SystemExit(run())
