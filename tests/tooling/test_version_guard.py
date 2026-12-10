"""Exercise declared version changes through the same CLI used by Git and CI."""
from hashlib import sha256
from contextlib import redirect_stderr, redirect_stdout
from io import StringIO
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]
TOOL = ROOT / "tooling/version_guard.py"
POLICY = "tooling/version-policy.json"
PLUGIN = "plugins/managed/fixture"


class DiagnosticTests(unittest.TestCase):
    def test_each_code_has_specific_guidance(self):
        tool = runpy.run_path(str(TOOL))
        policy = dict(repository="fixture", cycle="unreleased", versions=dict(package="0.5.0", sdk="0.1.0"))
        anchor = dict(json=["frontend", "sdkVersion"])
        cases = (
            ("VERSION_CHANGE_REQUIRES_APPROVAL", "原地维护", "恢复为原值", dict(name="sdk", old="0.1.0", anchor=anchor)),
            ("VERSION_POLICY_CHANGED", "外部审批票据", "撤回", {}),
            ("VERSION_DECLARATION_MISSING", "版本声明缺失", "补齐唯一的 frontend.sdkVersion",
             dict(name="sdk", old="0.1.0", anchor=anchor)),
            ("VERSION_OWNER_UNKNOWN", "归属无法唯一识别", "合并", dict(name="sdk", old="0.1.0", anchor=anchor)),
            ("VERSION_BASE_UNAVAILABLE", "可信版本基线不可用", "重复键", {}),
        )
        for code, instruction, alternative, context in cases:
            with self.subTest(code=code):
                result = tool["diagnostic"](policy, code, POLICY, **context)
                self.assertIn(instruction, result["instruction"])
                self.assertTrue(result["forbiddenBypass"])
                self.assertIn(alternative, result["alternatives"][0])
                self.assertIn(len(result["alternatives"]), (1, 2))
                self.assertEqual("python -B tooling/version_guard.py --mode working-tree", result["verifyCommand"])

    def test_declaration_and_owner_guidance_identifies_the_actual_declaration(self):
        diagnostic = runpy.run_path(str(TOOL))["diagnostic"]
        policy = dict(repository="fixture", cycle="unreleased", versions=dict(package="0.5.0", sdk="0.1.0"))
        path = "plugins/managed/fixture"
        missing, unknown = "VERSION_DECLARATION_MISSING", "VERSION_OWNER_UNKNOWN"
        cases = (
            (missing, path + "/extension.json", "extension-manifest", None,
             ("extensionId", "kind", "artifactName", "packageVersion", "minHostVersion", "frontend.sdkVersion")),
            (missing, path, "managed-entry-project", None,
             ("<Version>0.5.0</Version>", '<PackageReference Include="NexusPipeline.Extensibility" Version="[0.1.0]" />')),
            (unknown, path, "managed-entry-project", None, ("一个入口 .csproj",)),
            (unknown, path + "/extension.json", "kind", "managed-code", ("managed-code", "data-specialized")),
            (unknown, path + "/extension.json", "artifactName", None, ("忽略大小写仍唯一",)),
        )
        for code, source, name, old, expected in cases:
            with self.subTest(code=code, name=name):
                alternative = diagnostic(policy, code, source, name=name, old=old)["alternatives"][0]
                for text in expected:
                    self.assertIn(text, alternative)

    def test_emit_preserves_json_and_annotation_protocol(self):
        tool = runpy.run_path(str(TOOL))
        result = tool["diagnostic"](dict(repository="fixture", cycle="unreleased"), "VERSION_BASE_UNAVAILABLE",
                                    "tooling/bad%,:\r\n.json")
        result["instruction"] += " 100%\r\nretry"
        stdout, stderr = StringIO(), StringIO()
        with redirect_stdout(stdout), redirect_stderr(stderr):
            self.assertEqual(1, tool["emit"]([result], as_json=True))
        self.assertEqual([result], json.loads(stdout.getvalue()))
        self.assertIn(f"{result['path']}:1: VERSION_BASE_UNAVAILABLE", stderr.getvalue())
        for label in ("禁止绕过", "替代方案", "复验命令"):
            self.assertIn(label, stderr.getvalue())
        annotations = [line for line in stderr.getvalue().splitlines() if line.startswith("::error")]
        self.assertEqual(1, len(annotations))
        self.assertTrue(annotations[0].startswith("::error file=tooling/bad%25%2C%3A%0D%0A.json,line=1::"))
        self.assertTrue(annotations[0].endswith("100%25%0D%0Aretry"))
        for as_json, expected in ((True, "[]\n"), (False, "version guard: PASS\n")):
            with self.subTest(as_json=as_json):
                stdout, stderr = StringIO(), StringIO()
                with redirect_stdout(stdout), redirect_stderr(stderr):
                    self.assertEqual(0, tool["emit"]([], as_json=as_json))
                self.assertEqual(expected, stdout.getvalue())
                self.assertEqual("", stderr.getvalue())


class VersionGuardTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(dir=os.environ.get("NEXUS_TEST_ROOT"))
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        policy = json.loads((ROOT / POLICY).read_bytes())
        self.git("init", "-q")
        for key in ("name", "email"):
            self.git("config", "user." + key, "version-fixture@example.test")
        paths = {POLICY, "tooling/version_guard.py", ".github/workflows/ci.yml",
                 *(item["path"] for item in policy["anchors"])}
        for path in paths:
            self.write(path, (ROOT / path).read_bytes())
        self.policy = policy
        self.write_plugin(PLUGIN)
        self.git("add", "-A")
        self.base = self.commit()
        self.git("update-ref", "HEAD", self.base)

    def write_plugin(self, directory):
        name = directory.rsplit("/", 1)[-1]
        versions = self.policy["versions"]
        manifest = dict(extensionId=name, artifactName=name, kind="managed-code",
                        packageVersion=versions["package"], minHostVersion=versions["minHost"],
                        frontend={"sdkVersion": versions["sdk"]})
        self.write(directory + "/extension.json", json.dumps(manifest).encode())
        project = (f'<Project><PropertyGroup><Version>{versions["package"]}</Version></PropertyGroup>'
                   f'<ItemGroup><PackageReference Include="NexusPipeline.Extensibility" Version="[{versions["sdk"]}]"/>'
                   '</ItemGroup></Project>').encode()
        self.write(directory + "/Entry.csproj", project)
        self.write(directory + "/worker/Worker.csproj", project)

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, stderr=subprocess.PIPE, text=True).strip()

    def commit(self, *parents):
        return self.git("commit-tree", self.git("write-tree"), *[arg for parent in parents for arg in ("-p", parent)],
                        "-m", "Fixture source")

    def write(self, name, data):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(data)

    def guard(self, mode, *args, success):
        process = subprocess.run([sys.executable, "-B", str(TOOL), "--root", str(self.root), "--mode", mode,
                                  "--json", *args], capture_output=True, encoding="utf-8")
        self.assertEqual(0 if success else 1, process.returncode, process.stderr)
        return json.loads(process.stdout)

    def assert_version_rejected(self, mode, name, path, *args):
        findings = self.guard(mode, *args, success=False)
        self.assertIn((name, path, "VERSION_CHANGE_REQUIRES_APPROVAL"),
                      [(item["id"], item["path"], item["code"]) for item in findings])

    def test_ordinary_changes_pass_in_all_views(self):
        self.write("tooling/ordinary.py", b"def ordinary():\n    return 1\n")
        self.guard("working-tree", success=True)
        self.git("add", "tooling/ordinary.py")
        self.guard("staged", success=True)
        head = self.commit(self.base)
        self.guard("ci", "--base", self.base, "--head", head, "--target", head, success=True)

    def test_unauthorized_product_and_sdk_changes_fail_in_each_view(self):
        manifest = PLUGIN + "/extension.json"
        cases = (("package", manifest, "packageVersion"), ("minHost", manifest, "minHostVersion"),
                 ("sdk", "contracts/sdk-source-lock.json", "sdkVersion"))
        for name, path, key in cases:
            with self.subTest(version=name):
                original = (self.root / path).read_bytes()
                changed = json.loads(original)
                changed[key] = "99.0.0"
                self.write(path, json.dumps(changed).encode())
                self.assert_version_rejected("working-tree", name, path)
                self.guard("staged", success=True)
                self.git("add", path)
                self.write(path, original)
                self.guard("working-tree", success=True)
                self.assert_version_rejected("staged", name, path)
                head = self.commit(self.base)
                self.assert_version_rejected("ci", name, path, "--base", self.base, "--head", head)
                self.git("add", path)

    def test_discovery_add_remove_and_partial_remove(self):
        extra = "plugins/managed/extra"
        self.write_plugin(extra)
        self.git("add", extra)
        added = self.commit(self.base)
        self.guard("staged", success=True)
        self.guard("ci", "--base", self.base, "--head", added, success=True)
        self.git("update-ref", "HEAD", added)
        self.git("rm", extra + "/extension.json")
        findings = self.guard("staged", success=False)
        self.assertEqual(["VERSION_DECLARATION_MISSING"], [item["code"] for item in findings])
        self.git("rm", "-r", extra)
        removed = self.commit(added)
        self.guard("staged", success=True)
        self.guard("ci", "--base", added, "--head", removed, success=True)

    def test_discovered_worker_versions_are_checked(self):
        worker = PLUGIN + "/worker/Worker.csproj"
        project = (self.root / worker).read_bytes()
        self.write(worker, project.replace(b">0.5.0<", b">99.0.0<").replace(b"[0.1.0]", b"[99.0.0]"))
        self.git("add", worker)
        self.assert_version_rejected("staged", "package", worker)
        self.assert_version_rejected("staged", "sdk", worker)

    def test_changing_policy_and_engine_requires_ci_authorization(self):
        for path in (POLICY, "tooling/version_guard.py"):
            self.write(path, (self.root / path).read_bytes() + b"\n")
        self.guard("working-tree", success=False)
        self.git("add", "-A")
        head = self.commit(self.base)
        args = ("--base", self.base, "--head", head, "--target", head)
        findings = self.guard("ci", *args, success=False)
        self.assertEqual({POLICY, "tooling/version_guard.py"}, {item["path"] for item in findings})
        with tempfile.TemporaryDirectory(dir=self.root.parent) as directory:
            ticket = Path(directory) / "approval.json"
            ticket.write_text(json.dumps(dict(repository=self.policy["repository"], base=self.base, head=head,
                target=head, paths=[POLICY, "tooling/version_guard.py"], approver="maintainer", reason="reviewed")),
                encoding="utf-8")
            self.guard("ci", *args, "--approval", str(ticket), success=True)

    def test_local_policy_approval_binds_policy_bytes_and_checks_declared_versions(self):
        original = (self.root / POLICY).read_bytes()
        changed = original + b"\n"
        self.write(POLICY, changed)
        self.git("add", POLICY)
        finding, = self.guard("staged", success=False)
        self.assertIn("Use a maintainer-approved external ticket for the policy bytes", finding["instruction"])
        with tempfile.TemporaryDirectory(dir=self.root.parent) as directory:
            ticket = Path(directory) / "approval.json"
            ticket.write_text(json.dumps(dict(repository=self.policy["repository"], baseCommit=self.base,
                files={POLICY: sha256(changed).hexdigest()})), encoding="utf-8")
            for mode in ("working-tree", "staged"):
                self.guard(mode, "--approval", str(ticket), success=True)
            self.write(POLICY, changed + b"\n")
            self.guard("working-tree", "--approval", str(ticket), success=False)
            self.guard("staged", "--approval", str(ticket), success=True)
            key = "sdk"
            anchor = next(item for item in self.policy["anchors"] if item["version"] == key and "json" in item)
            path = anchor["path"]
            source = json.loads((self.root / path).read_bytes())
            source[anchor["json"][0]] = "99.0.0"
            self.write(path, json.dumps(source).encode())
            self.git("add", path)
            self.assert_version_rejected("staged", key, path, "--approval", str(ticket))

    def test_source_lint_flags_performance_rules_and_text_format(self):
        path = "src/platform/fixture.cs"
        args = [sys.executable, "-B", str(ROOT / "tooling/source_lint.py"), "--stdin-path", path]
        result = subprocess.run(args, input=b"Thread.Sleep(25);\r\n", capture_output=True)
        self.assertEqual(1, result.returncode)
        self.assertIn(b"PERF_NO_BUSY_POLLING", result.stdout)
        self.assertIn(b"expected UTF-8 without BOM, LF, no NUL", result.stdout)
        result = subprocess.run(args, input=b"// lint-allow: PERF_NO_BUSY_POLLING - bounded retry\nThread.Sleep(25);\n")
        self.assertEqual(0, result.returncode)
