"""Compatibility entry point; inference implementation lives in the pure speech package."""
import runpy
from pathlib import Path

if __name__ == "__main__":
    runpy.run_path(str(Path(__file__).resolve().parent.parent / "speech_runtime" / "melo_worker.py"), run_name="__main__")
