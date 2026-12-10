"""Read verified SDK packages and bind them to the repository SDK lock."""
import json
from pathlib import PurePosixPath
import zipfile
from source_snapshot import sha, ordinary_path


class SdkInputError(ValueError):
    pass


def sdk_error(reason, alternative):
    return SdkInputError(
        f"{reason}\n"
        f"  原因: {reason}\n"
        "  禁止绕过: 禁止手改 SDK 锁、消费者回执、指纹或 .nupkg。\n"
        f"  替代方案: {alternative}\n"
        "  复验命令: python -B tooling/import_sdk.py --receipt \"$sdkReceipt\"；导入后运行 "
        "python -B tooling/build_managed_slice.py --extension custom-wallpaper "
        "--sdk-receipt \"$sdkReceipt\" --output \"$buildRoot\""
    )


def load_sdk(receipt):
    raw = ordinary_path(receipt).read_bytes()
    sdk = json.loads(raw)
    if sdk["status"] != "PASS" or not sdk.get("hostSource", {}).get("sourceSnapshotHash"):
        raise sdk_error("SDK receipt lacks successful source-bound consumer proof",
                        "在 Host 运行 tooling/nexus.py sdk-packages，使用该次成功的消费者回执。")
    package = next(item for item in sdk["packages"] if item["path"].endswith(".nupkg"))
    path = ordinary_path(package["path"]).resolve(strict=True)
    if sha(path.read_bytes()) != package["sha256"]:
        raise sdk_error(f"SDK package differs from its immutable receipt: {path}",
                        "从同一次 Host SDK 构建取用原始 .nupkg 及消费者回执。")
    with zipfile.ZipFile(path) as archive:
        seen = set()
        fingerprint = None
        for info in archive.infolist():
            if not info.filename.startswith("contracts/") or info.is_dir():
                continue
            relative = PurePosixPath(info.filename)
            if relative.is_absolute() or ".." in relative.parts or "\\" in info.filename or ":" in info.filename or info.file_size > 2097152:
                raise sdk_error("Unsafe SDK contract member: " + info.filename,
                                "在 Host SDK 打包输入中修正契约路径或大小，再重建 SDK。")
            folded = info.filename.casefold()
            if folded in seen:
                raise sdk_error("SDK contract path collision: " + info.filename,
                                "在 Host SDK 打包输入中去除大小写折叠后的路径重名。")
            seen.add(folded)
            if info.filename == "contracts/fingerprint.json":
                fingerprint = json.loads(archive.read(info))
        if fingerprint is None or fingerprint.get("contractFingerprint") != sdk["contractFingerprint"]:
            raise sdk_error("SDK fingerprint differs from consumer proof",
                            "从同一个 Host 源码快照重新生成契约指纹、SDK 包及消费者回执。")
    return raw, sdk, package, path


def sdk_lock_path(root):
    lock = ordinary_path(root / "contracts/sdk-source-lock.json")
    extra = sorted(path.relative_to(root).as_posix() for path in lock.parent.rglob("*") if path.is_file() and path != lock)
    if extra:
        raise sdk_error("Repository contracts directory contains unexpected files: " + ", ".join(extra),
                        "将额外的生成契约移出 Plugins 的 contracts/，在该目录只保留 SDK 来源锁。")
    return lock


def verified_sdk(root, receipt):
    raw, sdk, package, package_path = load_sdk(receipt)
    lock = json.loads(sdk_lock_path(root).read_bytes())
    if lock.get("contractFingerprint") != sdk["contractFingerprint"] or \
            lock.get("dotnetPackageSha256") != package["sha256"] or \
            lock.get("sourceSnapshotHash") != sdk["hostSource"]["sourceSnapshotHash"]:
        raise sdk_error("Repository SDK source lock differs from the explicit SDK receipt",
                        "用该次 Host 构建的真实消费者回执重新运行 import_sdk.py，再用同一回执构建。")
    return raw, sdk, package, package_path
