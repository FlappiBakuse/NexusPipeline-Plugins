"""Verify explicit SDK packages against contracts/sdk-source-lock.json."""
import json
from pathlib import Path
import zipfile
from source_snapshot import sha, ordinary_path


def verified_sdk(root, receipt):
    receipt = ordinary_path(receipt)
    raw = receipt.read_bytes()
    sdk = json.loads(raw)
    if sdk["status"] != "PASS" or not sdk.get("hostSource", {}).get("sourceSnapshotHash"):
        raise ValueError("SDK receipt lacks successful source-bound consumer proof")
    package = next(item for item in sdk["packages"] if item["path"].endswith(".nupkg"))
    package_path = ordinary_path(package["path"]).resolve(strict=True)
    if sha(package_path.read_bytes()) != package["sha256"]:
        raise ValueError("SDK package differs from its immutable receipt")
    with zipfile.ZipFile(package_path) as archive:
        fingerprint = None
        for name in archive.namelist():
            if name.startswith("contracts/") and not name.endswith("/"):
                if ".." in Path(name).parts or Path(name).is_absolute() or "\\" in name or ":" in name:
                    raise ValueError("Unsafe SDK contract path")
                if name == "contracts/fingerprint.json":
                    fingerprint = json.loads(archive.read(name))
        if fingerprint is None or fingerprint.get("contractFingerprint") != sdk["contractFingerprint"]:
            raise ValueError("SDK package contract fingerprint differs from its receipt")
    lock = json.loads((root / "contracts/sdk-source-lock.json").read_bytes())
    extra = {p.relative_to(root).as_posix() for p in (root / "contracts").rglob("*")
             if p.is_file() and p.name != "sdk-source-lock.json"}
    if extra:
        raise ValueError("Repository contracts directory contains unexpected files: " + ", ".join(sorted(extra)))
    if lock.get("contractFingerprint") != sdk["contractFingerprint"] or \
            lock.get("dotnetPackageSha256") != package["sha256"] or \
            lock.get("sourceSnapshotHash") != sdk["hostSource"]["sourceSnapshotHash"]:
        raise ValueError("Repository SDK source lock differs from the explicit SDK receipt")
    return raw, sdk, package, package_path
