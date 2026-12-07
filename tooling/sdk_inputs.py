"""Read verified SDK packages and bind them to the repository SDK lock."""
import json
from pathlib import PurePosixPath
import zipfile
from source_snapshot import sha, ordinary_path


def load_sdk(receipt):
    raw = ordinary_path(receipt).read_bytes()
    sdk = json.loads(raw)
    if sdk["status"] != "PASS" or not sdk.get("hostSource", {}).get("sourceSnapshotHash"):
        raise ValueError("SDK receipt lacks successful source-bound consumer proof")
    package = next(item for item in sdk["packages"] if item["path"].endswith(".nupkg"))
    path = ordinary_path(package["path"]).resolve(strict=True)
    if sha(path.read_bytes()) != package["sha256"]:
        raise ValueError("SDK package differs from its immutable receipt")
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
        if fingerprint is None or fingerprint.get("contractFingerprint") != sdk["contractFingerprint"]:
            raise ValueError("SDK fingerprint differs from consumer proof")
    return raw, sdk, package, path


def sdk_lock_path(root):
    lock = ordinary_path(root / "contracts/sdk-source-lock.json")
    extra = sorted(path.relative_to(root).as_posix() for path in lock.parent.rglob("*") if path.is_file() and path != lock)
    if extra:
        raise ValueError("Repository contracts directory contains unexpected files: " + ", ".join(extra))
    return lock


def verified_sdk(root, receipt):
    raw, sdk, package, package_path = load_sdk(receipt)
    lock = json.loads(sdk_lock_path(root).read_bytes())
    if lock.get("contractFingerprint") != sdk["contractFingerprint"] or \
            lock.get("dotnetPackageSha256") != package["sha256"] or \
            lock.get("sourceSnapshotHash") != sdk["hostSource"]["sourceSnapshotHash"]:
        raise ValueError("Repository SDK source lock differs from the explicit SDK receipt")
    return raw, sdk, package, package_path
