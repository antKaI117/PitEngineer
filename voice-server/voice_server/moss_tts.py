"""Isolated, cancellable Chinese CPU ONNX synthesis, cached between replies."""
import asyncio
import json
import os
from pathlib import Path

class MossSpeechService:
    def __init__(self, model_dir: str, threads: int = 4, voice: str = "zh_1"):
        self.model_dir, self.threads, self.voice = model_dir, threads, voice
        self._process = None
        self._lock = asyncio.Lock()

    async def _read(self):
        line = await self._process.stdout.readline()
        if not line:
            raise RuntimeError("MOSS worker exited without a response")
        return json.loads(line)

    async def _start(self):
        if self._process is not None:
            if self._process.returncode is not None:
                raise RuntimeError("MOSS worker exited; restart the voice runtime")
            return
        config_path = Path(self.model_dir, "official-runtime.json")
        if not config_path.is_file():
            raise RuntimeError("MOSS official runtime not configured; run setup-moss.py --official-source PATH --official-python PATH")
        config = json.loads(config_path.read_text(encoding="utf-8"))
        python = config["python"]
        if not Path(python).is_file():
            raise RuntimeError("MOSS official Python is missing; rerun setup-moss.py")
        env = {key: value for key, value in os.environ.items()
               if not any(secret in key.upper() for secret in ("TOKEN", "API_KEY", "SHARED_KEY"))}
        env.update(MOSS_MODEL_DIR=self.model_dir, MOSS_CPU_THREADS=str(self.threads), MOSS_VOICE=self.voice,
                   PYTHONUTF8="1", PYTHONIOENCODING="utf-8", HF_HUB_OFFLINE="1")
        self._process = await asyncio.create_subprocess_exec(
            python, str(Path(__file__).with_name("moss_worker.py")),
            stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.DEVNULL, env=env,
            creationflags=0x08000000 if os.name == "nt" else 0)
        try:
            response = await asyncio.wait_for(self._read(), timeout=60)
            if response.get("ready") is not True or response.get("provider") != "CPUExecutionProvider":
                raise RuntimeError("MOSS CPU warmup failed")
        except BaseException:
            await self.close()
            raise

    async def warmup(self):
        async with self._lock:
            await self._start()

    async def synthesize(self, text: str, output_path: str):
        async with self._lock:
            await self._start()
            payload = {"text": text, "outputPath": str(Path(output_path).resolve())}
            try:
                self._process.stdin.write((json.dumps(payload) + "\n").encode("utf-8"))
                await self._process.stdin.drain()
                response = await asyncio.wait_for(self._read(), timeout=20)
                if response.get("ok") is not True:
                    raise RuntimeError("MOSS synthesis failed: " + str(response.get("error")))
            except BaseException:
                await self.close()
                raise

    async def close(self):
        process, self._process = self._process, None
        if process is not None and process.returncode is None:
            process.kill()
            await process.wait()
