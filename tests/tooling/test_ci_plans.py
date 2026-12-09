"""Select Plugins CI inputs through its actual production policy."""
from unittest.mock import patch
import json
import subprocess

from ci_fixture import GitFixture, PLUGINS, production_tools


class PluginCiPlanTests(GitFixture):
    def test_rejects_host_role(self):
        with production_tools(PLUGINS) as owner, self.assertRaisesRegex(ValueError, "only the plugins"):
                owner.ci_plan.make_plan(self.repo, "host", None, None, None, local=True, partner_root=None)

    def test_dispatches_declared_packages_to_the_batch_owner(self):
        output = self.scope / "assembly"
        (output / "sdk").mkdir(parents=True)
        sdk_receipt = self.scope / "sdk-receipt.json"
        (output / "sdk/sdk-consumers-current.json").write_text(json.dumps({"receipt": str(sdk_receipt)}), encoding="utf-8")
        events = []
        packages = [{"extensionId": name, "receipt": name + "-receipt"} for name in ("native-plugin", "plain-plugin")]
        result = {}
        archive = self.scope / "maa.zip"

        def python(label, root, script, *arguments):
            events.append((label, root, script, arguments))
            if label == "plugin-batch":
                directory = output / "plugin-batch"
                directory.mkdir()
                (directory / "batch-current.json").write_text(json.dumps(
                    {"format": "nexus.plugins.batch", "version": 1, "status": "PASS",
                     "receipt": "batch-receipt", "packages": packages}), encoding="utf-8")

        with production_tools(PLUGINS) as owner:
            owner.ci_build.package_plugins(python, None, self.repo, self.repo, self.scope / "build", output,
                                          ["native-plugin", "plain-plugin"], result,
                                          git_commit="a" * 40, jobs=2, maa_archive=archive, release=True)
        self.assertEqual(["sdk-packages", "plugin-batch"], [event[0] for event in events])
        self.assertEqual(("plugin-batch", self.repo, "tooling/build_plugins_batch.py", (
            "--sdk-receipt", sdk_receipt,
            "--output", output / "plugin-batch", "--jobs", 2, "--git-commit", "a" * 40, "--maa-archive", archive,
            "--release", "--extension", "native-plugin", "--extension", "plain-plugin")), events[-1])
        self.assertEqual(dict(packages=packages, sdkReceipt=str(sdk_receipt), pluginBatch="batch-receipt"), result)

    def declarations(self):
        for name, kind, frontend in (("custom-wallpaper", "managed", True), ("game-checkin", "managed", True),
                                     ("emulator-support", "managed", False), ("maa-framework", "managed", True),
                                     ("maaend", "specialized", False), ("maas", "specialized", False)):
            self.write(f"plugins/{kind}/{name}/extension.json", json.dumps({
                "extensionId": name, "frontend": {} if frontend else None,
                "specialized": {} if name in {"maa-framework", "maaend", "maas"} else None}).encode())


    def test_selects_plugins(self):
        self.declarations()
        for root in (PLUGINS,):
            with self.subTest(repository=root.name), production_tools(root) as owner:
                scope = lambda path: owner.ci_plan.plugin_scope(self.repo, [path])["extensions"]
                self.assertEqual([], scope("docs/a.md"))
                self.assertEqual(["maaend"], scope("plugins/specialized/maaend/README.md"))
                self.assertEqual(["custom-wallpaper"], scope("plugins/managed/custom-wallpaper/src/Main.cs"))
                self.assertEqual(["custom-wallpaper", "game-checkin", "maa-framework"],
                                 scope("plugins/managed/frontend-ui/src/a.ts"))
                self.assertEqual(["maa-framework", "maaend", "maas"], scope("adapter-runtime/core/a.js"))
                self.assertEqual(["custom-wallpaper", "emulator-support", "game-checkin", "maa-framework", "maaend", "maas"],
                                 scope("unknown.json"))

    def test_removed_and_renamed_directories_do_not_expand_the_build(self):
        self.declarations()
        before = self.commit()
        managed = self.repo / "plugins/managed"
        (managed / "emulator-support/extension.json").unlink()
        with production_tools(PLUGINS) as owner:
            paths, _ = owner.ci_plan.difference(self.repo, None, None, None, True)
            self.assertEqual([], owner.ci_plan.plugin_scope(self.repo, paths, before)["extensions"])
            (managed / "custom-wallpaper").rename(managed / "new-wallpaper")
            self.write("plugins/managed/new-wallpaper/extension.json", b'{"extensionId":"new-wallpaper","frontend":{}}')
            paths, _ = owner.ci_plan.difference(self.repo, None, None, None, True)
            self.assertEqual(["new-wallpaper"], owner.ci_plan.plugin_scope(self.repo, paths, before)["extensions"])


    def test_protects_publisher(self):
        self.declarations()
        base = self.commit()
        protected = ["catalog.json", "metadata/catalog/stable.json", "metadata/releases/stable-state.json", "packages/Alpha/Alpha-0.1.0.zip"]
        for path in protected:
            self.write(path, b"{}\n")
        head = self.commit()
        for root in (PLUGINS,):
            with self.subTest(repository=root.name), production_tools(root) as owner:
                real_git = owner.ci_plan.git

                def fixed(repository, *arguments, data):
                    if arguments[0] == "ls-remote":
                        return (head + "\trefs/heads/next\n").encode()
                    if arguments == ("show", "-s", "--format=%P", head):
                        raise subprocess.CalledProcessError(1, ["git", *arguments])
                    return real_git(repository, *arguments, data=data)

                with patch.object(owner.ci_plan, "git", side_effect=fixed):
                    plan = owner.ci_plan.make_plan(self.repo, "plugins", base, head, head, local=False, partner_root=None)
                    self.assertEqual(protected, plan["forbiddenChanges"])
                    with self.assertRaisesRegex(ValueError, "publisher-owned"):
                        owner.ci_plan.verify_plan(self.repo, plan)
                    plan["forbiddenChanges"] = []
                    with self.assertRaisesRegex(ValueError, "publisher-owned"):
                        owner.ci_plan.verify_plan(self.repo, plan)
