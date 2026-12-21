"""Install pinned official CPU inference source/assets; never run during synthesis."""
from pathlib import Path
import argparse
import json
import hashlib
from urllib.request import urlopen
from huggingface_hub import snapshot_download

ROOT = Path(__file__).resolve().parent
SOURCE_REVISION = "8b7bcc9341b3b4ef3a3a58ba1338a7d85ff133eb"
MODELS = (
    ("MOSS-TTS-Nano-100M-ONNX", "f52645cb467506d8e18e746ddd59482685b74e58"),
    ("MOSS-Audio-Tokenizer-Nano-ONNX", "ceff0d0749bfb3fa2d61149794ec6feef0d1e1ae"),
)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--official-source", type=Path)
    parser.add_argument("--official-python", type=Path)
    args = parser.parse_args()
    target = ROOT / "models" / "moss-tts-nano"
    if args.official_source or args.official_python:
        if not args.official_source or not args.official_python:
            parser.error("Both --official-source and --official-python are required")
        source, python = args.official_source.resolve(), args.official_python.resolve()
        for file in (source / "onnx_tts_runtime.py", source / "text_normalization_pipeline.py",
                     source / "assets" / "audio" / "zh_1.wav", python):
            if not file.is_file():
                parser.error("Required official runtime file missing: " + str(file))
        target.mkdir(parents=True, exist_ok=True)
        (target / "official-runtime.json").write_text(
            json.dumps({"source": str(source), "python": str(python)}, indent=2), encoding="utf-8")
        print("Official MOSS runtime configured. Existing CPU models are reused.")
        return
    runtime = target / "runtime"
    runtime.mkdir(parents=True, exist_ok=True)
    for name in ("ort_cpu_runtime.py", "LICENSE"):
        url = f"https://raw.githubusercontent.com/OpenMOSS/MOSS-TTS-Nano/{SOURCE_REVISION}/{name}"
        with urlopen(url, timeout=60) as response:
            content = response.read()
        if name == "ort_cpu_runtime.py" and hashlib.sha256(content).hexdigest() != (
                "99477efaff28c12c0c8e16a6b4aab4e880a70851693fa303d932415ba180cbd5"):
            raise RuntimeError("Official CPU runtime integrity check failed")
        (runtime / name).write_bytes(content)
    for name, revision in MODELS:
        snapshot_download(repo_id=f"OpenMOSS-Team/{name}", revision=revision,
                          local_dir=target / name,
                          allow_patterns=["*.onnx", "*.data", "*.json", "tokenizer.model", "LICENSE*"])
    print("MOSS CPU assets installed:", target)


if __name__ == "__main__":
    main()
