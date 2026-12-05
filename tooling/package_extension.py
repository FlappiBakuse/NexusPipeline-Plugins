"""Create a deterministic installable ZIP from explicitly bound compiler receipts."""
import argparse
from datetime import datetime, timezone
import io
import json
import re
from pathlib import Path, PurePosixPath
import sys
import zipfile
import zlib
from package_inputs import inputs
from source_snapshot import encode, immutable, ordinary_path, sha, external_directory


def archive(members):
    output = io.BytesIO()
    with zipfile.ZipFile(output, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=9) as package:
        folded = set()
        for name, data in sorted(members.items(), key=lambda item: item[0].encode()):
            path = PurePosixPath(name)
            if not name or path.is_absolute() or ".." in path.parts or "\\" in name or ":" in name or name.casefold() in folded:
                raise ValueError("Unsafe or colliding package member")
            folded.add(name.casefold())
            entry = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
            entry.create_system = 3; entry.external_attr = 0o100644 << 16
            entry.compress_type = zipfile.ZIP_DEFLATED
            package.writestr(entry, data, compresslevel=9)
    data = output.getvalue()
    with zipfile.ZipFile(io.BytesIO(data)) as package:
        if package.testzip() is not None or set(package.namelist()) != set(members):
            raise ValueError("Package inventory verification failed")
        for name, original in members.items():
            if package.read(name) != original:
                raise ValueError("Packaged bytes differ from their source")
    return data


def package_slot(output, manifest, members, rows):
    identity = sha(encode(dict(members=rows, producer=sha(Path(__file__).read_bytes()), python=sys.version,
                               zlib=zlib.ZLIB_RUNTIME_VERSION, zipfile=sha(Path(zipfile.__file__).read_bytes()))))
    proof = ordinary_path(output / "member-cache" / (identity + ".json"))
    prefix = f"{manifest['artifactName']}-{manifest['packageVersion']}-"
    if proof.is_file():
        value = json.loads(proof.read_bytes())
        digest = value["sha256"]
        if not re.fullmatch(r"[0-9a-f]{64}", digest) or value.get("version") != 1:
            raise ValueError("Invalid cached ZIP identity")
        target = ordinary_path(output / (prefix + digest[:12] + ".zip"))
        data = target.read_bytes()
        if len(data) != value["sizeBytes"] or sha(data) != digest:
            raise ValueError("Cached ZIP changed")
        with zipfile.ZipFile(io.BytesIO(data)) as package:
            entries = package.infolist()
            expected = {row["path"]: row for row in rows}
            if len(entries) != len(expected) or set(package.namelist()) != set(expected):
                raise ValueError("Cached ZIP member inventory differs")
            for entry in entries:
                row = expected[entry.filename]
                if entry.file_size != row["sizeBytes"] or sha(package.read(entry)) != row["sha256"]:
                    raise ValueError("Cached ZIP member bytes differ")
        return {"path": str(target), "sizeBytes": len(data), "sha256": digest}, True
    data = archive(members)
    digest = sha(data)
    target = output / (prefix + digest[:12] + ".zip")
    immutable(target, data)
    immutable(proof, encode(dict(version=1, sha256=digest, sizeBytes=len(data))))
    return {"path": str(target), "sizeBytes": len(data), "sha256": digest}, False


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--build-receipt", type=Path, required=True)
    parser.add_argument("--sdk-receipt", type=Path, required=True)
    parser.add_argument("--frontend-receipt", type=Path)
    parser.add_argument("--runtime-receipt", type=Path)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(package(Path(__file__).resolve().parent.parent, args, sdk_input=None, production=False)))


def package(root, args, *, sdk_input, production):
    output = external_directory(root, args.output)
    if root == output or root in output.parents or output in root.parents:
        raise ValueError("Package output must be disjoint from the repository")
    for path in [output, *output.parents]:
        if path.is_symlink() or path.is_junction(): raise ValueError("Package output cannot pass through links")
    if output.exists() and not (output / "package-owner.json").exists() and any(output.iterdir()):
        raise ValueError("Nonempty package output has no ownership marker")
    output.mkdir(parents=True, exist_ok=True)
    immutable(output / "package-owner.json", encode({"repository": str(root)}))
    manifest, members, source = inputs(root, args.build_receipt, args.sdk_receipt, args.frontend_receipt,
                                        args.runtime_receipt, sdk_input=sdk_input, production=production)
    if not re.fullmatch(r"[A-Za-z][A-Za-z0-9]{0,79}", manifest["artifactName"]):
        raise ValueError("Artifact name is not portable")
    rows = [{"path": name, "sizeBytes": len(content), "sha256": sha(content)} for name, content in sorted(members.items())]
    artifact, reused = package_slot(output, manifest, members, rows)
    filename = Path(artifact["path"]).name
    receipt = {"status": "PASS", "scope": "Source-bound deterministic installable ZIP; runtime and business qualification remain separate",
        "responsibilities": dict(lint="NOT_RUN", typecheck="NOT_RUN", test="NOT_RUN", build="PASS"),
        "createdAt": datetime.now(timezone.utc).isoformat(), "extensionId": manifest["extensionId"],
        "packageVersion": manifest["packageVersion"], "manifestSha256": sha(members["manifest.json"]),
        "artifact": artifact, "members": rows, "reusedArchive": reused, **source}
    receipt_path = output / "receipts" / (datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ") + "-" + filename + ".json")
    immutable(receipt_path, encode(receipt))
    return {"status": "PASS", "receipt": str(receipt_path), "artifact": artifact["path"], "reusedArchive": reused}


if __name__ == "__main__": main()
