"""Exercise the shared lint commands against real files and stdin."""
import importlib.util
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
TOOLING = ROOT / "tooling"


class CodeLintTests(unittest.TestCase):
    def run_lint(self, root, *args, data=None):
        result = subprocess.run(
            [sys.executable, "-B", TOOLING / "code_lint.py", "--root", root, "--repo", "plugins", "--json", *args],
            input=data, capture_output=True,
        )
        self.assertTrue(result.stdout, result.stderr.decode("utf-8", errors="replace"))
        return result.returncode, json.loads(result.stdout)

    def test_baseline_rejects_replacing_debt_in_the_same_file(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            file = root / "tooling/settings.py"
            file.parent.mkdir()
            baseline = root / "baseline.json"
            file.write_bytes(b"def old(value=1):\n    return value\n")
            self.assertEqual(self.run_lint(root, "--update-baseline", baseline)[0], 0)
            self.assertEqual(self.run_lint(root, "--baseline", baseline)[0], 0)
            file.write_bytes(b"def new(value=1):\n    return value\n")
            code, report = self.run_lint(root, "--baseline", baseline)
            self.assertEqual(code, 1)
            self.assertEqual(report["errors"][0]["symbol"], "new")
            file.write_bytes(b"def old(value):\n    return value\n")
            code, report = self.run_lint(root, "--baseline", baseline)
            self.assertEqual((code, report["staleBaselineCount"]), (0, 1))

    def test_repository_and_stdin_detect_mock_framework(self):
        path = "tests/frontend/example.test.ts"
        invalid = b"vi.mock('./dependency');\n"
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            file = root / path
            file.parent.mkdir(parents=True)
            file.write_bytes(invalid)
            code, report = self.run_lint(root)
            self.assertEqual(code, 1)
            self.assertEqual(
                [(item["path"], item["line"], item["rule"]) for item in report["errors"]],
                [(path, 1, "TEST_NO_MOCK_FRAMEWORKS")],
            )
            code, report = self.run_lint(root, "--stdin-path", path, data=b"export const value = 1;\n\n")
            self.assertEqual((code, report["errors"]), (0, []))
            file.write_bytes(b"export const value = 1;\n")
            code, report = self.run_lint(root, "--stdin-path", path, data=invalid)
            self.assertEqual(code, 1)
            self.assertEqual(report["errors"][0]["rule"], "TEST_NO_MOCK_FRAMEWORKS")
            self.assertEqual(self.run_lint(root)[0], 0)

    def test_shared_tooling_command(self):
        result = subprocess.run(
            [sys.executable, "-B", TOOLING / "check_shared_tooling.py"], capture_output=True,
        )
        self.assertEqual(result.returncode, 0, result.stderr.decode("utf-8", errors="replace"))
        report = json.loads(result.stdout)
        self.assertEqual((report["status"], report["files"]), ("PASS", 9))

    def test_adapter_character_scan_and_strict_jsonc_exemption(self):
        node = shutil.which("node")
        modules = os.environ.get("NEXUS_FRONTEND_LINT_MODULES")
        if not node or not modules:
            self.skipTest("Requires Node and NEXUS_FRONTEND_LINT_MODULES pointing to TypeScript's node_modules")
        adapter = "plugins/specialized/sample/adapter"
        source = b"while (i < text.length) { text.charCodeAt(i++); }\n"
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            directory = root / adapter
            directory.mkdir(parents=True)
            (directory / "strict-jsonc.js").write_bytes(source)
            command = [
                node, TOOLING / "frontend_lint.mjs", "--root", root, "--modules", modules,
                "--repo", "plugins", "--include", adapter,
            ]
            result = subprocess.run(command, capture_output=True)
            self.assertEqual(result.returncode, 0, result.stderr.decode("utf-8", errors="replace"))
            report = json.loads(result.stdout)
            self.assertEqual((report["files"], report["errors"]), (1, []))
            (directory / "parse.js").write_bytes(source)
            result = subprocess.run(command, capture_output=True)
            self.assertEqual(result.returncode, 1, result.stderr.decode("utf-8", errors="replace"))
            report = json.loads(result.stdout)
            self.assertEqual(report["files"], 2)
            self.assertEqual(
                [(item["path"], item["line"], item["rule"]) for item in report["errors"]],
                [(f"{adapter}/parse.js", 1, "PERF_NO_JINT_CHAR_JSON_SCAN")],
            )


class SharedToolingTests(unittest.TestCase):
    def test_detects_modified_mirror(self):
        spec = importlib.util.spec_from_file_location("check_shared_tooling", TOOLING / "check_shared_tooling.py")
        checker = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(checker)
        checker.verify(ROOT)
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            (root / "tooling").mkdir()
            manifest = json.loads((ROOT / "tooling/shared-tooling.json").read_bytes())
            for name in ["shared-tooling.json", *checker.FILES]:
                shutil.copyfile(ROOT / "tooling" / name, root / "tooling" / name)
            checker.verify(root)
            changed = root / manifest["files"][0]["path"]
            changed.write_bytes(changed.read_bytes() + b"\n# modified\n")
            with self.assertRaisesRegex(ValueError, "mirror changed"):
                checker.verify(root)


if __name__ == "__main__":
    unittest.main()
