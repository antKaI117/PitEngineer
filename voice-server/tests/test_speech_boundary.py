import ast
import asyncio
import json
import os
import queue
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import AsyncMock, patch

from speech_runtime.worker import validate
from voice_server.speech_client import SpeechRuntimeClient, SPEECH_FIELDS
from voice_server.services import Settings, SpeechSynthesisService


class SpeechBoundaryTests(unittest.TestCase):
    def test_pure_component_has_no_private_imports_or_race_contracts(self):
        root = Path(__file__).resolve().parents[1] / "speech_runtime"
        for path in root.glob("*.py"):
            tree = ast.parse(path.read_text(encoding="utf-8"))
            for node in ast.walk(tree):
                if isinstance(node, ast.ImportFrom):
                    self.assertNotIn("voice_server", node.module or "")
                if isinstance(node, ast.Import):
                    self.assertFalse(any(name.name.startswith("voice_server") for name in node.names))
            for symbol in ("VoiceQueryTelemetry", "VoiceToolBundle", "select_tool_key", "validate_answer_numbers", "LLM_API_KEY"):
                self.assertNotIn(symbol, path.read_text(encoding="utf-8"))

    def test_protocol_rejects_private_data(self):
        base = dict(version="1.0", id="test", operation="health", payload={})
        self.assertEqual("health", validate(base)[0])
        for change in ({"version": "2.0"}, {"operation": "query"},
                       {"payload": {"telemetry": {}}},
                       {"operation": "configure", "payload": {"settings": {"llm_api_key": "synthetic"}}}):
            with self.assertRaises(ValueError): validate(base | change)

    def test_exported_component_runs_without_private_tree(self):
        source = Path(__file__).resolve().parents[1] / "speech_runtime"
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "speech_runtime"
            shutil.copytree(source, target, ignore=shutil.ignore_patterns("__pycache__"))
            frames = [dict(version="1.0", id=str(index), operation=operation, payload={})
                      for index, operation in enumerate(("health", "query", "close"))]
            result = subprocess.run([sys.executable, "-I", str(target / "worker.py")], cwd=directory,
                input="".join(json.dumps(frame) + "\n" for frame in frames),
                capture_output=True, text=True, encoding="utf-8", timeout=15)
            self.assertEqual(0, result.returncode, result.stderr)
            replies = [json.loads(line) for line in result.stdout.splitlines()]
            self.assertEqual([True, False, True], [reply["ok"] for reply in replies])
            self.assertEqual(["transcribe", "synthesize", "fx"], replies[0]["result"]["capabilities"])

    def test_client_health_and_close(self):
        client = SpeechRuntimeClient()
        try:
            self.assertEqual("1.0", client.call("health")["protocolVersion"])
            process = client._process
        finally:
            client.close()
        self.assertIsNotNone(process.poll())
        with self.assertRaises(RuntimeError): client.call("health")

    def test_timeout_terminates_owned_worker_and_prevents_reuse(self):
        client = SpeechRuntimeClient()
        try:
            client.call("health")
            process = client._process
            with patch.object(client._responses, "get", side_effect=queue.Empty):
                with self.assertRaises(queue.Empty): client.call("health", timeout=0.01)
            self.assertIsNotNone(process.poll())
            with self.assertRaises(RuntimeError): client.call("health")
        finally:
            client.close()

    def test_mismatched_response_is_rejected_and_worker_closed(self):
        client = SpeechRuntimeClient()
        try:
            client.call("health")
            process = client._process
            with patch.object(client._responses, "get", return_value={"version": "1.0", "id": "wrong", "ok": True, "result": {}}):
                with self.assertRaisesRegex(RuntimeError, "Invalid speech worker response"): client.call("health")
            self.assertIsNotNone(process.poll())
        finally:
            client.close()

    def test_synthesis_sends_only_speech_config_and_plain_text(self):
        settings = Settings.from_environment()
        service = SpeechSynthesisService(settings)
        service._client.invoke = AsyncMock(return_value={})
        asyncio.run(service.synthesize("Copy.", "synthetic.wav", "en"))
        calls = service._client.invoke.await_args_list
        self.assertEqual(set(SPEECH_FIELDS), set(calls[0].args[1]["settings"]))
        self.assertFalse(any("llm" in key or "token" in key for key in calls[0].args[1]["settings"] if key != "kokoro_tokenizer"))
        self.assertEqual({"text", "output_path", "language"}, set(calls[1].args[1]))

    def test_child_environment_does_not_inherit_provider_credentials(self):
        client = SpeechRuntimeClient()
        real_popen = subprocess.Popen
        captured = {}
        def start(*args, **kwargs):
            if "env" in kwargs:
                captured.update(kwargs["env"])
            return real_popen(*args, **kwargs)
        with patch.dict(os.environ, {"LLM_API_KEY": "synthetic", "RACE_ENGINEER_SHARED_TOKEN": "synthetic", "PYTHONPATH": "private"}), \
                patch("voice_server.speech_client.subprocess.Popen", side_effect=start):
            try: client.call("health")
            finally: client.close()
        self.assertNotIn("LLM_API_KEY", captured)
        self.assertNotIn("RACE_ENGINEER_SHARED_TOKEN", captured)
        self.assertNotIn("PYTHONPATH", captured)
