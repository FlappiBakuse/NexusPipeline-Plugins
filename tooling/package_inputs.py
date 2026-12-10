"""Bind package members to successful compiler, source and public SDK evidence."""
import json
from pathlib import Path
from release_candidate import parse
from sdk_inputs import verified_sdk
from source_snapshot import sha, ordinary_path
from localization import project_metadata, read_locales, locale_members


def package_error(reason, alternative):
    return ValueError(
        f"{reason}\n"
        f"  原因: {reason}\n"
        "  禁止绕过: 禁止手改回执、放宽打包白名单或私改发布产物 packages/ 和 catalog.json。\n"
        f"  替代方案: {alternative} 按插件声明为打包命令附上 --frontend-receipt 或 --runtime-receipt。\n"
        "  复验命令: python -B tooling/package_extension.py --build-receipt \"$buildReceipt\" "
        "--sdk-receipt \"$sdkReceipt\" --output \"$packageRoot\""
    )


def read_identity(value):
    path = ordinary_path(value["path"]).resolve(strict=True)
    data = path.read_bytes()
    if sha(data) != value["sha256"]:
        raise package_error("Package input differs from its compiler receipt: " + str(path),
                            "用同一源码快照重新生成编译回执和对应文件。")
    return data


def frozen_files(source):
    return parse(read_identity({"path": source["sourceManifestPath"], "sha256": source["sourceSnapshotHash"]}))["files"]


def inputs(root, build_receipt, sdk_receipt, frontend_receipt, runtime_receipt, *, sdk_input, production):
    for path in (build_receipt, sdk_receipt, frontend_receipt, runtime_receipt):
        if path is not None:
            ordinary_path(path)
    sdk_raw, sdk, _, _ = sdk_input or verified_sdk(root, sdk_receipt)
    build_raw = build_receipt.read_bytes()
    build = json.loads(build_raw)
    if build["status"] != "PASS" or build["sdkReceiptSha256"] != sha(sdk_raw) or build["contractFingerprint"] != sdk["contractFingerprint"]:
        raise package_error("Package compilation and SDK producer are not bound",
                            "使用同一个 Host SDK 消费者回执重新编译插件，再传给打包器。")
    source = build["source"]
    source_root = Path(source["exportRoot"])
    source_records = frozen_files(source)
    source_map = {record["path"]: record["sha256"] for record in source_records}
    manifest_bytes = read_identity(build["manifest"])
    manifest = json.loads(manifest_bytes)
    extension_id = manifest["extensionId"]
    if manifest["packageVersion"] != "0.5.0" or manifest["minHostVersion"] != "0.18.0" or manifest["sdkVersion"] != "0.1.0":
        raise package_error("Package differs from the fixed unreleased target",
                            "在 extension.json 恢复本轮固定的插件、Host 和 SDK 版本，再生成切片回执。")
    category = "managed" if manifest["kind"] == "managed-code" else "specialized"
    plugin = source_root / "plugins" / category / extension_id
    members = {"manifest.json": manifest_bytes}
    dictionaries, locale_records = read_locales(plugin, manifest)
    if project_metadata(plugin, manifest, dictionaries=dictionaries) != manifest:
        raise package_error("Packaged metadata differs from its locale source",
                            "从 locale.ts 重新生成插件元数据和切片回执。")
    if any(source_map.get((plugin / record['path']).relative_to(source_root).as_posix()) != record['sha256']
           for record in locale_records):
        raise package_error("Localization differs from its source snapshot",
                            "从包含当前 locale.ts 的同一源码快照重新构建切片。")
    members.update(locale_members(plugin, manifest, dictionaries=dictionaries))
    assets = fixture_members(plugin, kind=manifest["kind"])
    for name in ("README.md", "CHANGELOG.md", "CHANGELOG.en.md"):
        if (plugin / name).relative_to(source_root).as_posix() in source_map:
            assets[name] = plugin / name
    icon = manifest.get("icon")
    if icon:
        assets[icon] = plugin / icon
    for name, path in assets.items():
        members[name] = read_identity({"path": path, "sha256": source_map[path.relative_to(source_root).as_posix()]})
    if icon and (len(members[icon]) > 1048576 or not icon.endswith((".png", ".ico"))):
        raise package_error("Plugin icon is outside the bounded image contract",
                            "选择 extension.json 声明的 PNG 或 ICO，大小不超过 1 MiB。")
    if category == "managed":
        members[manifest["managed"]["entryAssembly"]] = read_identity(build["assembly"])
        if manifest.get("execution") is not None:
            worker = build.get("worker")
            if worker is None or worker["status"] != "PASS" or not worker.get("files"):
                raise package_error("Declared managed worker has no successful launch closure",
                                    "使用当前插件的 managed 切片重新生成 worker 启动闭包和 PASS 回执。")
            for item in worker["files"]:
                name = item["member"]
                if not name.startswith("worker/") or Path(name).name != name[7:] or name in members:
                    raise package_error("Managed worker package membership is invalid",
                                        "从 worker/ 打包普通文件，修正重复或非直接子路径成员。")
                members[name] = read_identity(item)
            if manifest["execution"]["workerEntry"] not in members:
                raise package_error("Declared worker entry is missing from the package",
                                    "将 execution.workerEntry 对齐切片实际产出的 worker/ 入口。")
    if manifest.get("specialized") is not None:
        members[manifest["specialized"]["adapterEntry"]] = read_identity(build["script"])
    if manifest.get("frontend") is not None:
        if frontend_receipt is None:
            raise package_error("Declared frontend requires compiled bundle evidence",
                                "运行 build_frontend.mjs 生成当前插件的 PASS 回执并传入 --frontend-receipt。")
        frontend = add_frontend(members, manifest, frontend_receipt, source_map, sdk)
    else:
        frontend = load_frontend(frontend_receipt) if frontend_receipt is not None else None
    runtime = None
    if manifest.get("managed", {}).get("nativeLibraries"):
        if runtime_receipt is None:
            raise package_error("Declared native libraries require verified runtime input evidence",
                                "使用本插件固定的原生运行时输入生成 PASS 回执并传入 --runtime-receipt。")
        from maa_runtime_package import runtime_members
        pin = plugin / "runtime.release.json"
        read_identity({"path": str(pin), "sha256": source_map[pin.relative_to(Path(source["exportRoot"])).as_posix()]})
        native, runtime = runtime_members(manifest, pin, runtime_receipt, production=production)
        if collisions := set(native).intersection(members):
            raise package_error("Runtime package members collide: " + ", ".join(sorted(collisions)),
                                "修复原生运行时与插件载荷的成员路径冲突，重新生成运行时回执。")
        members.update(native)
    elif runtime_receipt is not None:
        raise package_error("Runtime input was supplied without native declarations",
                            "只为声明 managed.nativeLibraries 的插件提供 --runtime-receipt。")
    if category == "specialized":
        allowed = {"manifest.json", manifest["specialized"]["adapterEntry"], "README.md", "CHANGELOG.md", "CHANGELOG.en.md"}
        allowed.update(manifest.get('localization', {}).get('locales', {}).values())
        if manifest.get('icon'): allowed.add(manifest['icon'])
        if any(key in manifest for key in ("managed", "execution", "frontend")) or set(members) - allowed:
            raise package_error("Data-specialized package contains undeclared or executable payload",
                                "仅打包 manifest、声明的适配器、语言及图标与 README/CHANGELOG，移除其他载荷。")
        for name, data in members.items():
            if name.endswith((".js", ".json")):
                text = data.decode("utf-8", errors="strict")
                if len(data) > 262144 or "\0" in text:
                    raise package_error("Data-specialized document exceeds the bounded input",
                                        "将适配器 JS 或 JSON 保持为无 NUL 的 UTF-8 普通文本，每项最多 256 KiB。")
                if name.endswith(".json"):
                    json.loads(text)
    policy_relative = "tooling/build-policy.json"
    policy = json.loads(read_identity({"path": source_root / policy_relative, "sha256": source_map[policy_relative]}))
    bundled = extension_id in policy["bundledExtensions"]
    frozen_frontend, frontend_hash = None, None
    if frontend:
        _, artifact_root, frontend_hash = frontend
        frozen_frontend = artifact_root / "runs" / (frontend_hash + ".json")
        if frozen_frontend != frontend_receipt:
            read_identity({"path": frozen_frontend, "sha256": frontend_hash})
    return manifest, members, {"bundledByDefault": bundled, "source": source, "sdkHostSource": sdk["hostSource"], "sdkReceiptSha256": sha(sdk_raw),
        "buildReceipt": str(build_receipt), "buildReceiptSha256": sha(build_raw), "contractFingerprint": sdk["contractFingerprint"],
        "frontendReceipt": str(frozen_frontend) if frozen_frontend else None,
        "frontendReceiptSha256": frontend_hash, "runtimeInput": runtime}


def fixture_members(plugin, *, kind):
    directory = ordinary_path(plugin / "debug-fixtures")
    if not directory.exists():
        return {}
    if kind != "managed-code":
        raise package_error("Debug fixtures require a managed plugin",
                            "将 debug-fixtures 放在声明为 managed-code 的插件源码中；专项数据包须遵守自身白名单。")
    result = {}
    for path in sorted(directory.rglob("*")):
        ordinary_path(path)
        if path.is_file():
            result[path.relative_to(plugin).as_posix()] = path
    if not {"debug-fixtures/light.json", "debug-fixtures/heavy.json"}.issubset(result):
        raise package_error("Debug fixtures must declare light and heavy envelopes",
                            "在 managed 插件源码中补齐 debug-fixtures/light.json 和 debug-fixtures/heavy.json。")
    return result


def add_frontend(members, manifest, receipt, source_map, sdk):
    data = load_frontend(receipt)
    frontend, artifact_root, _ = data
    if frontend["status"] != "PASS" or frontend["contractFingerprint"] != sdk["contractFingerprint"]:
        raise package_error("Frontend bundle identity differs from the compiled plugin",
                            "使用同一 Host SDK 指纹重新构建前后端并传入成功回执。")
    module = frontend.get('moduleInputs', {}).get(manifest['extensionId'])
    selected = module['source'] + [item for item in frontend['inputs'] if item['path'].startswith('tooling/')] \
        if module is not None else frontend["inputs"]
    for record in selected:
        if source_map.get(record["path"]) != record["sha256"]:
            raise package_error("Frontend and backend use different source snapshots",
                                "以同一个 Plugins 源码快照重新构建前后端。")
    host_map = {record["path"]: record["sha256"] for record in frozen_files(sdk["hostSource"])}
    sdk_inputs = module['sdk'] if module is not None else frontend["sdkSourceRecords"]
    if not sdk_inputs or any(host_map.get(record["path"]) != record["sha256"] for record in sdk_inputs):
        raise package_error("Frontend used SDK sources outside the packaged producer",
                            "用产生 --sdk-receipt 的同源 Host 根重新执行 build_frontend.mjs。")
    entry = manifest["frontend"]
    if entry["entry"] != "frontend/main.js" or entry["styles"] != ["frontend/main.css"] or entry["sdkVersion"] != "0.1.0":
        raise package_error("Unknown frontend asset declaration",
                            "将 extension.json 的前端入口和样式对齐 frontend/main.js 与 frontend/main.css。")
    artifacts = {record["path"]: record["sha256"] for record in frontend["artifacts"]}
    for name in ("main.js", "main.css"):
        relative = manifest["extensionId"] + "/" + name
        members["frontend/" + name] = read_identity({"path": str(artifact_root / relative), "sha256": artifacts[relative]})

    return data


def load_frontend(receipt):
    raw = receipt.read_bytes()
    value = json.loads(raw)
    root = ordinary_path(value["artifactRoot"]).resolve(strict=True)
    digest = sha(raw)
    expected = root / "runs" / (digest + ".json") if receipt.parent.name == "runs" else root / "build-receipt.json"
    if receipt.resolve(strict=True) != expected:
        raise package_error("Frontend receipt is outside its declared artifact root",
                            "传入 frontend 编译器输出根内的 build-receipt.json 或对应 runs/ 回执。")
    return value, root, digest
