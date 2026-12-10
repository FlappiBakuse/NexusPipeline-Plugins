"""Check the fixed Host-owned tool mirror without downloading or importing Host code."""
import hashlib
import json
from pathlib import Path

FILES = {"release_candidate.py", "release_github.py", "git_source.py", "artifact_paths.mjs",
         "version_guard.py", "artifact_lock.py", "source_lint.py"}


def verify(root):
    manifest = json.loads((root / "tooling/shared-tooling.json").read_bytes())
    if manifest.get("format") != "nexus.shared-tooling" or manifest.get("version") != 1 or \
            manifest.get("owner", {}).get("repository") != "FlappiBakuse/NexusPipeline":
        raise ValueError("Shared tool source identity differs")
    records = manifest.get("files", [])
    if len(records) != len(FILES) or {record["path"] for record in records} != {"tooling/" + name for name in FILES}:
        raise ValueError("Shared tool mirror set differs")
    for record in records:
        name = Path(record["path"]).name
        prefix = "//" if name.endswith(".mjs") else "#"
        header = (prefix + " Generated from NexusPipeline/tooling/" + name + "; edit the Host owner.\n").encode()
        if name == "version_guard.py":
            header = b""
        data = (root / record["path"]).read_bytes()
        if not data.startswith(header) or hashlib.sha256(data[len(header):]).hexdigest() != record["sourceSha256"]:
            raise ValueError("Shared tool mirror changed: " + name)
    return manifest


if __name__ == "__main__":
    try:
        result = verify(Path(__file__).resolve().parents[1])
    except (OSError, ValueError, TypeError, KeyError) as error:
        import sys

        print(
            f"  原因: {error}\n"
            "  禁止绕过: 禁止直接修改 Plugins 工具镜像或手填 shared-tooling.json 的摘要。\n"
            "  替代方案:\n"
            "    1. 在 Host 仓修改 tooling/ 主源并本地提交。\n"
            "    2. 在 Host 仓执行 python -B tooling/sync_shared_tooling.py "
            r"--plugins-root D:\Projects\Workspace\NexusPipeline-Plugins" "\n"
            "    3. 回到 Plugins 仓执行下列复验命令。\n"
            "  复验命令: python -B tooling/check_shared_tooling.py",
            file=sys.stderr,
        )
        raise SystemExit(1) from None
    print(json.dumps({"status": "PASS", "files": len(result["files"]), "owner": result["owner"]}))
