"""Record the verified local SDK package identity in contracts/sdk-source-lock.json."""
import argparse
import json
from pathlib import Path
from sdk_inputs import load_sdk, sdk_lock_path
from source_snapshot import encode, sha, ordinary_path


def import_sdk(root, receipt_path, *, project):
    root = ordinary_path(root).resolve(strict=True)
    raw, receipt, package, _ = load_sdk(receipt_path)
    source = receipt["hostSource"]
    manifest_digest = sha(ordinary_path(source["sourceManifestPath"]).read_bytes())
    if manifest_digest != source["sourceSnapshotHash"]:
        raise ValueError("Host source manifest differs from the SDK receipt")
    lock_path = sdk_lock_path(root)
    lock = {"sdkVersion": "0.1.0", "contractFingerprint": receipt["contractFingerprint"],
            "sourceMode": source["sourceMode"], "sourceCommit": source["sourceCommit"], "sourceTree": source["sourceTree"],
            "sourceSnapshotHash": source["sourceSnapshotHash"], "sourceManifestSha256": manifest_digest,
            "sourceManifestAlgorithm": source["manifestAlgorithm"],
            "dotnetPackageSha256": package["sha256"], "consumerReceiptSha256": sha(raw),
            "publication": "local-only-unpublished"}
    encoded = encode(lock)
    if project and (not lock_path.exists() or lock_path.read_bytes() != encoded):
        lock_path.parent.mkdir(parents=True, exist_ok=True)
        lock_path.write_bytes(encoded)
    return lock


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--receipt", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(import_sdk(Path(__file__).resolve().parent.parent, args.receipt, project=True), indent=2))
