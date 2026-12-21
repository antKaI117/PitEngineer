"""Packaged loopback-only voice entry point; never invokes a system Python."""
import os
import sys
import json
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent))
import uvicorn

if __name__ == "__main__":
    root = Path(__file__).resolve().parent
    manifest = json.loads((root / "package.json").read_text(encoding="utf-8"))
    if manifest.get("sttEngine") == "faster-whisper":
        model = (root / manifest["sttModel"]).resolve()
        if not model.is_relative_to(root) or not (model / "model.bin").is_file():
            raise RuntimeError("Bundled faster-whisper model is missing")
        os.environ["STT_ENGINE"] = "faster-whisper"
        os.environ["STT_MODEL"] = str(model)
        os.environ["HF_HUB_OFFLINE"] = "1"
        os.environ["TRANSFORMERS_OFFLINE"] = "1"
    if not os.environ.get("RACE_ENGINEER_SHARED_TOKEN"):
        raise RuntimeError("A per-process runtime token is required")
    uvicorn.run("app:app", host="127.0.0.1", port=int(os.environ["VOICE_RUNTIME_PORT"]))
