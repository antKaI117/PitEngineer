import ast
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


class EmbeddingBoundaryTests(unittest.TestCase):
    def test_generic_worker_has_no_private_intent_knowledge(self):
        path = Path(__file__).resolve().parents[1] / "embedding_runtime" / "worker.py"
        source = path.read_text(encoding="utf-8")
        for forbidden in ("voice_server", "intent_examples", "SemanticIntentService", "ClassFieldQuery", "CarAhead", "LLM_API_KEY"):
            self.assertNotIn(forbidden, source)
        ast.parse(source)

    def test_standalone_worker_rejects_intent_and_telemetry_requests(self):
        source = Path(__file__).resolve().parents[1] / "embedding_runtime" / "worker.py"
        with tempfile.TemporaryDirectory() as directory:
            target = Path(directory) / "worker.py"
            shutil.copyfile(source, target)
            frames = [dict(version="1.0", id=str(index), operation=operation, payload=payload)
                      for index, (operation, payload) in enumerate((
                          ("classify", {"question": "synthetic", "telemetry": {}}),
                          ("embed", {"texts": [], "intent": "synthetic"}), ("close", {})))]
            response = subprocess.run([sys.executable, "-I", str(target)], cwd=directory,
                input="".join(json.dumps(frame) + "\n" for frame in frames), capture_output=True,
                text=True, encoding="utf-8", timeout=10)
            self.assertEqual(0, response.returncode, response.stderr)
            self.assertEqual([False, False, True], [json.loads(line)["ok"] for line in response.stdout.splitlines()])

    def test_game_pc_packaging_does_not_copy_private_python(self):
        script = (Path(__file__).resolve().parents[2] / "packaging" / "Build-OfflinePackage.ps1").read_text(encoding="utf-8")
        self.assertNotIn("Copy-Tree (Join-Path $repo 'voice-server\\voice_server')", script)
        self.assertNotIn("foreach ($name in 'app.py','packaged_runtime.py'", script)
        self.assertIn("Export-SpeechRuntime.ps1", script)
        self.assertIn("voice-server\\embedding_runtime", script)
        self.assertIn("intent_examples.json", script)  # explicit forbidden-file gate
