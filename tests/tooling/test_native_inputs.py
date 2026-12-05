"""Pinned native producer behavior with controlled official metadata and archive bytes."""
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tooling"))
import native_inputs
from maa_runtime_package import REQUIRED, runtime_members


class NativeInputTests(unittest.TestCase):
    def test_production_requires_official_metadata_even_with_identical_archive(self):
        root, output, _, asset = self.prepare(["bin/" + name for name in sorted(REQUIRED)])
        plugin = root / "plugins/managed/maa-framework"
        pin_path = plugin / "runtime.release.json"
        pin = json.loads(pin_path.read_bytes())
        pin["repository"] = "MaaXYZ/MaaFramework"
        pin_path.write_text(json.dumps(pin), encoding="utf-8")
        asset["browser_download_url"] = asset["browser_download_url"].replace("fixture/maa", pin["repository"])
        manifest = {"extensionId": "maa-framework",
                    "managed": {"nativeLibraries": ["runtime/win-x64/" + name for name in sorted(REQUIRED)]}}
        (plugin / "extension.json").write_text(json.dumps(manifest), encoding="utf-8")
        receipt = self.invoke(root, output, asset)
        qualified, _ = runtime_members(manifest, pin_path, receipt, production=True)
        saved = json.loads(receipt.read_bytes())
        saved["assetMetadataOrigin"] = "pinned-offline-archive"
        receipt.write_text(json.dumps(saved), encoding="utf-8")
        self.assertEqual(qualified, runtime_members(manifest, pin_path, receipt, production=False)[0])
        with self.assertRaisesRegex(ValueError, "GitHub release asset metadata"):
            runtime_members(manifest, pin_path, receipt, production=True)

    def prepare(self, members):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        root = Path(temporary.name)
        plugin = root / "plugins/managed/maa-framework"
        plugin.mkdir(parents=True)
        output = root / "output"
        output.mkdir()
        archive = output / "runtime.zip"
        with zipfile.ZipFile(archive, "w") as package:
            for name in members:
                package.writestr(name, b"controlled native input")
        digest = hashlib.sha256(archive.read_bytes()).hexdigest()
        pin = dict(repository="fixture/maa", assetId=7, releaseId=3, tag="v1", assetName=archive.name,
                   assetSha256=digest, sourceCommit="a" * 40)
        (plugin / "runtime.release.json").write_text(json.dumps(pin), encoding="utf-8")
        (plugin / "extension.json").write_text(json.dumps({"managed": {"nativeLibraries": ["runtime/win-x64/MaaFramework.dll"]}}), encoding="utf-8")
        asset = dict(id=7, name=archive.name, size=archive.stat().st_size, digest="sha256:" + digest,
                     browser_download_url="https://github.com/fixture/maa/releases/download/v1/runtime.zip")
        return root, output, archive, asset

    def invoke(self, root, output, asset):
        with patch.object(native_inputs.urllib.request, "urlopen", return_value=io.BytesIO(json.dumps(asset).encode())):
            return native_inputs.maa_runtime(root, output, offline_archive=None, release=False)

    def test_accepts_fixed_archive_and_preserves_receipt(self):
        root, output, _, asset = self.prepare(["bin/MaaFramework.dll"])
        receipt = json.loads(self.invoke(root, output, asset).read_bytes())
        self.assertEqual("VERIFIED_BINARY_INPUT_ONLY", receipt["status"])
        self.assertEqual("a" * 40, receipt["sourceCommit"])
        self.assertEqual(["bin/MaaFramework.dll"], [item["path"] for item in receipt["files"]])
        self.assertEqual(b"controlled native input", (output / "runtime/bin/MaaFramework.dll").read_bytes())

    def test_rejects_changed_archive(self):
        root, output, archive, asset = self.prepare(["bin/MaaFramework.dll"])
        archive.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "digest or size"):
            self.invoke(root, output, asset)

    def test_extracts_bytes_from_the_verified_archive(self):
        root, output, archive, asset = self.prepare(["bin/MaaFramework.dll"])
        reader = zipfile.ZipFile
        def replace_then_open(source, *args, **kwargs):
            with reader(archive, "w") as replacement:
                replacement.writestr("bin/MaaFramework.dll", b"replacement")
            return reader(source, *args, **kwargs)
        with patch.object(native_inputs.zipfile, "ZipFile", side_effect=replace_then_open):
            receipt = json.loads(self.invoke(root, output, asset).read_bytes())
        self.assertEqual(hashlib.sha256(b"controlled native input").hexdigest(), receipt["files"][0]["sha256"])

    def test_failed_download_can_be_retried_without_a_partial_cache_entry(self):
        root, output, archive, asset = self.prepare(["bin/MaaFramework.dll"])
        pinned = archive.read_bytes()
        archive.unlink()
        metadata = json.dumps(asset).encode()
        with patch.object(native_inputs.urllib.request, "urlopen", side_effect=[io.BytesIO(metadata), io.BytesIO(b"partial")]):
            with self.assertRaisesRegex(ValueError, "digest or size"):
                native_inputs.maa_runtime(root, output, offline_archive=None, release=False)
        self.assertFalse(archive.exists())
        with patch.object(native_inputs.urllib.request, "urlopen", side_effect=[io.BytesIO(metadata), io.BytesIO(pinned)]):
            receipt = native_inputs.maa_runtime(root, output, offline_archive=None, release=False)
        self.assertEqual(pinned, archive.read_bytes())
        self.assertEqual("VERIFIED_BINARY_INPUT_ONLY", json.loads(receipt.read_bytes())["status"])

    def test_reuses_verified_library_and_repairs_changed_or_missing_bytes(self):
        root, output, _, asset = self.prepare(["bin/MaaFramework.dll"])
        receipt = self.invoke(root, output, asset)
        target = output / "runtime/bin/MaaFramework.dll"
        for path in (receipt, target):
            os.utime(path, (1000000000, 1000000000))
        prior = [p.stat().st_mtime_ns for p in (receipt, target)]
        self.invoke(root, output, asset)
        self.assertEqual(prior, [p.stat().st_mtime_ns for p in (receipt, target)])
        original = target.read_bytes()
        target.write_bytes(original[::-1])
        self.invoke(root, output, asset)
        self.assertEqual(original, target.read_bytes())
        target.unlink()
        self.invoke(root, output, asset)
        self.assertEqual(original, target.read_bytes())

    def test_rejects_missing_library(self):
        root, output, _, asset = self.prepare(["bin/other.dll"])
        with self.assertRaisesRegex(ValueError, "Missing or duplicate"):
            self.invoke(root, output, asset)

    def test_rejects_duplicate_library(self):
        root, output, _, asset = self.prepare(["bin/MaaFramework.dll", "bin/MaaFramework.dll"])
        with self.assertRaisesRegex(ValueError, "Missing or duplicate"):
            self.invoke(root, output, asset)

    def test_rejects_unbound_official_metadata(self):
        root, output, _, asset = self.prepare(["bin/MaaFramework.dll"])
        asset["id"] = 8
        with self.assertRaisesRegex(ValueError, "fixed release pin"):
            self.invoke(root, output, asset)

    def test_explicit_offline_archive_skips_the_network_and_checks_the_pin(self):
        root, output, archive, _ = self.prepare(["bin/MaaFramework.dll"])
        with patch.object(native_inputs.urllib.request, "urlopen", side_effect=AssertionError("network accessed")):
            report = json.loads(native_inputs.maa_runtime(root, output, offline_archive=archive, release=False).read_bytes())
            self.assertEqual("pinned-offline-archive", report["assetMetadataOrigin"])
            archive.write_bytes(b"changed")
            with self.assertRaisesRegex(ValueError, "digest or size"):
                native_inputs.maa_runtime(root, output, offline_archive=archive, release=False)


if __name__ == "__main__":
    unittest.main()
