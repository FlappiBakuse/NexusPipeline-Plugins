"""Freeze and syntax-check the independently authored specialized SDK slice."""
import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
from build_inputs import plugin_manifests
import subprocess
import time
from sdk_inputs import verified_sdk
from source_snapshot import snapshot, sha, encode, external_directory
from generate_adapter import assemble_adapter
from localization import project_metadata, write_locales


def main():
    root = Path(__file__).resolve().parent.parent
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--extension", choices=[value["extensionId"] for folder, value in plugin_manifests(root)
                                              if folder.parent.name == "specialized"], required=True)
    parser.add_argument("--sdk-receipt", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    return build(root, args, source=None, sdk_input=None)[0]


def build(root, args, *, source, sdk_input):
    output = external_directory(root, args.output)
    raw, sdk, package, _ = sdk_input or verified_sdk(root, args.sdk_receipt)
    source = snapshot(root, output, git_commit=None, sdk_lock=None) if source is None else source
    run = output / "runs" / datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S%fZ")
    run.mkdir(parents=True)
    (run / "sdk-consumer-receipt.json").write_bytes(raw)
    plugin = Path(source["exportRoot"]) / "plugins/specialized" / args.extension
    manifest = {"format": "nexus.extension.manifest", "version": 1, "sdkVersion": "0.1.0",
        "contractFingerprint": sdk["contractFingerprint"], **json.loads((plugin / "extension.json").read_bytes())}
    manifest = project_metadata(plugin, manifest)
    if manifest["extensionId"] != args.extension or manifest["packageVersion"] != "0.5.0" or manifest["kind"] != "data-specialized" or manifest["sdkVersion"] != "0.1.0" or manifest["contractFingerprint"] != sdk["contractFingerprint"]:
        raise ValueError("Specialized slice differs from the fixed target or SDK")
    entry = manifest["specialized"]["adapterEntry"]
    if entry != "adapter/main.js": raise ValueError("Unknown specialized slice entry")
    script_bytes, inputs = assemble_adapter(plugin)
    script = run / "adapter.js"
    script.write_bytes(script_bytes)
    command = ["node", "--check", str(script)]
    started = time.monotonic()
    result = subprocess.run(command, cwd=plugin, capture_output=True, encoding="utf-8", errors="replace")
    (run / "native.log").write_bytes((result.stdout + result.stderr).encode())
    receipt = {"status": "PASS" if result.returncode == 0 else "FAIL",
        "responsibilities": dict(lint="FAIL" if result.returncode else "PASS", typecheck="NOT_RUN", test="NOT_RUN", build="NOT_RUN"),
        "scope": "Source-bound specialized SDK slice syntax check; actual Host interpreter and business validation are separate",
        "source": source, "sdkReceiptSha256": sha(raw), "sdkHostSource": sdk["hostSource"], "sdkPackage": package,
        "contractFingerprint": sdk["contractFingerprint"], "command": command, "exitCode": result.returncode,
        "generatorInputs": inputs, "elapsedSeconds": time.monotonic() - started, "nativeLog": str(run / "native.log")}
    if result.returncode == 0:
        manifest_path = run / "extension.manifest.json"
        manifest_path.write_bytes(encode(manifest))
        receipt.update(localization=write_locales(plugin, manifest, run),
            manifest={"path": str(manifest_path), "sha256": sha(manifest_path.read_bytes())},
            script={"path": str(script), "sha256": sha(script_bytes), "sizeBytes": len(script_bytes)})
        receipt["responsibilities"]["build"] = "PASS"
    receipt_path = run / "build-receipt.json"
    receipt_path.write_bytes(encode(receipt))
    print(json.dumps({"status": receipt["status"], "receipt": str(receipt_path)}))
    return result.returncode, receipt_path


if __name__ == "__main__": raise SystemExit(main())
