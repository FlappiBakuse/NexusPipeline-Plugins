import json
import os
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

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
        owned = fast.payload_ownership(payload)
        compiled = [(name, {}, {"manifest.json": fast.encode({"id": name}), **members}, {"seconds": 0})
                    for name in self.declared]
        fast.publish_payload(payload, compiled, owned, self.identity)

    def test_stable_build_add_remove_repeat_and_change_contract(self):
        context = self.context
        context.sdk.write_bytes(b"SDK")
        fingerprint = context.host / "contracts/fingerprint.json"
        payload = context.payload
        definition = dict(kind="specialized", frontend=False)
        lock = json.loads((ROOT / "contracts/sdk-source-lock.json").read_bytes())
        read = fast.read

        def mock_read(path):
            return lock if path == ROOT / "contracts/sdk-source-lock.json" else read(path)

        def compile_plugin(item, _, identity, frontend, previous):
            name = item[0]
            files = {"manifest.json": fast.encode(identity), "nested/entry.js": name.encode()}
            return name, {}, files, {"seconds": 0}

        declared = {}
        with (patch.object(fast, "declarations", return_value=declared),
              patch.object(fast, "frontends", return_value=({}, 0, 0)),
              patch.object(fast, "stage_plugin", side_effect=compile_plugin),
              patch.object(fast, "read", side_effect=mock_read)):
            for change, names in (("initial", {"retire", "stay"}), ("add", {"retire", "stay", "new"}),
                                  ("remove", {"stay", "new"}), ("repeat", {"stay", "new"}),
                                  ("fingerprint", {"stay", "new"})):
                with self.subTest(change=change):
                    declared.clear()
                    declared.update(dict.fromkeys(names, definition))
                    if change == "fingerprint":
                        self.identity["contractFingerprint"] = "b" * 64
                        lock.update(self.identity)
                        fingerprint.write_bytes(fast.encode(self.identity))
                    fast.build(context)
                    index = read(payload / "index.json")
                    state = read(context.output / "state.json")
                    report = read(context.output / "summary.json")
                    self.assertEqual(self.identity, {key: index[key] for key in self.identity})
                    self.assertEqual(names, set(fast.payload_ownership(payload)))
                    self.assertEqual(names, set(state["plugins"]))
                    self.assertEqual(names, set(report["plugins"]))
                    self.assertEqual("PASS", report["status"])
                    expected = {"index.json"} | {name + "/" + member for name in names
                                                  for member in ("manifest.json", "nested/entry.js")}
                    self.assertEqual(expected, {p.relative_to(payload).as_posix() for p in payload.rglob("*") if p.is_file()})
                    for row in index["extensions"]:
                        for member in row["members"]:
                            data = (payload / row["extensionId"] / member["path"]).read_bytes()
                            self.assertEqual((len(data), fast.sha(data)), (member["sizeBytes"], member["sha256"]))
                    if change in {"remove", "repeat", "fingerprint"}:
                        self.assertFalse((payload / "retire").exists())

    def test_retirement_preserves_unknown_files_and_the_old_index(self):
        self.publish({"nested/entry.js": b"old"})
        root = self.context.payload
        index = (root / "index.json").read_bytes()
        name = next(iter(self.declared))
        extra = root / name / "nested/user.txt"
        extra.write_bytes(b"user")
        del self.declared[name]
        with self.assertRaisesRegex(ValueError, "unowned path"):
            self.publish({"new.js": b"new"})
        self.assertEqual(b"user", extra.read_bytes())
        self.assertEqual(index, (root / "index.json").read_bytes())

    def test_failed_index_publish_restores_the_previous_payload(self):
        self.publish({"nested/entry.js": b"old"})
        root = self.context.payload
        before = {path.relative_to(root): path.read_bytes() for path in root.rglob("*") if path.is_file()}
        prior = next(iter(self.declared))
        del self.declared[prior]
        self.declared["new"] = {}
        with patch.object(fast, "publish", side_effect=OSError("index unavailable")):
            with self.assertRaisesRegex(OSError, "index unavailable"):
                self.publish({"nested/entry.js": b"new", "added.js": b"new"})
        self.assertEqual(before, {path.relative_to(root): path.read_bytes() for path in root.rglob("*") if path.is_file()})
        self.assertFalse((root / "new").exists())
        self.publish({"nested/entry.js": b"new", "added.js": b"new"})
        self.assertEqual(set(self.declared), set(fast.payload_ownership(root)))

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
