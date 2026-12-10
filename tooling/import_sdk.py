"""Record the verified local SDK package identity in contracts/sdk-source-lock.json."""
import argparse
import json
from pathlib import Path
import sys
from zipfile import BadZipFile
from sdk_inputs import SdkInputError, load_sdk, sdk_error, sdk_lock_path
from source_snapshot import encode, sha, ordinary_path


def import_sdk(root, receipt_path, *, project):
    root = ordinary_path(root).resolve(strict=True)
    raw, receipt, package, _ = load_sdk(receipt_path)
    source = receipt["hostSource"]
    manifest_digest = sha(ordinary_path(source["sourceManifestPath"]).read_bytes())
    if manifest_digest != source["sourceSnapshotHash"]:
        raise sdk_error("Host source manifest differs from the SDK receipt",
                        "用同一 Host 快照重新生成源码清单与 SDK 消费者回执，再导入 Plugins 锁。")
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
    try:
        lock = import_sdk(Path(__file__).resolve().parent.parent, args.receipt, project=True)
    except (OSError, ValueError, KeyError, StopIteration, BadZipFile) as error:
        if not isinstance(error, SdkInputError):
            error = sdk_error(f"{args.receipt}: {error}",
                              "检查回执路径及关联源码清单和 .nupkg，使用 Host SDK 构建输出的完整回执。")
        print(error, file=sys.stderr)
        raise SystemExit(1) from None
    print(json.dumps(lock, indent=2))
