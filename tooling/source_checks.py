"""Check the declared versions, repository text and performance rules."""
from pathlib import Path

from source_lint import check_text, source_names
from version_guard import emit, inspect


def check_source(root):
    return emit(inspect(root)) or check_text(root, source_names(root))


if __name__ == "__main__":
    raise SystemExit(check_source(Path(__file__).resolve().parents[1]))
