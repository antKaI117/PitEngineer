"""Local persistent Melo worker and deterministic spoken-number preparation."""
from __future__ import annotations

import asyncio
import json
import os
import re
from pathlib import Path

class MeloSpeechService:
    def __init__(self, python: str, source: str, data: str) -> None:
        self.python, self.source, self.data = python, source, data
        self._process: asyncio.subprocess.Process | None = None
        self._lock = asyncio.Lock()

    async def warmup(self) -> None:
        if self._process is not None:
            if self._process.returncode is not None:
                raise RuntimeError("Melo worker exited; restart the voice runtime")
            return
        if not Path(self.python).is_file() or not Path(self.source, "melo", "api.py").is_file():
            raise RuntimeError("Melo runtime is not installed")
        env = {key: value for key, value in os.environ.items()
               if not any(secret in key.upper() for secret in ("TOKEN", "API_KEY", "SHARED_KEY"))}
        env.update(MELO_SOURCE_DIR=self.source, MELO_DATA_DIR=self.data,
                   PYTHONUTF8="1", PYTHONIOENCODING="utf-8")
        self._process = await asyncio.create_subprocess_exec(
            self.python, str(Path(__file__).with_name("melo_worker.py")),
            stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE,
            stderr=asyncio.subprocess.DEVNULL, env=env,
            creationflags=0x08000000 if os.name == "nt" else 0)
        try:
            response = await asyncio.wait_for(self._read(), timeout=60)
            if response.get("ready") is not True:
                raise RuntimeError("Melo did not finish warmup")
        except BaseException:
            await self.close()
            raise

    async def _read(self) -> dict:
        assert self._process is not None and self._process.stdout is not None
        line = await self._process.stdout.readline()
        if not line:
            raise RuntimeError("Melo worker exited without a response")
        return json.loads(line)

    async def synthesize(self, text: str, output_path: str) -> None:
        async with self._lock:
            await self.warmup()
            assert self._process is not None and self._process.stdin is not None
            payload = json.dumps({"text": text, "outputPath": str(Path(output_path).resolve())})
            self._process.stdin.write((payload + "\n").encode("utf-8"))
            await self._process.stdin.drain()
            try:
                response = await asyncio.wait_for(self._read(), timeout=20)
                if response.get("ok") is not True:
                    raise RuntimeError("Melo synthesis failed: " + str(response.get("error")))
            except BaseException:
                # A timed-out native inference must never handle another request.
                await self.close()
                raise

    async def close(self) -> None:
        process, self._process = self._process, None
        if process is not None and process.returncode is None:
            process.kill()
            await process.wait()
