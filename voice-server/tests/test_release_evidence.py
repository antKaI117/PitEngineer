import hashlib
import importlib.util
import io
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

REPO = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("release_evidence", REPO / "packaging/Audit-ReleaseEvidence.py")
audit = importlib.util.module_from_spec(spec)
spec.loader.exec_module(audit)


class ReleaseEvidenceTests(unittest.TestCase):
    def test_managed_projects_do_not_link_speech_gpl_libraries(self):
        import re
        for project in ("RaceEngineer.App", "RaceEngineer.Application", "RaceEngineer.Core"):
            directory = REPO / "src" / project
            for path in directory.glob("*.cs"):
                source = path.read_text(encoding="utf-8")
                imports = re.findall(r'(?:DllImport|LibraryImport|NativeLibrary\.Load)\s*\(\s*"([^"\n]+)"', source)
                self.assertFalse(any(re.search(r"piper|espeak|ffmpeg|avcodec|avfilter", name, re.I) for name in imports), path.name)
            source = (directory / (project + ".csproj")).read_text(encoding="utf-8")
            self.assertFalse(re.search(r"(?:PackageReference|NativeReference)[^>]*(?:piper|espeak|ffmpeg)", source, re.I))

    def test_only_official_https_hosts_are_used(self):
        for url in ("http://pypi.org/example", "https://untrusted.invalid/model"):
            with self.assertRaises(ValueError): audit.fetch(url)

    def test_lfs_and_git_blob_identity(self):
        with tempfile.TemporaryDirectory() as temporary:
            path = Path(temporary) / "model"
            content = b"synthetic model"
            path.write_bytes(content)
            self.assertTrue(audit.model_file_identity(path, {"lfs": {"sha256": hashlib.sha256(content).hexdigest()}})["matchesUpstream"])
            self.assertFalse(audit.model_file_identity(path, {"lfs": {"sha256": "0" * 64}})["matchesUpstream"])
            blob = hashlib.sha1(f"blob {len(content)}\0".encode() + content).hexdigest()
            self.assertTrue(audit.model_file_identity(path, {"blobId": blob})["matchesUpstream"])
            self.assertIsNone(audit.model_file_identity(path, {})["matchesUpstream"])

    def test_model_notices_are_scoped_and_never_clear_a_release(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            model = root / "models"
            model.mkdir()
            (model / "voice.onnx").write_bytes(b"synthetic")
            revision = "a" * 40
            info = dict(sha=revision, cardData=dict(license="mit"), siblings=[
                dict(rfilename="en/selected/voice.onnx", lfs=dict(sha256=hashlib.sha256(b"synthetic").hexdigest())),
                dict(rfilename="en/selected/MODEL_CARD"), dict(rfilename="en/unrelated/MODEL_CARD"), dict(rfilename="README.md")])
            calls = []
            def fake_fetch(url, limit):
                calls.append(url)
                return json.dumps(info).encode() if "/api/models/" in url else b"synthetic notice"
            with patch.object(audit, "fetch", side_effect=fake_fetch):
                result = audit.audit_model("example/voices", revision, model, root / "output", {"voice.onnx": "en/selected/voice.onnx"})
            self.assertFalse(any("unrelated" in url for url in calls))
            self.assertEqual("declaration-and-identity-evidence-only", result["status"])
            self.assertTrue(result["files"][0]["matchesUpstream"])

    def test_wheel_comparison_checks_hash_and_does_not_claim_source_completeness(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            binary = root / "voice-runtime/python/Lib/site-packages/piper/example.pyd"
            binary.parent.mkdir(parents=True)
            binary.write_bytes(b"synthetic")
            buffer = io.BytesIO()
            with zipfile.ZipFile(buffer, "w") as archive: archive.writestr("piper/example.pyd", b"synthetic")
            content = buffer.getvalue()
            metadata = dict(urls=[dict(filename="example-win_amd64.whl", url="https://files.pythonhosted.org/example",
                                       digests=dict(sha256=hashlib.sha256(content).hexdigest()))])
            with patch.object(audit, "fetch", side_effect=[json.dumps(metadata).encode(), content]):
                result = audit.audit_wheel("piper-tts", "1.3.0", root, root)
            self.assertTrue(result["allComparedFilesMatch"])
            self.assertIn("not-cleared", result["status"])
            metadata["urls"][0]["digests"]["sha256"] = "0" * 64
            with patch.object(audit, "fetch", side_effect=[json.dumps(metadata).encode(), content]):
                with self.assertRaisesRegex(ValueError, "digest mismatch"):
                    audit.audit_wheel("piper-tts", "1.3.0", root, root)
