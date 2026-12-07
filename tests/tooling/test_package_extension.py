import json
import os
from pathlib import Path
import sys
import tempfile
import unittest
from zipfile import ZipFile
from io import BytesIO

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tooling"))
from package_extension import archive
from package_inputs import fixture_members, inputs
from source_snapshot import sha


class DebugFixturePackageTests(unittest.TestCase):
    def test_optional_fixture_tree_is_contained_in_zip_membership(self):
        base = Path(os.environ["NEXUS_TEST_ROOT"])
        with tempfile.TemporaryDirectory(dir=base) as temporary:
            plugin = Path(temporary)
            self.assertEqual({}, fixture_members(plugin, kind="data-specialized"))
            self.assertEqual({}, fixture_members(ROOT / "plugins/managed/emulator-support", kind="managed-code"))
            for extension in ("game-checkin", "game-activities"):
                with self.subTest(extension=extension):
                    source = ROOT / "plugins/managed" / extension
                    paths = fixture_members(source, kind="managed-code")
                    declared = set()
                    for mode in ("light", "heavy"):
                        name = f"debug-fixtures/{mode}.json"
                        envelope = json.loads(paths[name].read_bytes())
                        self.assertEqual(extension, envelope["extensionId"])
                        declared.add(name)
                        declared.update("debug-fixtures/" + row["file"] for row in envelope["images"])
                    self.assertEqual(declared, paths.keys())
                    members = {key: path.read_bytes() for key, path in paths.items()}
                    members["manifest.json"] = json.dumps({"extensionId": extension}).encode()
                    with ZipFile(BytesIO(archive(members))) as payload:
                        self.assertEqual(set(members), set(payload.namelist()))
                        self.assertEqual(members, {name: payload.read(name) for name in payload.namelist()})

    def test_incomplete_fixture_tree_is_rejected(self):
        base = Path(os.environ["NEXUS_TEST_ROOT"])
        with tempfile.TemporaryDirectory(dir=base) as temporary:
            plugin = Path(temporary)
            (plugin / "debug-fixtures").mkdir()
            (plugin / "debug-fixtures/light.json").write_bytes(b"{}")
            with self.assertRaisesRegex(ValueError, "light and heavy"):
                fixture_members(plugin, kind="managed-code")

    def test_data_specialized_package_rejects_debug_fixture_members(self):
        with tempfile.TemporaryDirectory(dir=os.environ["NEXUS_TEST_ROOT"]) as temporary:
            root = Path(temporary)
            export = root / "source"
            source_rows = []

            def write(path, data):
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(data)
                row = dict(path=str(path), sha256=sha(data))
                if path.is_relative_to(export):
                    source_rows.append(dict(row, path=path.relative_to(export).as_posix()))
                return row

            sdk_raw = b"local SDK receipt"
            fingerprint = "a" * 64
            manifest = dict(extensionId="demo", kind="data-specialized", packageVersion="0.5.0",
                            minHostVersion="0.18.0", sdkVersion="0.1.0", contractFingerprint=fingerprint,
                            specialized=dict(adapterEntry="adapter/main.js"))
            plugin = export / "plugins/specialized/demo"
            for mode in ("light", "heavy"):
                write(plugin / "debug-fixtures" / (mode + ".json"), b"{}")
            write(export / "tooling/build-policy.json", b'{"bundledExtensions":[]}')
            snapshot = write(root / "snapshot.json", json.dumps(dict(files=source_rows)).encode())
            entry = write(root / "manifest.json", json.dumps(manifest).encode())
            adapter = write(root / "adapter.js", b"const value = 1;")
            build = root / "build.json"
            write(build, json.dumps(dict(status="PASS", sdkReceiptSha256=sha(sdk_raw),
                contractFingerprint=fingerprint, manifest=entry, script=adapter, source=dict(
                    exportRoot=str(export), sourceManifestPath=snapshot["path"], sourceSnapshotHash=snapshot["sha256"]))).encode())
            with self.assertRaisesRegex(ValueError, "Debug fixtures require a managed plugin"):
                inputs(root, build, None, None, None,
                       sdk_input=(sdk_raw, dict(contractFingerprint=fingerprint, hostSource={}), None, None),
                       production=False)
