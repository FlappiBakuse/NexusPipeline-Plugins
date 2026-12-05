"""Record the verified local SDK package identity in contracts/sdk-source-lock.json."""
import argparse
import json
from pathlib import Path, PurePosixPath
import zipfile
from source_snapshot import encode, sha, ordinary_path


def import_sdk(root, receipt_path, *, project):
    root = ordinary_path(root).resolve(strict=True)
    receipt_path = ordinary_path(receipt_path).resolve(strict=True)
    receipt = json.loads(receipt_path.read_bytes())
    if receipt["status"] != "PASS":
        raise ValueError("SDK consumers did not pass")
    source = receipt["hostSource"]
    source_manifest = ordinary_path(source["sourceManifestPath"])
    if sha(source_manifest.read_bytes()) != source["sourceSnapshotHash"]:
        raise ValueError("Host source manifest differs from the SDK receipt")
    package = next(item for item in receipt["packages"] if item["path"].endswith(".nupkg"))
    path = ordinary_path(package["path"])
    if sha(path.read_bytes()) != package["sha256"]:
        raise ValueError("SDK package differs from its consumer proof")
    contracts_dir = root / "contracts"
    lock_path = ordinary_path(contracts_dir / "sdk-source-lock.json")
    previous_bytes = lock_path.read_bytes() if lock_path.exists() else None
    if contracts_dir.exists():
        extra = [p.relative_to(root).as_posix() for p in contracts_dir.rglob("*") if p.is_file() and p != lock_path]
        if extra:
            raise ValueError("Repository contracts directory must contain only sdk-source-lock.json: " + ", ".join(sorted(extra)))
    with zipfile.ZipFile(path) as archive:
        seen = set()
        fingerprint = None
        for info in archive.infolist():
            if not info.filename.startswith("contracts/") or info.is_dir():
                continue
            relative = PurePosixPath(info.filename)
            if relative.is_absolute() or ".." in relative.parts or "\\" in info.filename or ":" in info.filename or info.file_size > 2097152:
                raise ValueError("Unsafe SDK contract member")
            folded = info.filename.casefold()
            if folded in seen:
                raise ValueError("SDK contract path collision")
            seen.add(folded)
            if info.filename == "contracts/fingerprint.json":
                fingerprint = json.loads(archive.read(info))
        if fingerprint is None or fingerprint.get("contractFingerprint") != receipt["contractFingerprint"]:
            raise ValueError("SDK fingerprint differs from consumer proof")
    lock = {"sdkVersion": "0.1.0", "contractFingerprint": receipt["contractFingerprint"],
            "sourceMode": source["sourceMode"], "sourceCommit": source["sourceCommit"], "sourceTree": source["sourceTree"],
            "sourceSnapshotHash": source["sourceSnapshotHash"], "sourceManifestSha256": sha(source_manifest.read_bytes()),
            "sourceManifestAlgorithm": source["manifestAlgorithm"],
            "dotnetPackageSha256": package["sha256"], "consumerReceiptSha256": sha(receipt_path.read_bytes()),
            "publication": "local-only-unpublished"}
    encoded = encode(lock)
    if project and previous_bytes != encoded:
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        lock_path.write_bytes(encoded)
    return lock


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--receipt", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(import_sdk(Path(__file__).resolve().parent.parent, args.receipt, project=True), indent=2))
