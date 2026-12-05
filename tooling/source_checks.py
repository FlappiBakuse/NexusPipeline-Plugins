"""Check repository text encoding and newlines."""
from pathlib import Path
import sys

from code_lint import emit as emit_lint, scan as scan_lint
from source_snapshot import source_files
from version_guard import emit as emit_versions, inspect as inspect_versions

TEXT_SUFFIXES = {
    ".cs", ".ts", ".tsx", ".mts", ".cts", ".js", ".jsx", ".mjs", ".cjs",
    ".vue", ".css", ".scss", ".py", ".json", ".jsonc", ".yaml", ".yml", ".md",
    ".sql", ".html", ".xml", ".csproj", ".props", ".targets", ".slnx", ".iss", ".isl",
    ".ps1", ".cmd", ".bat", ".sh", ".toml", ".config", ".manifest", ".txt", ".svg",
}
TEXT_NAMES = {".editorconfig", ".gitattributes", ".gitignore", "LICENSE"}


def check_source(root):
    if emit_versions(inspect_versions(root)):
        return 1
    records = source_files(root, captured=None)
    errors = []
    for record in records:
        relative = record["path"]
        path = root / relative
        if path.suffix.lower() not in TEXT_SUFFIXES and path.name not in TEXT_NAMES:
            continue
        try:
            text = path.read_bytes().decode("utf-8")
        except UnicodeDecodeError:
            errors.append(f"{relative}: not UTF-8")
            continue
        if text.startswith("\ufeff") or "\r" in text or "\0" in text:
            errors.append(f"{relative}: expected UTF-8 without BOM, LF, no NUL")
        if text and not text.endswith("\n"):
            errors.append(f"{relative}: missing final LF")
    for error in errors:
        print(error, file=sys.stderr)
    print(f"source check: {len(records)} files, {len(errors)} errors", flush=True)
    baseline = root / "tooling/lint-baseline.json"
    lint = scan_lint(root, "plugins", records=records, baseline=baseline if baseline.is_file() else None, strict=False, blob=None, update_baseline=None)
    lint_code = emit_lint(lint, hard_only=True, as_json=False)
    return 1 if errors or lint_code else 0


if __name__ == "__main__":
    raise SystemExit(check_source(Path(__file__).resolve().parents[1]))
