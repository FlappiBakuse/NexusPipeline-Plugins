"""Compile and stage the declared source plugins for the local fast Host."""
import argparse
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
from hashlib import file_digest
import json
import os
from pathlib import Path, PurePosixPath
import re
import subprocess
from tempfile import TemporaryDirectory
from time import monotonic

from artifact_lock import artifact_lock
from build_inputs import declarations
from generate_adapter import assemble_adapter
from localization import locale_members, project_metadata, read_locales
from native_inputs import maa_runtime
from package_inputs import fixture_members
from source_snapshot import encode, external_directory, ordinary_path, replace_file, sha


RESERVED_MEMBER = re.compile(r"(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?", re.IGNORECASE)


def read(path):
    path = ordinary_path(path)
    return json.loads(path.read_bytes()) if path.is_file() else None


def unchanged(path, content):
    if not path.is_file():
        return False
    target = path.stat()
    if target.st_nlink != 1:
        return False
    if isinstance(content, Path):
        ordinary_path(content)
        source = content.stat()
        return (target.st_size, target.st_mtime_ns) == (source.st_size, source.st_mtime_ns)
    return path.read_bytes() == content


def publish(path, content):
    ordinary_path(path)
    if not unchanged(path, content):
        replace_file(path, content)


def member_directories(names):
    folders = set()
    for name in names:
        if not isinstance(name, str) or not re.fullmatch(r"[A-Za-z0-9_./-]+", name):
            raise ValueError("Invalid fast plugin ownership member path")
        path = PurePosixPath(name)
        if (not path.parts or path.is_absolute() or path.as_posix() != name or
                any(part == ".." or part.endswith(".") or RESERVED_MEMBER.fullmatch(part) for part in path.parts)):
            raise ValueError("Invalid fast plugin ownership member path: " + name)
        folders.update(parent.as_posix() for parent in path.parents if parent.parts)
    all_paths = [*names, *folders]
    if len(all_paths) != len({name.casefold() for name in all_paths}):
        raise ValueError("Colliding fast plugin ownership paths")
    return folders


def index_members(row):
    if not isinstance(row.get("members"), list):
        raise ValueError("Invalid fast plugin ownership members")
    members = {}
    for item in row["members"]:
        if not isinstance(item, dict) or item.keys() != {"path", "sizeBytes", "sha256"}:
            raise ValueError("Invalid fast plugin ownership member")
        name = item["path"]
        if (not isinstance(name, str) or name in members or type(item["sizeBytes"]) is not int or
                item["sizeBytes"] < 0 or not isinstance(item["sha256"], str) or not re.fullmatch(r"[0-9a-f]{64}", item["sha256"])):
            raise ValueError("Invalid fast plugin ownership member")
        members[name] = item
    if "manifest.json" not in members:
        raise ValueError("Fast plugin ownership index is missing a manifest")
    return members


def verify_plugin_inventory(directory, owned):
    folders = member_directories(owned)
    for path in directory.rglob("*"):
        ordinary_path(path)
        name = path.relative_to(directory).as_posix()
        if not (path.is_dir() and name in folders or path.is_file() and name in owned):
            raise ValueError("Fast plugin payload contains an unowned path: " + str(path))


def payload_ownership(directory):
    if not directory.exists() or (directory.is_dir() and not any(directory.iterdir())):
        return {}
    if not directory.is_dir():
        raise ValueError("Fast plugin payload requires an owned directory: " + str(directory))
    index = read(directory / "index.json")
    if (not isinstance(index, dict) or
            index.keys() != {"format", "version", "sdkVersion", "contractFingerprint", "extensions"} or
            index["format"] != "nexus.fast.plugins" or type(index["version"]) is not int or index["version"] != 1 or
            not isinstance(index["sdkVersion"], str) or not index["sdkVersion"] or
            not isinstance(index["contractFingerprint"], str) or not re.fullmatch(r"[0-9a-f]{64}", index["contractFingerprint"]) or
            not isinstance(index["extensions"], list)):
        raise ValueError("Nonempty fast plugin payload requires a valid ownership index: " + str(directory))
    owned = {}
    for row in index["extensions"]:
        name = row.get("extensionId") if isinstance(row, dict) else None
        if not isinstance(name, str) or not re.fullmatch(r"[a-z0-9]+(?:-[a-z0-9]+)*", name) or name in owned:
            raise ValueError("Invalid fast plugin ownership extension")
        owned[name] = index_members(row)
    member_directories(owned)
    for path in directory.iterdir():
        ordinary_path(path)
        if path.name == "index.json":
            continue
        if path.name not in owned or not path.is_dir():
            raise ValueError("Fast plugin payload contains an unowned path: " + str(path))
        verify_plugin_inventory(path, owned[path.name])
    return owned


def verify_owned_bytes(path, record):
    if not path.is_file() or record is None or path.stat().st_size != record["sizeBytes"]:
        raise ValueError("Fast plugin payload contains an unowned destination: " + str(path))
    with path.open("rb") as stream:
        if file_digest(stream, "sha256").hexdigest() != record["sha256"]:
            raise ValueError("Fast plugin ownership bytes changed: " + str(path))


def sync_plan(directory, files, owned):
    member_directories(files)
    remove, writes = [], {}
    for name in sorted(owned.keys() | files.keys()):
        path = ordinary_path(directory / name)
        content = files.get(name)
        if path.exists():
            verify_owned_bytes(path, owned.get(name))
            if name in owned and content is not None and unchanged(path, content):
                continue
        if content is None:
            remove.append(path)
        else:
            writes[name] = content
    return remove, writes


def sync(directory, remove, writes):
    for path in remove:
        path.unlink(missing_ok=True)
        for parent in path.parents:
            if parent == directory or not parent.is_dir() or any(parent.iterdir()):
                break
            parent.rmdir()
    for name, source in writes.items():
        replace_file(directory / name, source)


def preserve_changes(directory, plans, backups, rollback):
    for name, (remove, writes) in plans.items():
        for path in [*remove, *(directory / name / item for item in writes)]:
            if path.exists():
                backup = backups / path.relative_to(directory)
                backup.parent.mkdir(parents=True, exist_ok=True)
                os.link(path, backup)
                rollback.callback(restore, path, backup)
            elif path.relative_to(directory / name).as_posix() in writes:
                rollback.callback(sync, directory, [path], {})


def restore(path, backup):
    path.parent.mkdir(parents=True, exist_ok=True)
    backup.replace(path)


def member_records(directory, files, owned, writes):
    result = []
    for name in sorted(files):
        path = ordinary_path(directory / name)
        info = path.stat()
        digest = sha(path.read_bytes()) if name in writes else owned[name]["sha256"]
        result.append(dict(path=name, sizeBytes=info.st_size, sha256=digest, mtimeNs=info.st_mtime_ns))
    return result


def stamp(path):
    info = ordinary_path(path).stat()
    return [info.st_mtime_ns, info.st_size]


def signature(root, paths):
    return sha(encode([(path.relative_to(root).as_posix(), stamp(path)) for path in sorted(set(paths))]))


def run(command, cwd, log):
    log.parent.mkdir(parents=True, exist_ok=True)
    with log.open("wb") as stream:
        subprocess.run(command, cwd=cwd, stdout=stream, stderr=subprocess.STDOUT, check=True)


def managed(root, plugin, value, context, prior):
    folder = context.output / "managed" / plugin.name
    worker = value.get("execution")
    project = next(plugin.glob("*.csproj"))
    configuration = plugin / "build.json"
    worker_project = plugin / read(configuration)["workerProject"] if worker else None
    targets = context.output / "fast-sdk.targets"
    inputs = [*plugin.rglob("*.cs"), *plugin.rglob("*.csproj"), *root.glob("global.json"),
              *root.glob("NuGet.Config"), *root.glob("Directory.Build.*"), *plugin.glob("build.json")]
    key = sha(encode([signature(root, inputs), context.sdk_stamp, stamp(targets), context.dotnet]))
    binary = folder / ("worker" if worker else "entry")
    built = key != prior.get("managed") or not (binary / value["managed"]["entryAssembly"]).is_file()
    if built:
        run([context.dotnet, "build", str(ordinary_path(worker_project or project)), "-c", "Release", "--nologo",
             f"-m:{context.jobs}", "--output", str(binary), "-p:UseArtifactsOutput=true",
             f"-p:ArtifactsPath={folder / 'artifacts'}", f"-p:DirectoryBuildTargetsPath={targets}",
             f"-p:NexusFastSdkAssembly={context.sdk}"], root, folder / "build.log")
    entry_name = value["managed"]["entryAssembly"]
    files = {entry_name: binary / entry_name}
    if worker:
        files.update(("worker/" + path.name, path) for path in binary.iterdir()
                     if path.suffix in {".exe", ".dll"} or path.name.endswith((".deps.json", ".runtimeconfig.json")))
        if worker["workerEntry"] not in files:
            raise ValueError("Fast worker entry is missing: " + plugin.name)
    else:
        files.update((path.name, path) for path in binary.glob("*.dll") if path.name != "NexusPipeline.Extensibility.dll")
    return key, files, "BUILT" if built else "REUSED"


def adapter(root, plugin, entry, context, prior):
    includes = read(plugin / "adapter/sources.json")
    paths = [root / name if name.startswith("adapter-runtime/") else plugin / name for name in includes]
    paths.extend([plugin / "adapter/sources.json", plugin / "extension.json", *plugin.glob("locale.ts"),
                  root / "tooling/generate_adapter.py", root / "tooling/localization.py"])
    key = signature(root, paths)
    path = context.output / "adapters" / plugin.name / "adapter.js"
    built = key != prior.get("adapter") or not path.is_file()
    if built:
        publish(path, assemble_adapter(plugin)[0])
    return key, {entry: path}, "BUILT" if built else "REUSED"


def native(plugin, value, context):
    pin = read(plugin / "runtime.release.json")
    directory = context.output / "cache" / "maa" / pin["assetSha256"]
    receipt_path = directory / "runtime-receipt.json"
    receipt = read(receipt_path)
    declared = value["managed"]["nativeLibraries"]
    if receipt is None or any(not (directory / "runtime/bin" / Path(name).name).is_file() for name in declared):
        receipt = read(maa_runtime(plugin, directory, offline_archive=context.maa_archive, release=False))
    originals = {item["path"]: item for item in receipt["files"]}
    files = {name: directory / "runtime/bin" / Path(name).name for name in declared}
    lock = [dict(name=Path(name).name, sizeBytes=originals["bin/" + Path(name).name]["sizeBytes"],
                 sha256=originals["bin/" + Path(name).name]["sha256"]) for name in sorted(files)]
    files["runtime/win-x64/runtime-lock.json"] = encode(dict(format="nexus.maa.runtime-lock", version=1,
        runtimeVersion=pin["tag"].removeprefix("v"), files=lock))
    return files


def frontends(context, selected, previous):
    root, host = context.root, context.host
    work = context.output / "frontend"
    shared = [*host.joinpath("sdk/frontend/src").rglob("*.ts"),
              *host.joinpath("sdk/frontend/src").rglob("*.css")]
    common = [*root.joinpath("plugins/managed/frontend-ui/src").rglob("*")]
    shared_identity = [signature(host, shared), signature(root, [path for path in common if path.is_file()]),
                       "esbuild@0.25.12", stamp(Path(__file__)), stamp(Path(context.node))]
    keys = {}
    for name in selected:
        sources = root / "plugins/managed" / name / "frontend/src"
        inputs = [path for path in sources.rglob("*") if path.is_file()]
        keys[name] = sha(encode([signature(root, inputs), shared_identity]))
    entry_points = [str(root / "plugins/managed" / name / "frontend/src/index.ts") for name in selected
                    if keys[name] != previous.get(name) or not all(
                        (work / "bundle" / name / "frontend/src" / ("index." + suffix)).is_file() for suffix in ("js", "css"))]
    if not entry_points:
        return keys, 0, 0
    npm = Path(context.node).parent / "node_modules/npm/bin/npm-cli.js"
    compiler = work / "node_modules/esbuild/bin/esbuild"
    if not compiler.is_file():
        work.mkdir(parents=True, exist_ok=True)
        publish(work / "package.json", encode(dict(private=True, dependencies={"esbuild": "0.25.12"})))
        run([context.node, str(npm), "install", "--ignore-scripts", "--no-audit", "--no-fund"], work, work / "install.log")
    started = monotonic()
    run([context.node, str(compiler), *entry_points, "--bundle", "--format=esm", "--platform=browser", "--target=es2022",
         f"--outbase={root / 'plugins/managed'}", f"--outdir={work / 'bundle'}",
         f"--alias:@nexuspipeline/extension-sdk={host / 'sdk/frontend/src/index.ts'}"], root, work / "build.log")
    return keys, len(entry_points), monotonic() - started


def stage_plugin(item, context, identity, frontend_keys, previous):
    started = monotonic()
    name, declaration = item
    plugin = context.root / "plugins" / declaration["kind"] / name
    value = dict(format="nexus.extension.manifest", version=1, **identity, **read(plugin / "extension.json"))
    dictionaries, _ = read_locales(plugin, value)
    value = project_metadata(plugin, value, dictionaries=dictionaries)
    if value["extensionId"] != name:
        raise ValueError("Fast plugin identity differs from its directory")
    prior = previous.get(name, {})
    state = {}
    managed_status, adapter_status = "NOT_RUN", "NOT_RUN"
    files = {"manifest.json": encode(value), **locale_members(plugin, value, dictionaries=dictionaries), **fixture_members(plugin, kind=value["kind"])}
    if value.get("icon"):
        files[value["icon"]] = plugin / value["icon"]
    if declaration["kind"] == "managed":
        state["managed"], outputs, managed_status = managed(context.root, plugin, value, context, prior)
        files.update(outputs)
    if declaration["specialized"]:
        state["adapter"], outputs, adapter_status = adapter(context.root, plugin, value["specialized"]["adapterEntry"], context, prior)
        files.update(outputs)
    if declaration["native"]:
        files.update(native(plugin, value, context))
    if name in frontend_keys:
        for extension in ("js", "css"):
            files[f"frontend/main.{extension}"] = context.output / "frontend/bundle" / name / "frontend/src" / f"index.{extension}"
    return name, state, files, dict(seconds=monotonic() - started, managedBuild=managed_status, adapter=adapter_status)


def publish_payload(directory, compiled, owned, identity):
    current = {name for name, _, _, _ in compiled}
    member_directories(current)
    retired = sorted(owned.keys() - current)
    plans = {name: sync_plan(directory / name, files, owned.get(name, {})) for name, _, files, _ in compiled}
    retirement = {name: sync_plan(directory / name, {}, owned[name]) for name in retired}
    with TemporaryDirectory(dir=directory.parent, prefix=".fast-plugins-") as backups, ExitStack() as rollback:
        preserve_changes(directory, plans | retirement, Path(backups), rollback)
        apply_payload(directory, compiled, owned, identity, plans, retirement)
        rollback.pop_all()


def apply_payload(directory, compiled, owned, identity, plans, retirement):
    entries = []
    for name, state, files, report in compiled:
        started = monotonic()
        target = directory / name
        sync(target, *plans[name])
        state["members"] = member_records(target, files, owned.get(name, {}), plans[name][1])
        members = [{key: value for key, value in record.items() if key != "mtimeNs"} for record in state["members"]]
        entries.append(dict(extensionId=name, members=members))
        report["seconds"] += monotonic() - started
    for name in retirement:
        target = directory / name
        sync(target, *retirement[name])
        if target.is_dir():
            target.rmdir()
    publish(directory / "index.json", encode(dict(format="nexus.fast.plugins", version=1, **identity, extensions=entries)))


def build(context):
    context.root = Path(__file__).resolve().parents[1]
    context.output = external_directory(context.root, context.output)
    context.payload = external_directory(context.root, context.payload)
    if context.output.is_relative_to(context.payload) or context.payload.is_relative_to(context.output):
        raise ValueError("Fast plugin build and payload directories must be disjoint")
    with artifact_lock(context.output), artifact_lock(context.payload):
        build_slot(context)


def build_slot(context):
    started = monotonic()
    fingerprint = read(context.host / "contracts/fingerprint.json")
    identity = {key: fingerprint[key] for key in ("sdkVersion", "contractFingerprint")}
    sdk_lock = read(context.root / "contracts/sdk-source-lock.json")
    if any(sdk_lock[key] != value for key, value in identity.items()):
        raise ValueError("Fast plugin SDK fingerprint differs from its source lock")
    declared = declarations(context.root)
    front = [name for name, info in declared.items() if info["frontend"]]
    owned = payload_ownership(context.payload)
    context.sdk_stamp = stamp(context.sdk)
    publish(context.output / "fast-sdk.targets", b"""<Project>
  <ItemGroup>
    <PackageReference Remove="NexusPipeline.Extensibility" />
    <Reference Include="NexusPipeline.Extensibility" HintPath="$(NexusFastSdkAssembly)" />
  </ItemGroup>
</Project>
""")
    state_path = ordinary_path(context.output / "state.json")
    previous = read(state_path) or {}
    front_start = monotonic()
    frontend, rebuilt, bundle_seconds = frontends(context, front, previous.get("frontend", {}))
    frontend_time = monotonic() - front_start
    with ThreadPoolExecutor(max_workers=context.jobs) as pool:
        rows = list(pool.map(lambda item: stage_plugin(item, context, identity, frontend, previous.get("plugins", {})),
                             sorted(declared.items())))
    if payload_ownership(context.payload) != owned:
        raise ValueError("Fast plugin payload ownership changed during compilation")
    publish_payload(context.payload, rows, owned, identity)
    publish(state_path, encode(dict(frontend=frontend, plugins={row[0]: row[1] for row in rows})))
    publish(context.output / "summary.json", encode(dict(status="PASS", wallSeconds=monotonic() - started,
        frontend=dict(seconds=frontend_time, bundleSeconds=bundle_seconds, bundlesBuilt=rebuilt),
        plugins={row[0]: row[3] for row in rows})))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for field in ("host", "output", "payload", "sdk", "maa-archive"):
        parser.add_argument("--" + field, type=Path, required=field != "maa-archive")
    parser.add_argument("--jobs", type=int, default=min(os.cpu_count() or 2, 4))
    for tool in ("node", "dotnet"):
        parser.add_argument("--" + tool, required=True)
    context = parser.parse_args()
    os.environ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false"
    if context.jobs < 1:
        parser.error("--jobs must be positive")
    build(context)


if __name__ == "__main__":
    main()
