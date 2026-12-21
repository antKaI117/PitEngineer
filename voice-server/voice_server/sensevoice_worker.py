from __future__ import annotations

import argparse
import json
import time
import wave
from pathlib import Path

import numpy as np
import sherpa_onnx


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--engine", choices=("sensevoice", "fire-red-asr2-ctc"), default="sensevoice")
    parser.add_argument("--model-dir", required=True)
    parser.add_argument("--threads", type=int, default=4)
    parser.add_argument("--ipc-dir", required=True)
    args = parser.parse_args()
    model_dir = Path(args.model_dir)
    ipc_dir = Path(args.ipc_dir)
    ipc_dir.mkdir(parents=True, exist_ok=True)
    try:
        if args.engine == "fire-red-asr2-ctc":
            recognizer = sherpa_onnx.OfflineRecognizer.from_fire_red_asr_ctc(
                model=str(model_dir / "model.int8.onnx"),
                tokens=str(model_dir / "tokens.txt"),
                num_threads=max(1, min(args.threads, 8)),
                decoding_method="greedy_search",
                provider="cpu",
            )
        else:
            recognizer = sherpa_onnx.OfflineRecognizer.from_sense_voice(
                model=str(model_dir / "model.int8.onnx"),
                tokens=str(model_dir / "tokens.txt"),
                num_threads=max(1, min(args.threads, 8)),
                sample_rate=16000,
                language="auto",
                use_itn=True,
                provider="cpu",
            )
        _write_json(ipc_dir / "ready.json", {"ready": True})
    except Exception as exc:
        _write_json(ipc_dir / "ready.json", {"ready": False, "error": f"{type(exc).__name__}: {exc}"})
        return 1

    while not (ipc_dir / "stop").exists():
        requests = list(ipc_dir.glob("*.request.json"))
        if not requests:
            time.sleep(0.01)
            continue
        for request_path in requests:
            response_path = request_path.with_name(request_path.name.replace(".request.json", ".response.json"))
            try:
                request = json.loads(request_path.read_text(encoding="utf-8"))
                wav_path = str(request.get("wavPath", ""))
                started = time.perf_counter()
                with wave.open(wav_path, "rb") as source:
                    if source.getnchannels() != 1 or source.getsampwidth() != 2 or source.getframerate() != 16000:
                        raise ValueError("SenseVoice requires 16 kHz mono PCM16 audio")
                    pcm = source.readframes(source.getnframes())
                samples = np.frombuffer(pcm, dtype="<i2").astype(np.float32) / 32768.0
                stream = recognizer.create_stream()
                stream.accept_waveform(16000, samples)
                recognizer.decode_stream(stream)
                result = stream.result
                payload: dict[str, object] = {
                    "text": result.text.strip(),
                    "language": getattr(result, "lang", None),
                    "elapsedMs": round((time.perf_counter() - started) * 1000, 1),
                }
            except Exception as exc:
                payload = {"error": f"{type(exc).__name__}: {exc}"}
            _write_json(response_path, payload)
            request_path.unlink(missing_ok=True)
    return 0


def _write_json(path: Path, payload: dict[str, object]) -> None:
    temporary = path.with_suffix(path.suffix + ".tmp")
    temporary.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    temporary.replace(path)


if __name__ == "__main__":
    raise SystemExit(main())
