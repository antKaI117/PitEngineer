import importlib.util
import json
from pathlib import Path
import shutil
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("compliance_bundle", REPO / "packaging" / "Prepare-ComplianceBundle.py")
bundle = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bundle)


class ComplianceBundleTests(unittest.TestCase):
    def test_current_speech_boundary_is_exportable(self):
        bundle.audit_component(REPO / "voice-server" / "speech_runtime")

    def test_paths_cannot_escape_or_follow_links(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary) / "root"
            root.mkdir()
            (Path(temporary) / "outside").write_text("synthetic", encoding="utf-8")
            with self.assertRaises(ValueError): bundle.checked_file(root, "../outside")

    def test_private_import_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            for name in bundle.SPEECH_FILES: (root / name).write_text("", encoding="utf-8")
            (root / "worker.py").write_text("from voice_server import safety", encoding="utf-8")
            with self.assertRaises(ValueError): bundle.audit_component(root)

    def test_review_kit_preserves_licences_but_no_private_source(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            payload = root / "payload"
            metadata = payload / "voice-runtime/python/Lib/site-packages/example-1.dist-info"
            metadata.mkdir(parents=True)
            (metadata / "METADATA").write_text("Name: example\nVersion: 1.0\nLicense: MIT\n", encoding="utf-8")
            (metadata / "LICENSE").write_text("synthetic test licence", encoding="utf-8")
            package_notice = metadata.parent / "example" / "ThirdPartyNotices.txt"
            package_notice.parent.mkdir()
            package_notice.write_text("synthetic package notice", encoding="utf-8")
            (metadata / "RECORD").write_text("example/ThirdPartyNotices.txt,,\n../../../../../../outside-LICENSE,,\n", encoding="utf-8")
            (payload / "voice_server").mkdir()
            (payload / "voice_server/private.py").write_text("do not export", encoding="utf-8")
            sources = root / "sources"
            sources.mkdir()
            (sources / "sources-index.json").write_text('{"records":[]}', encoding="utf-8")
            output = root / "kit"
            result = bundle.prepare(REPO, payload, sources, output)
            self.assertEqual("NOT_CLEARED_FOR_PUBLIC_DISTRIBUTION", result["status"])
            self.assertIn("Full GPLv3 COPYING is missing", result["blockers"])
            self.assertEqual("synthetic test licence", (output / "licences" / metadata.relative_to(payload) / "LICENSE").read_text())
            self.assertEqual("synthetic package notice", (output / "licences" / package_notice.relative_to(payload)).read_text())
            self.assertFalse(any(path.name == "private.py" for path in output.rglob("*")))
            source_map = (output / "NATIVE_SOURCE_MAP.md").read_text(encoding="utf-8")
            self.assertIn("146599e29be31bf17d99f0bcb7dbb2f92aef3d95", source_map)
            self.assertIn("4870adfa25b1a32b4361592f1be8a40337c58d6c", source_map)
            self.assertIn("remain missing", source_map)
            hashes = json.loads((output / "SHA256SUMS.json").read_text())
            self.assertEqual(bundle.digest(output / "speech-source/speech_runtime/worker.py"), hashes["speech-source/speech_runtime/worker.py"])
            with self.assertRaises(ValueError): bundle.prepare(REPO, payload, sources, output)

    def test_source_hash_mismatch_is_rejected(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            payload, sources = root / "payload", root / "sources"
            payload.mkdir()
            sources.mkdir()
            (sources / "wrong.tar.gz").write_bytes(b"synthetic")
            (sources / "sources-index.json").write_text(json.dumps({"records": [dict(
                downloaded=True, file="wrong.tar.gz", name="example", sha256="0" * 64)]}), encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Source hash mismatch"):
                bundle.prepare(REPO, payload, sources, root / "kit")
