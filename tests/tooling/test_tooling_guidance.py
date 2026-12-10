"""Keep lint documentation and tooling diagnostics aligned with their entry points."""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import unittest
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "tooling"
sys.path.insert(0, str(TOOLS))

from localization import read_locales
from package_inputs import fixture_members
from sdk_inputs import load_sdk
from source_lint import GUIDES, lint_blob


class ToolingGuidanceTests(unittest.TestCase):
    def setUp(self):
        scope = tempfile.TemporaryDirectory()
        self.addCleanup(scope.cleanup)
        self.scope = Path(scope.name)

    def assert_guidance(self, message, *details):
        for field in ("原因", "禁止绕过", "替代方案", "复验命令"):
            self.assertIn(field + ":", message)
        for detail in details:
            self.assertIn(detail, message)

    def run_cli(self, executable, script, *arguments):
        return subprocess.run(
            [executable, *script, *arguments], cwd=ROOT, capture_output=True,
            env={**os.environ, "PYTHONIOENCODING": "utf-8", "PYTHONPATH": str(TOOLS)},
            encoding="utf-8", check=False,
        )

    def test_docs_list_every_lint_rule_once(self):
        docs = (ROOT / "docs/development/coding-standards.md").read_text(encoding="utf-8")
        rules = re.findall(r"^\| `([A-Z][A-Z0-9_]+)` \|", docs, re.MULTILINE)
        self.assertEqual(24, len(rules))
        self.assertCountEqual(GUIDES.keys(), rules)

    def test_repository_policy_enforces_public_sdk_boundary(self):
        path = "plugins/managed/example/src/Example.cs"
        self.assertIn("ARCH_PLUGINS_SDK_ONLY", "\n".join(lint_blob(path, b"using NexusPipeline.Host;\n")))
        self.assertEqual([], lint_blob(path, b"using NexusPipeline.Extensibility;\n"))

    def test_localization_failure_points_to_the_source(self):
        (self.scope / "locale.ts").write_text("export const locales = undefined;\n", encoding="utf-8")
        manifest = {"localization": {"defaultLocale": "en", "locales": {"en": "i18n/en.json"}}}
        with self.assertRaisesRegex(ValueError, "literal locales dictionary") as failure:
            read_locales(self.scope, manifest)
        self.assert_guidance(str(failure.exception), "locale.ts", "build_plugins_batch.py")

    def test_package_fixture_failure_points_to_both_envelopes(self):
        (self.scope / "debug-fixtures").mkdir()
        with self.assertRaisesRegex(ValueError, "light and heavy envelopes") as failure:
            fixture_members(self.scope, kind="managed-code")
        self.assert_guidance(str(failure.exception), "debug-fixtures/light.json", "debug-fixtures/heavy.json",
                             "packages/", "catalog.json", "package_extension.py")

    def test_sdk_failure_keeps_import_stdout_empty(self):
        receipt = self.scope / "failed-sdk.json"
        receipt.write_text('{"status":"FAIL"}', encoding="utf-8")
        with self.assertRaisesRegex(ValueError, "consumer proof") as failure:
            load_sdk(receipt)
        self.assert_guidance(str(failure.exception), "sdk-packages", "import_sdk.py")
        result = self.run_cli(sys.executable, ["-B", TOOLS / "import_sdk.py"], "--receipt", receipt)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assert_guidance(result.stderr, "consumer proof", "build_managed_slice.py")

    def test_import_keeps_lock_json_on_stdout(self):
        tooling = self.scope / "tooling"
        tooling.mkdir()
        script = tooling / "import_sdk.py"
        shutil.copyfile(TOOLS / script.name, script)
        manifest = self.scope / "host-source.json"
        manifest.write_bytes(b"{}\n")
        package = self.scope / "sdk.nupkg"
        with ZipFile(package, "w") as archive:
            archive.writestr("contracts/fingerprint.json", '{"contractFingerprint":"fixed"}')
        receipt = self.scope / "sdk.json"
        receipt.write_text(json.dumps({
            "status": "PASS", "contractFingerprint": "fixed",
            "hostSource": {"sourceManifestPath": str(manifest), "sourceMode": "local-uncommitted",
                           "sourceSnapshotHash": hashlib.sha256(manifest.read_bytes()).hexdigest(),
                           "sourceCommit": None, "sourceTree": None, "manifestAlgorithm": "fixture"},
            "packages": [{"path": str(package), "sha256": hashlib.sha256(package.read_bytes()).hexdigest()}],
        }), encoding="utf-8")
        result = self.run_cli(sys.executable, ["-B", script], "--receipt", receipt)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("", result.stderr)
        lock = json.loads(result.stdout)
        self.assertEqual("fixed", lock["contractFingerprint"])
        self.assertEqual(lock, json.loads((self.scope / "contracts/sdk-source-lock.json").read_bytes()))

    def test_ci_plan_failure_keeps_stdout_empty(self):
        report = self.scope / "plan.json"
        result = self.run_cli(sys.executable, ["-B", TOOLS / "ci_check.py"], "plan",
                              "--base", "short", "--report", report)
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assertFalse(report.exists())
        self.assert_guidance(result.stderr, "full lowercase Git SHAs", "ci_check.py plan")

    def test_ci_plan_keeps_result_json_on_stdout(self):
        git = shutil.which("git")
        if not git:
            self.skipTest("Git is required to capture the local plan inputs")
        partner = self.scope / "partner"
        partner.mkdir()
        subprocess.run([git, "init"], cwd=partner, check=True, capture_output=True)
        (partner / "source.txt").write_bytes(b"fixture\n")
        subprocess.run([git, "add", "--", "source.txt"], cwd=partner, check=True, capture_output=True)
        report = self.scope / "plan.json"
        result = self.run_cli(sys.executable, ["-B", TOOLS / "ci_check.py"], "plan",
                              "--local", "--partner-root", partner, "--report", report)
        self.assertEqual(0, result.returncode, result.stderr)
        self.assertEqual("", result.stderr)
        summary = json.loads(result.stdout)
        self.assertEqual("PLAN_PREPARED", summary["status"])
        self.assertEqual("local-plan-only", summary["qualification"])
        self.assertEqual(json.loads(report.read_bytes())["scope"], summary["scope"])

    def test_frontend_syntax_failure_keeps_stdout_empty(self):
        node = shutil.which("node")
        if not node:
            self.skipTest("Node is required to exercise the frontend syntax CLI")
        result = self.run_cli(node, [TOOLS / "frontend_syntax.mjs"], "--root", "relative")
        self.assertEqual(1, result.returncode)
        self.assertEqual("", result.stdout)
        self.assert_guidance(result.stderr, "absolute --root and --modules", "frontend_syntax.mjs")
