import os
import subprocess
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tooling"))
from build_plugins_batch import batch, execute_nodes
from artifact_lock import artifact_lock
from package_extension import archive, package_slot
from source_snapshot import encode, sha


class PluginBatchTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(dir=os.environ["NEXUS_TEST_ROOT"])
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name).resolve()

    def test_projects_and_freezes_once(self):
        source, projection = self.root / "source", self.root / "projection"
        source.mkdir()
        projection.mkdir()
        sdk = self.root / "sdk.json"
        with (patch("build_plugins_batch.import_sdk", return_value={"sdk": 1}) as imported,
              patch("build_plugins_batch.snapshot", return_value={"exportRoot": str(projection)}) as frozen,
              patch("build_plugins_batch.verified_sdk", return_value=(b"sdk", {"hostSource": {}}, {}, None)),
              patch("build_plugins_batch.declarations", return_value={})):
            self.assertEqual("PASS", batch(source, self.root / "slot", sdk, [], jobs=2, git_commit=None, maa_archive=None, release=False)["status"])
        imported.assert_called_once_with(source, sdk, project=False)
        frozen.assert_called_once_with(source, self.root / "slot/consumer", None, sdk_lock={"sdk": 1})

    def package(self, slot, name):
        member = "adapter/main.js" if name == "specialized" else "extension.dll"
        members = {"manifest.json": b"{}", member: name.encode()}
        rows = [{"path": path, "sizeBytes": len(data), "sha256": sha(data)} for path, data in sorted(members.items())]
        return package_slot(slot, {"artifactName": name.title(), "packageVersion": "0.5.0"}, members, rows)

    def test_zip_reuse_and_corruption(self):
        artifact, reused = self.package(self.root, "managed")
        self.assertFalse(reused)
        with patch("package_extension.archive", side_effect=AssertionError("ZIP was compressed again")):
            self.assertEqual((artifact, True), self.package(self.root, "managed"))
        Path(artifact["path"]).write_bytes(b"bad")
        with self.assertRaisesRegex(ValueError, "Cached ZIP changed"):
            self.package(self.root, "managed")

    def test_zip_index_cannot_select_another_valid_zip(self):
        self.package(self.root, "managed")
        data = archive({"manifest.json": b"{}", "extension.dll": b"invalid"})
        checksum = sha(data)
        (self.root / ("Managed-0.5.0-" + checksum[:12] + ".zip")).write_bytes(data)
        proof = next((self.root / "member-cache").glob("*.json"))
        proof.write_bytes(encode(dict(version=1, sha256=checksum, sizeBytes=len(data))))
        with self.assertRaisesRegex(ValueError, "Cached ZIP member bytes differ"):
            self.package(self.root, "managed")

    def test_batch_lock_is_released_after_process_exit(self):
        slot = self.root / "slot"
        source = self.root / "source"
        source.mkdir()
        code = ("import os, sys; from pathlib import Path; sys.path.insert(0, sys.argv[1]); "
                "from artifact_lock import artifact_lock\n"
                "with artifact_lock(Path(sys.argv[2])): os._exit(0)")
        subprocess.run([sys.executable, "-B", "-c", code, str(Path(__file__).resolve().parents[2] / "tooling"),
                        str(slot)], check=True)
        with patch("build_plugins_batch.build_batch", return_value="started"):
            with artifact_lock(slot), self.assertRaisesRegex(ValueError, "Another producer"):
                batch(source, slot, self.root / "sdk", [], jobs=2, git_commit=None, maa_archive=None, release=False)
            self.assertEqual("started", batch(source, slot, self.root / "sdk", [], jobs=2, git_commit=None, maa_archive=None, release=False))

    def test_parallel_determinism(self):
        def compile_all(jobs):
            records = {}
            output = self.root / str(jobs)
            output.mkdir()
            nodes = {name: ((), lambda _, name=name: self.package(output / name, name)[0])
                     for name in ("managed", "specialized")}
            execute_nodes(nodes, jobs, output, records)
            self.assertTrue(all(row["status"] == "BUILT" for row in records.values()), records)
            return {name: Path(row["result"]["path"]).read_bytes() for name, row in records.items()}
        self.assertEqual(compile_all(1), compile_all(2))
