"""Local Chinese CPU acceptance, no STT, provider call or settings changes."""
import asyncio
import argparse
import base64
import hashlib
import json
from pathlib import Path
import time
import wave
import urllib.parse
import urllib.request

from voice_server.moss_tts import MossSpeechService
from voice_server.services import Settings, RadioFxService


async def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--official-url", help="Optional local official app for PCM parity comparison")
    args = parser.parse_args()
    root = Path(__file__).resolve().parent
    output = root.parent / ".local-data" / "moss-aligned-acceptance"
    output.mkdir(parents=True, exist_ok=True)
    service = MossSpeechService(str(root / "models" / "moss-tts-nano"))
    fx = RadioFxService(Settings.from_environment())
    results = []
    try:
        start = time.perf_counter()
        await service.warmup()
        print("warmup_ms", round((time.perf_counter() - start) * 1000), flush=True)
        for index, text in enumerate(("前車領先 2.8 秒。", "目前燃油 26.9 公升，預計還能跑 10.3 圈。",
                                      "P1 上一圈 1:36.050。", "前車 pace 更快，暫時保持節奏。",
                                      "前車領先 2.8 秒。")):
            path = output / f"chinese-{index + 1}.wav"
            start = time.perf_counter()
            await service.synthesize(text, str(path))
            elapsed = round((time.perf_counter() - start) * 1000)
            with wave.open(str(path)) as audio:
                row = dict(text=text, elapsed_ms=elapsed, sample_rate=audio.getframerate(),
                           channels=audio.getnchannels(), duration_s=audio.getnframes() / audio.getframerate())
                row["pcm_sha256"] = hashlib.sha256(audio.readframes(audio.getnframes())).hexdigest()
                assert audio.getsampwidth() == 2 and row["duration_s"] > 0
            radio_path = output / f"chinese-{index + 1}-radio.wav"
            await fx.apply(str(path), str(radio_path))
            with wave.open(str(radio_path)) as radio:
                assert radio.getframerate() == 16000 and radio.getnchannels() == 1
                assert radio.getsampwidth() == 2 and radio.getnframes() > 0
                row["radio_fx"] = "16000 Hz mono PCM16"
            results.append(row)
            print(json.dumps(row, ensure_ascii=False), flush=True)
        assert results[0]["pcm_sha256"] == results[-1]["pcm_sha256"], "Repeated text changed audio with the same seed"
        if args.official_url:
            data = urllib.parse.urlencode({
                "text": results[0]["text"], "demo_id": "demo-1", "seed": 1234,
                "max_new_frames": 375, "voice_clone_max_text_tokens": 75, "cpu_threads": 4,
                "enable_text_normalization": "1", "enable_normalize_tts_text": "1",
            }).encode("utf-8")
            def compare():
                with urllib.request.urlopen(args.official_url.rstrip("/") + "/api/generate", data=data, timeout=120) as response:
                    result = json.load(response)
                path = output / "official-reference.wav"
                path.write_bytes(base64.b64decode(result["audio_base64"]))
                with wave.open(str(path)) as audio:
                    digest = hashlib.sha256(audio.readframes(audio.getnframes())).hexdigest()
                return digest
            digest = await asyncio.to_thread(compare)
            assert results[0]["pcm_sha256"] == digest, "PCM differs from official deployment"
            print("official_pcm_identical true", flush=True)
            results[0]["official_pcm_identical"] = True
        (output / "results.json").write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
    finally:
        await service.close()


if __name__ == "__main__":
    asyncio.run(main())
