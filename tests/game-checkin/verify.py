"""Exercise the platform and credential persistence paths with synthetic data."""
import argparse
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from managed_probe import verify_probe


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--cache", type=Path, required=True)
    parser.add_argument("--sdk-receipt", type=Path)
    args = parser.parse_args()
    tests = Path(__file__).resolve().parent
    root = tests.parents[1]
    project = tests / ("PersistenceProbe.csproj" if args.sdk_receipt else "PolicyProbe.csproj")
    files = [Path(__file__), *(root / "plugins/managed/game-checkin/debug-fixtures").glob("*.json")]
    scope = "Multi-task secret persistence" if args.sdk_receipt else "Platform check-ins and browser login with synthetic responses"
    return verify_probe(root, args, project, files, [("", [])], scope, input_field="compiledInputs", evaluated=True)

if __name__ == "__main__":
    raise SystemExit(main())
