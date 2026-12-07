import json
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "tooling"))
import fast_build_plugins as fast


class FastPluginPayloadTests(unittest.TestCase):
    def setUp(self):
        scope = tempfile.TemporaryDirectory(dir=os.environ["NEXUS_TEST_ROOT"])
        self.addCleanup(scope.cleanup)
        root = Path(scope.name)
        host = root / "host"
        (host / "contracts").mkdir(parents=True)
        lock = json.loads((ROOT / "contracts/sdk-source-lock.json").read_bytes())
        self.identity = {key: lock[key] for key in ("sdkVersion", "contractFingerprint")}
        (host / "contracts/fingerprint.json").write_text(json.dumps(self.identity), encoding="utf-8")
        self.declared = fast.declarations(ROOT)
        self.context = SimpleNamespace(host=host, sdk=root / "missing-sdk.dll", output=root / "build",
                                       payload=root / "payload", jobs=2)

    def publish(self, members):
        payload = self.context.payload
        owned = fast.payload_ownership(payload, self.declared, self.identity)
        compiled = [(name, {}, {"manifest.json": fast.encode({"id": name}), **members}, {"seconds": 0})
                    for name in self.declared]
        fast.publish_payload(payload, compiled, {}, owned, self.identity)

    def assert_refuses_unowned(self, user_file):
        user_file.parent.mkdir(parents=True, exist_ok=True)
        user_file.write_bytes(b"user bytes")
        with self.assertRaisesRegex(ValueError, "ownership|unowned"):
            fast.build(self.context)
        self.assertFalse(self.context.output.exists())
        self.assertEqual(b"user bytes", user_file.read_bytes())

    def test_initial_nonempty_payload_is_rejected_before_workers(self):
        self.assert_refuses_unowned(self.context.payload / "game-checkin/user.txt")

    def test_existing_index_rejects_unregistered_members_and_directories(self):
        self.publish({"generated.dll": b"compiled"})
        root = self.context.payload
        inventory = (root / "index.json").read_bytes()
        for name in ("game-checkin/user.txt", "unowned/user.txt"):
            with self.subTest(name=name):
                user_file = root / name
                self.assert_refuses_unowned(user_file)
                self.assertEqual(inventory, (root / "index.json").read_bytes())
                user_file.unlink()
                if name.startswith("unowned/"):
                    user_file.parent.rmdir()

    def test_incremental_build_only_removes_members_owned_by_previous_index(self):
        self.publish({"discarded.dll": b"old", "retained.dll": b"old"})
        self.publish({"retained.dll": b"new"})
        plugin = self.context.payload / "game-checkin"
        self.assertFalse((plugin / "discarded.dll").exists())
        self.assertEqual(b"new", (plugin / "retained.dll").read_bytes())

    def test_incremental_build_keeps_index_and_members_single_linked(self):
        members = {"generated.dll": b"compiled"}
        self.publish(members)
        payload = self.context.payload
        old_snapshot = payload.parent / "candidate"
        old_snapshot.mkdir()
        paths = [payload / "index.json", payload / "game-checkin/generated.dll"]
        for path in paths:
            os.link(path, old_snapshot / path.name)

        self.publish(members)

        for path in paths:
            self.assertEqual(1, path.stat().st_nlink)
            self.assertEqual(path.read_bytes(), (old_snapshot / path.name).read_bytes())

    def test_modified_owned_path_is_preserved_when_the_build_would_remove_it(self):
        self.publish({"generated.dll": b"compiled"})
        root = self.context.payload
        index = (root / "index.json").read_bytes()
        replaced = root / "game-checkin/generated.dll"
        replaced.write_bytes(b"userfile")

        with self.assertRaisesRegex(ValueError, "ownership bytes changed"):
            self.publish({"new.dll": b"other"})

        self.assertEqual(b"userfile", replaced.read_bytes())
        self.assertEqual(b"compiled", (root / "custom-wallpaper/generated.dll").read_bytes())
        self.assertEqual(index, (root / "index.json").read_bytes())
