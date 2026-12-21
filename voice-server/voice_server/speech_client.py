"""Private generic speech IPC adapter; never sends race DTOs or credentials."""
from __future__ import annotations

import asyncio
import json
import os
import queue
import signal
import subprocess
import sys
import threading
import uuid
from pathlib import Path
from types import SimpleNamespace

SPEECH_FIELDS = ("stt_cpu_threads", "english_tts_engine", "chinese_tts_engine", "piper_model",
    "piper_model_en", "piper_model_zh", "piper_length_scale", "piper_noise_scale", "piper_noise_w_scale",
    "kokoro_model", "kokoro_voice", "kokoro_tokenizer", "kokoro_speed", "melo_python", "melo_source",
    "melo_data", "ffmpeg_executable")


class SpeechRuntimeClient:
    def __init__(self):
        self._process = None
        self._lock = threading.Lock()
        self._responses = queue.Queue(maxsize=4)
        self._poisoned = False

    def _start(self):
        if self._poisoned: raise RuntimeError("Speech worker restart required")
        if self._process is not None:
            if self._process.poll() is not None: raise RuntimeError("Speech worker exited")
            return
        worker = Path(__file__).resolve().parent.parent / "speech_runtime" / "worker.py"
        # Allow-list environment: no model-provider key, shared token or private PYTHONPATH.
        allowed = {"PATH", "SYSTEMROOT", "WINDIR", "TEMP", "TMP", "HOME", "USERPROFILE", "APPDATA",
                   "LOCALAPPDATA", "NUMBER_OF_PROCESSORS", "HF_HUB_OFFLINE", "TRANSFORMERS_OFFLINE"}
        env = {key: value for key, value in os.environ.items() if key.upper() in allowed}
        self._process = subprocess.Popen([sys.executable, "-I", str(worker)],
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
            text=True, encoding="utf-8", env=env, creationflags=0x08000000 if os.name == "nt" else 0,
            start_new_session=os.name != "nt")
        process = self._process
        def read():
            try:
                while line := process.stdout.readline(1024 * 1024 + 1):
                    if len(line) > 1024 * 1024 or not line.endswith("\n"): break
                    self._responses.put_nowait(json.loads(line))
            except Exception:
                pass
            finally:
                try: self._responses.put_nowait(None)
                except queue.Full: pass
        threading.Thread(target=read, name="speech-ipc", daemon=True).start()

    def call(self, operation, payload=None, timeout=30):
        with self._lock:
            self._start()
            request_id = uuid.uuid4().hex
            try:
                request = {"version": "1.0", "id": request_id, "operation": operation, "payload": payload or {}}
                self._process.stdin.write(json.dumps(request) + "\n")
                self._process.stdin.flush()
                response = self._responses.get(timeout=timeout)
                if not isinstance(response, dict) or response.get("version") != "1.0" or response.get("id") != request_id:
                    raise RuntimeError("Invalid speech worker response")
                if response.get("ok") is not True: raise RuntimeError("Speech worker failed: " + str(response.get("error")))
                return response["result"]
            except BaseException:
                self.close()
                raise

    async def invoke(self, operation, payload=None, timeout=30):
        try:
            return await asyncio.to_thread(self.call, operation, payload, timeout)
        except BaseException:
            await asyncio.to_thread(self.close)
            raise

    def close(self):
        self._poisoned = True
        process = self._process
        if process is None: return
        # Only this owned worker and its Melo/FFmpeg children; never all Python processes.
        if process.poll() is None:
            if os.name == "nt":
                subprocess.run(["taskkill", "/PID", str(process.pid), "/T", "/F"],
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=10, creationflags=0x08000000)
            else:
                os.killpg(process.pid, signal.SIGKILL)
            process.wait(timeout=10)
        if process.stdin: process.stdin.close()
        if process.stdout: process.stdout.close()


class RemoteWhisperModel:
    def __init__(self, model, *, client=None, **options):
        self.client = client or SpeechRuntimeClient()
        self.client.call("load_stt", {"model": model, **options}, timeout=90)

    def transcribe(self, path, **options):
        result = self.client.call("transcribe", {"input_path": str(Path(path).resolve()),
            "language": options["language"], "beam_size": options["beam_size"],
            "initial_prompt": options["initial_prompt"]}, timeout=65)
        return ([SimpleNamespace(**segment) for segment in result["segments"]], SimpleNamespace(**result["info"]))

    def close(self):
        self.client.close()
