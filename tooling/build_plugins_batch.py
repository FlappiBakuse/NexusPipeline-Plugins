"""Build a selected installable plugin set from one projected source snapshot."""
import argparse
from concurrent.futures import FIRST_COMPLETED, ThreadPoolExecutor, wait
from datetime import datetime, timezone
import json
from pathlib import Path
import shutil
import subprocess
from time import monotonic
from types import SimpleNamespace
from uuid import uuid4
from artifact_lock import artifact_lock

import build_managed_slice
import build_specialized_slice
from build_inputs import declarations
from import_sdk import import_sdk
from native_inputs import maa_runtime
from package_extension import package
from sdk_inputs import verified_sdk
from source_snapshot import encode, external_directory, immutable, sha, snapshot


def execute_nodes(nodes, jobs, log_root, records):
    pending, active = dict(nodes), {}
    started = monotonic()

    def run(name, action):
        start = monotonic()
        log = log_root / (name + ".log")
        try:
            result = action(log)
            status = "REUSED" if result.get("reused") else "BUILT"
            return dict(status=status, exitCode=0, result=result, log=str(log),
                        queueSeconds=start - started, seconds=monotonic() - start)
        except Exception as error:
            with log.open("a", encoding="utf-8") as stream:
                stream.write(str(error) + "\n")
            return dict(status="FAILED", exitCode=getattr(error, "returncode", 1), log=str(log),
                        error=str(error), queueSeconds=start - started, seconds=monotonic() - start)

    with ThreadPoolExecutor(max_workers=jobs) as pool:
        while pending or active:
            for name, (dependencies, action) in tuple(pending.items()):
                failed = [key for key in dependencies if records.get(key, {}).get("status") in {"FAILED", "BLOCKED"}]
                if failed:
                    records[name] = dict(status="BLOCKED", blockedBy=failed, seconds=0,
                                         queueSeconds=monotonic() - started, exitCode=None)
                elif all(key in records for key in dependencies) and len(active) < jobs:
                    active[pool.submit(run, name, action)] = name
                else:
                    continue
                del pending[name]
            if active:
                completed, _ = wait(active, return_when=FIRST_COMPLETED)
                for future in completed:
                    name = active.pop(future)
                    records[name] = future.result()
                    print(name, records[name]["status"], flush=True)
            elif pending:
                raise ValueError("Unresolved plugin build dependencies")


def batch(root, output, sdk_receipt, selected, *, jobs=2, git_commit=None, maa_archive=None, release=False):
    if jobs < 1:
        raise ValueError("Plugin jobs must be positive")
    if release and git_commit is None:
        raise ValueError("Official plugin inputs require a fixed source commit")
    output = external_directory(root, output)
    with artifact_lock(output):
        return build_batch(root, output, sdk_receipt, selected, jobs, git_commit, maa_archive, release)


def build_batch(root, output, sdk_receipt, selected, jobs, git_commit, maa_archive, release):
    log_root = output / "runs" / (datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%S") + "-" + uuid4().hex[:8])
    log_root.mkdir(parents=True)
    started = monotonic()
    lock = import_sdk(root, sdk_receipt, project=False)
    source = snapshot(root, output / "consumer", git_commit, sdk_lock=lock)
    consumer = Path(source["exportRoot"])
    sdk_input = verified_sdk(consumer, sdk_receipt)
    values = declarations(consumer)
    if selected == ["@bundled"]:
        selected = [name for name, value in values.items() if value["bundled"]]
    selected = sorted(values if selected is None else selected)
    if len(selected) != len(set(selected)) or set(selected) - values.keys():
        raise ValueError("Unknown or repeated plugin selection")
    frontend = output / "frontend/build-receipt.json"
    frontend_names = [name for name in selected if values[name]["frontend"]]
    nodes, records = {}, {"freeze": dict(status="BUILT", seconds=monotonic() - started, queueSeconds=0,
                                         exitCode=0, result=source)}

    def frontend_build(log):
        sdk_root = Path(sdk_input[1]["hostSource"]["exportRoot"])
        node = shutil.which("node")
        if node is None:
            raise ValueError("Node is required to compile plugin frontends")
        command = [node, str(consumer / "tooling/build_frontend.mjs"), "--sdk-root", str(sdk_root),
                   "--work-root", str(output / "frontend-work"), "--output", str(frontend.parent)]
        for name in frontend_names:
            command.extend(("--extension", name))
        with log.open("w", encoding="utf-8") as stream:
            subprocess.run(command, cwd=consumer, stdout=stream, stderr=subprocess.STDOUT, check=True)
        value = json.loads(frontend.read_bytes())
        return dict(receipt=str(frontend), reused=bool(value.get("reusedCompilation")))

    def compile_plugin(name, kind, log):
        owner = build_managed_slice if kind == "managed" else build_specialized_slice
        code, receipt = owner.build(consumer, SimpleNamespace(extension=name, sdk_receipt=sdk_receipt,
            output=output / "slices" / name), source=source, sdk_input=sdk_input)
        data = json.loads(receipt.read_bytes())
        log.write_bytes(Path(data["nativeLog"]).read_bytes())
        if code:
            raise subprocess.CalledProcessError(code, str(receipt))
        return dict(receipt=str(receipt), reused=bool(data.get("reusedCompilation")))

    def native_build(name, log):
        if name != "maa-framework":
            raise ValueError("Native producer is not registered")
        receipt = maa_runtime(consumer, output / "native" / name, offline_archive=maa_archive, release=release)
        log.write_text(str(receipt) + "\n", encoding="utf-8")
        return dict(receipt=str(receipt))

    def package_plugin(name, log):
        result = package(consumer, SimpleNamespace(
            build_receipt=Path(records[name + "-compile"]["result"]["receipt"]), sdk_receipt=sdk_receipt,
            frontend_receipt=frontend if values[name]["frontend"] else None,
            runtime_receipt=Path(records[name + "-native"]["result"]["receipt"]) if values[name]["native"] else None,
            output=output / "packages" / name), sdk_input=sdk_input, production=release)
        log.write_bytes(encode(result))
        return dict(extensionId=name, reused=result["reusedArchive"], **result)

    if frontend_names:
        nodes["frontend"] = (("freeze",), frontend_build)
    for name in selected:
        nodes[name + "-compile"] = (("freeze",), lambda log, name=name: compile_plugin(name, values[name]["kind"], log))
        dependencies = [name + "-compile"]
        if values[name]["frontend"]:
            dependencies.append("frontend")
        if values[name]["native"]:
            native = name + "-native"
            nodes[native] = (("freeze",), lambda log, name=name: native_build(name, log))
            dependencies.append(native)
        nodes[name + "-package"] = (tuple(dependencies), lambda log, name=name: package_plugin(name, log))
    execute_nodes(nodes, jobs, log_root, records)
    packages = [records[name + "-package"]["result"] for name in selected if "result" in records[name + "-package"]]
    report = dict(format="nexus.plugins.batch", version=1, status="PASS" if len(packages) == len(selected) else "FAIL",
                  source=source, sdkHostSource=sdk_input[1]["hostSource"], sdkReceipt=str(sdk_receipt),
                  sdkReceiptSha256=sha(sdk_input[0]), packages=packages, nodes=records, jobs=jobs,
                  wallSeconds=monotonic() - started, receipt=str(log_root / "batch-receipt.json"))
    immutable(Path(report["receipt"]), encode(report))
    (output / "batch-current.json").write_bytes(encode(report))
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--sdk-receipt", type=Path, required=True)
    parser.add_argument("--output", type=Path, required=True)
    parser.add_argument("--extension", action="append")
    parser.add_argument("--jobs", type=int, default=2)
    parser.add_argument("--git-commit")
    parser.add_argument("--maa-archive", type=Path)
    parser.add_argument("--release", action="store_true")
    args = parser.parse_args()
    report = batch(Path(__file__).resolve().parent.parent, args.output, args.sdk_receipt, args.extension,
                   jobs=args.jobs, git_commit=args.git_commit, maa_archive=args.maa_archive, release=args.release)
    print(json.dumps(dict(status=report["status"], receipt=report["receipt"])))
    return int(report["status"] != "PASS")


if __name__ == "__main__":
    raise SystemExit(main())
