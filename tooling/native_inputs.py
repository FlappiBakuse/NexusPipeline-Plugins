"""Prepare plugin-owned, pinned native inputs for package assembly."""
import hashlib
from io import BytesIO
import json
from pathlib import Path
from tempfile import NamedTemporaryFile
import urllib.request
import zipfile
from source_snapshot import ordinary_path


def replace_bytes(target, data):
    target.parent.mkdir(parents=True, exist_ok=True)
    staging = NamedTemporaryFile(dir=target.parent, delete=False)
    replacement = Path(staging.name)
    try:
        with staging:
            staging.write(data)
        replacement.replace(target)
    finally:
        replacement.unlink(missing_ok=True)


def download(url, target, digest, size):
    target = ordinary_path(target.absolute())
    cached = target.is_file()
    if type(size) is not int or size <= 0 or (cached and target.stat().st_size != size):
        raise ValueError("Pinned binary input digest or size differs")
    if cached:
        with target.open("rb") as stream:
            data = stream.read(size + 1)
    else:
        request = urllib.request.Request(url, headers={"User-Agent": "NexusPipeline-CI"})
        with urllib.request.urlopen(request, timeout=120) as response:
            data = response.read(size + 1)
    if len(data) != size or hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Pinned binary input digest or size differs")
    if not cached:
        replace_bytes(target, data)
    return target, data


def maa_runtime(plugins, output):
    plugin = plugins / "plugins/managed/maa-framework"
    pin = json.loads((plugin / "runtime.release.json").read_bytes())
    request = urllib.request.Request("https://api.github.com/repos/" + pin["repository"] + "/releases/assets/" +
        str(pin["assetId"]), headers={"User-Agent": "NexusPipeline-CI", "Accept": "application/vnd.github+json"})
    with urllib.request.urlopen(request, timeout=60) as response:
        asset = json.loads(response.read(2 * 1024 * 1024))
    url = "https://github.com/" + pin["repository"] + "/releases/download/" + pin["tag"] + "/" + pin["assetName"]
    if asset["id"] != pin["assetId"] or asset["name"] != pin["assetName"] or \
            asset["browser_download_url"] != url or asset.get("digest") != "sha256:" + pin["assetSha256"]:
        raise ValueError("Official binary asset differs from its fixed release pin")
    archive, archive_bytes = download(url, output / pin["assetName"], pin["assetSha256"], asset["size"])
    runtime = output / "runtime"
    declarations = json.loads((plugin / "extension.json").read_bytes())["managed"]["nativeLibraries"]
    files = []
    with zipfile.ZipFile(BytesIO(archive_bytes)) as package:
        for declaration in declarations:
            name = Path(declaration).name
            if declaration != "runtime/win-x64/" + name or not name.endswith(".dll"):
                raise ValueError("Unknown runtime binary declaration")
            relative = "bin/" + name
            if package.namelist().count(relative) != 1:
                raise ValueError("Missing or duplicate pinned runtime binary")
            data = package.read(relative)
            target = ordinary_path((runtime / relative).absolute())
            digest = hashlib.sha256(data).hexdigest()
            matches = False
            if target.is_file() and target.stat().st_size == len(data):
                with target.open("rb") as existing:
                    matches = hashlib.file_digest(existing, "sha256").hexdigest() == digest
            if not matches:
                replace_bytes(target, data)
            files.append({"path": relative, "sizeBytes": len(data), "sha256": digest})
    receipt = {"status": "VERIFIED_BINARY_INPUT_ONLY", "releaseId": pin["releaseId"], "tag": pin["tag"],
               "sourceCommit": pin["sourceCommit"], "asset": asset, "archive": str(archive),
               "runtime": str(runtime), "files": files}
    path = ordinary_path((output / "runtime-receipt.json").absolute())
    encoded = (json.dumps(receipt, indent=2) + "\n").encode("utf-8")
    if not path.is_file() or path.read_bytes() != encoded:
        replace_bytes(path, encoded)
    return path
