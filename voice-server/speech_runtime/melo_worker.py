"""Persistent CPU MeloTTS worker. JSON protocol only; no HTTP or credentials."""
from __future__ import annotations

import json
import os
import sys
import traceback
import math
from pathlib import Path


def main() -> None:
    protocol = sys.stdout
    protocol.reconfigure(encoding="utf-8")
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stderr.reconfigure(encoding="utf-8")
    sys.stdout = sys.stderr  # upstream progress messages must not corrupt JSON
    source = Path(os.environ["MELO_SOURCE_DIR"])
    data = Path(os.environ["MELO_DATA_DIR"])
    os.environ["HF_HOME"] = str(data / "hf-cache")
    os.environ["NLTK_DATA"] = str(data / "nltk")
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    sys.path.insert(0, str(source))
    import nltk
    nltk.data.path.insert(0, os.environ["NLTK_DATA"])
    import torch
    torch.set_num_threads(max(1, min(8, int(os.getenv("MELO_CPU_THREADS", "4")))))
    import unidic
    import unidic_lite
    unidic.DICDIR = unidic_lite.DICDIR
    from melo.api import TTS
    import soundfile
    from scipy.signal import resample_poly
    model = TTS(language="ZH", device="cpu")
    speaker = model.hps.data.spk2id["ZH"]
    # Warm inference, not just the acoustic checkpoint; discard synthetic audio.
    model.tts_to_file("语音准备就绪。", speaker, None, quiet=True)
    protocol.write(json.dumps({"ready": True}) + "\n")
    protocol.flush()
    for line in sys.stdin:
        try:
            if len(line) > 65536:
                raise ValueError("Melo request is too large")
            request = json.loads(line)
            if request.get("close"):
                break
            text = request["text"]
            if not isinstance(text, str) or not text.strip() or len(text) > 2000:
                raise ValueError("Invalid speech text")
            audio = model.tts_to_file(text, speaker, None, quiet=True)
            rate = int(model.hps.data.sampling_rate)
            divisor = math.gcd(rate, 24000)
            if rate != 24000:
                audio = resample_poly(audio, 24000 // divisor, rate // divisor)
            soundfile.write(request["outputPath"], audio, 24000, subtype="PCM_16")
            response = {"ok": True}
        except Exception as exc:
            response = {"ok": False, "error": type(exc).__name__}
        protocol.write(json.dumps(response) + "\n")
        protocol.flush()


if __name__ == "__main__":
    try:
        main()
    except Exception:
        traceback.print_exc(file=sys.stderr)
        raise
