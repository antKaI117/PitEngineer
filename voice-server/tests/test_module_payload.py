import importlib.util
from pathlib import Path
import shutil
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("module_payload", REPO / "packaging/Check-ModulePayload.py")
module = importlib.util.module_from_spec(spec)
spec.loader.exec_module(module)


class ModulePayloadTests(unittest.TestCase):
    def exported(self, root):
        for folder, names in (("speech_runtime", module.SPEECH), ("embedding_runtime", module.EMBEDDING)):
            target = root / folder
            target.mkdir()
            for name in names:
                shutil.copyfile(REPO / "voice-server" / folder / name, target / name)

    def test_current_allowlisted_workers_pass(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.exported(root)
            self.assertGreater(module.check(root), 0)

    def test_private_tree_and_extra_worker_are_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.exported(root)
            (root / "voice_server").mkdir()
            with self.assertRaisesRegex(ValueError, "Private coordinator"):
                module.check(root)
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.exported(root)
            (root / "speech_runtime" / "routing.py").write_text("", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Unexpected or missing"):
                module.check(root)

    def test_private_import_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            self.exported(root)
            (root / "speech_runtime" / "worker.py").write_text("import voice_server", encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Private import"):
                module.check(root)
