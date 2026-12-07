"""Validate plugin packages and publish the stable distribution transaction."""
import base64
import hashlib
from io import BytesIO
import re
import stat
import zipfile
from localization import project_metadata
from package_inputs import frozen_files, inputs
from pathlib import Path
from plugin_release_plan import (
    ARTIFACT, CATALOG, EXTENSION, REPOSITORY, STATE, catalog_entries, catalog_order, distribution_cursor,
    object_json, retention, stable_path, version,
)
from release_candidate import member_path, parse, require, sha
from source_snapshot import ordinary_path


PREFIX = "repos/" + REPOSITORY
MAX_BLOB = 100 * 1024 ** 2


def blob_sha(data):
    return hashlib.sha1(b"blob " + str(len(data)).encode() + b"\0" + data).hexdigest()


def head(api):
    value = api.fetch(PREFIX + "/git/ref/heads/main")
    require(value.get("ref") == "refs/heads/main" and value.get("object", {}).get("type") == "commit",
            "Stable writer requires the official main commit reference")
    return sha(value["object"].get("sha"))


def commit(api, identity):
    value = api.fetch(PREFIX + "/git/commits/" + sha(identity))
    require(value.get("sha") == identity, "Git commit server identity differs")
    sha(value.get("tree", {}).get("sha"))
    return value


def tree(api, identity):
    value = api.fetch(PREFIX + "/git/trees/" + sha(identity) + "?recursive=1")
    require(value.get("sha") == identity and value.get("truncated") is False and
            type(value.get("tree")) is list and len(value["tree"]) <= 100000, "Git tree is missing or truncated")
    files, directories, names = {}, {}, set()
    for item in value["tree"]:
        require(type(item) is dict, "Git tree member is invalid")
        path = item.get("path")
        member_path(path)
        require(path.casefold() not in names, "Git tree paths collide")
        names.add(path.casefold())
        sha(item.get("sha"))
        if item.get("type") == "tree" and item.get("mode") == "040000":
            directories[path] = item["sha"]
        else:
            require(item.get("type") == "blob" and item.get("mode") in ("100644", "100755"),
                    "Stable Git input contains a link or submodule")
            files[path] = {key: item[key] for key in ("mode", "type", "sha")}
    return files, directories


def blob(api, identity, maximum):
    require(type(maximum) is int and 0 < maximum <= MAX_BLOB, "Git blob budget is invalid")
    value = api.request(PREFIX + "/git/blobs/" + sha(identity), limit=4 * ((maximum + 2) // 3) + 4096, method='GET', data=None, accept='application/vnd.github+json')
    require(value.get("sha") == identity and value.get("encoding") == "base64" and
            type(value.get("content")) is str and type(value.get("size")) is int and
            0 <= value["size"] <= maximum, "Git blob server facts differ")
    data = base64.b64decode("".join(value["content"].split()), validate=True)
    require(len(data) == value["size"] and blob_sha(data) == identity, "Git blob bytes differ from their identity")
    return data


def ancestor(api, older, newer):
    value = api.fetch(PREFIX + "/compare/" + sha(older) + "..." + sha(newer))
    require(value.get("status") in ("ahead", "identical") and
            value.get("base_commit", {}).get("sha") == older and
            value.get("merge_base_commit", {}).get("sha") == older, "Stable candidate source is superseded")


def published(path):
    return path in ("catalog.json", "metadata/catalog/stable.json", "metadata/releases/stable-state.json") or path.startswith("packages/")


METADATA = {CATALOG, STATE, "catalog.json"}


def identities(plan, channel):
    require(plan.get("format") == "nexus.plugins.release-plan" and type(plan.get("version")) is int and
            plan["version"] == 1 and plan.get("channel") == channel and channel in ("stable", "preview") and plan.get("status") == "PLANNED" and
            plan.get("publishable") is False, "Stable writer requires a planned stable release")
    current = plan.get("plugins")
    require(type(current) is dict, "Stable plugin declarations are missing")
    names = set()
    for artifact, item in current.items():
        require(ARTIFACT.fullmatch(artifact) and artifact.casefold() not in names and type(item) is dict and
                type(item.get("extensionId")) is str and EXTENSION.fullmatch(item["extensionId"]) and
                item.get("kind") in ("managed", "specialized") and type(item.get("frontend")) is bool,
                "Stable plugin identity is invalid")
        require(item.get("path") == f"plugins/{item['kind']}/{item['extensionId']}", "Stable source declaration path differs")
        version(item.get("version"))
        names.add(artifact.casefold())
    require(len({item["extensionId"] for item in current.values()}) == len(current), "Stable extension IDs are duplicated")
    for key in ("changed", "deleted", "requiresPackage", "managed", "removePackages", "removeArtifacts", "changedPaths"):
        values = plan.get(key)
        require(type(values) is list and all(type(value) is str for value in values) and values == sorted(set(values)),
                "Stable plan collection is noncanonical: " + key)
    selected = plan["requiresPackage"]
    require((plan["changed"] == selected if channel == "stable" else set(plan["changed"]) <= set(selected) and set(selected) == set(current)) and
            set(selected) <= current.keys() and
            set(plan["deleted"]).isdisjoint(current) and (selected or plan["deleted"]), "Stable package scope differs")
    require(plan["managed"] == [name for name in selected if current[name]["kind"] == "managed"], "Stable managed scope differs")
    require("base" in plan, "Plugin release plan lacks a baseline cursor")
    if plan["base"] is None:
        require(selected == plan["changed"] == sorted(current) and not (plan["changedPaths"] or plan["deleted"] or
                plan["removePackages"] or plan["removeArtifacts"]) and
                plan.get("reasons") == {name: ["new-plugin"] for name in selected}, "Plugin bootstrap plan differs")
    else:
        sha(plan["base"])
    return current, selected


def archive_bytes(path):
    with ordinary_path(path).open("rb") as stream:
        data = stream.read(MAX_BLOB + 1)
    require(len(data) <= MAX_BLOB, "Candidate archive exceeds its bound")
    return data


def package(data, fact, declaration, profile, *, expected_members=None):
    require(type(fact) is dict and set(fact) == {"path", "sha256", "sizeBytes", "manifestSha256", "sourceTree"} and
            re.fullmatch("[0-9a-f]{64}", str(fact.get("sha256"))) and
            re.fullmatch("[0-9a-f]{64}", str(fact.get("manifestSha256"))) and type(fact.get("sizeBytes")) is int and
            0 < fact["sizeBytes"] <= MAX_BLOB, "Stable PackageMetadata is invalid")
    require(profile in ("production", "test"), "Unknown package validation profile")
    if profile == "production" or fact["sourceTree"] is not None:
        sha(fact["sourceTree"])
    require(len(data) == fact["sizeBytes"] and hashlib.sha256(data).hexdigest() == fact["sha256"],
            "Candidate archive differs from its original receipt")
    with zipfile.ZipFile(BytesIO(data)) as archive:
        members = archive.infolist()
        paths = set(archive.namelist())
        names, total = set(), 0
        for item in members:
            member_path(item.filename)
            require(not item.is_dir() and not item.flag_bits & 1 and
                    stat.S_IFMT(item.external_attr >> 16) in (0, stat.S_IFREG) and item.filename.casefold() not in names,
                    "Stable package has unsafe or colliding members")
            names.add(item.filename.casefold())
            total += item.file_size
        require(0 < len(members) <= 8192 and total <= 2 * 1024 ** 3, "Stable package exceeds its bound")
        require(archive.getinfo("manifest.json").file_size <= 262144, "Stable manifest exceeds its bound")
        raw = archive.read("manifest.json")
        manifest = parse(raw)
        require(hashlib.sha256(raw).hexdigest() == fact["manifestSha256"] and
                manifest.get("format") == "nexus.extension.manifest" and type(manifest.get("version")) is int and
                manifest["version"] == 1 and manifest.get("extensionId") == declaration["extensionId"] and
                manifest.get("packageVersion") == declaration["version"] and manifest.get("sdkVersion") == "0.1.0" and
                manifest.get("minHostVersion") == "0.18.0" and manifest.get("kind") ==
                ("managed-code" if declaration["kind"] == "managed" else "data-specialized"), "Stable package manifest identity differs")
        specialized = declaration["kind"] == "specialized"
        if not specialized:
            require(manifest.get("managed") is not None, "Stable package managed declaration is invalid")
            for key, entry, members_key in (("managed", "entryAssembly", "nativeLibraries"),
                    ("frontend", "entry", "styles"), ("execution", "workerEntry", None), ("specialized", "adapterEntry", None)):
                section = manifest.get(key)
                if section is None:
                    continue
                require(type(section) is dict, "Stable package entry declaration is invalid")
                members_list = section.get(members_key, []) if members_key != "styles" else section.get("styles")
                require(type(members_list) is list and all(type(name) is str and name in paths for name in [section.get(entry), *members_list]),
                        "Stable package declared entry is missing")
            require("nexuspipeline.extensibility.dll" not in names, "Stable package contains the Host shared SDK at its root")
        else:
            entry = manifest.get("specialized", {}).get("adapterEntry")
            require(entry == "adapter/main.js" and not any(key in manifest for key in ("managed", "execution", "frontend")),
                    "Data-specialized package declares executable ownership")
            allowed = {"manifest.json", entry, "README.md", "CHANGELOG.md", "CHANGELOG.en.md"}
            allowed.update(manifest.get("localization", {}).get("locales", {}).values())
            require(paths <= allowed and entry in paths,
                    "Data-specialized package has an undeclared payload")
        if expected_members is not None:
            require(paths == expected_members.keys(), "Candidate package member receipt differs")
        for item in members:
            name = item.filename
            text = specialized and name.endswith((".json", ".js"))
            if text:
                require(item.file_size <= 262144, "Data-specialized document exceeds its bound")
            if text or expected_members is not None:
                content = raw if name == "manifest.json" else archive.read(item)
                if expected_members is not None:
                    require(content == expected_members[name], "Candidate package member changed")
                if text and name != "manifest.json":
                    require(b"\0" not in content, "Data-specialized document contains binary bytes")
                    content.decode("utf-8", errors="strict")
                    if name.endswith(".json"):
                        parse(content)
            elif name != "manifest.json":
                # Reading validates CRC without holding an expanded managed member in memory.
                with archive.open(item) as stream:
                    while stream.read(1024 * 1024):
                        pass
    return manifest


def candidate_payload(directory, verified, channel, metadata, package_path):
    candidate = verified["candidate"]
    provenance = verified["provenance"]
    require(candidate.get("kind") == provenance.get("kind") == channel and
            provenance.get("repository") == REPOSITORY, "Candidate owner differs")
    release = candidate["release"]
    require(type(release) is dict and set(release) == {"plan", "packageMetadata"}, "Candidate release fields differ")
    plan, facts = release["plan"], release["packageMetadata"]
    current, selected = identities(plan, channel)
    source = candidate["source"]
    require(plan.get("source") == source and source.get("sourceMode") == "git-commit" and
            all(source.get(key) == verified["source"][key] for key in ("sourceCommit", "sourceTree")),
            "Candidate source differs from the verified Git tree")
    require(type(facts) is dict and set(facts) == set(selected), "Candidate package facts differ from the selected scope")
    actual = {item["path"]: item for item in candidate["files"]}
    expected = set(metadata)
    manifests = {}
    for artifact in selected:
        fact = facts[artifact]
        require(type(fact) is dict, "Candidate package fact must be an object")
        name = package_path(artifact, current[artifact]["version"], fact)
        require(fact.get("path") == name, "Candidate package path differs from its declared identity")
        expected.add(name)
        require(name in actual and all(actual[name][key] == fact[key] for key in ("sha256", "sizeBytes")),
                "Candidate package bytes differ from PackageMetadata")
        manifest = package(archive_bytes(directory / name), fact, current[artifact], profile="production")
        require(manifest.get("artifactName") == artifact, "Candidate package artifact identity differs")
        manifests[artifact] = manifest
    require(actual.keys() == expected, "Candidate files differ from their whitelist")
    return plan, facts, current, actual, manifests


def read_payload(directory, verified):
    plan, facts, current, actual, manifests = candidate_payload(directory, verified, "stable", METADATA,
        lambda artifact, version, _: stable_path(artifact, version))
    require((directory / CATALOG).read_bytes() == (directory / "catalog.json").read_bytes(), "Stable catalog projection differs")
    catalog, state = parse((directory / CATALOG).read_bytes()), parse((directory / STATE).read_bytes())
    by_artifact = catalog_entries(catalog)
    require(type(catalog.get("generatedAt")) is str and catalog["generatedAt"] and
            type(state.get("schemaVersion")) is int and state["schemaVersion"] == 1 and
            state.get("sourceCommit") == plan["source"]["sourceCommit"] and type(state.get("released")) is dict,
            "Stable catalog or cursor contract differs")
    entries = catalog["plugins"]
    require(set(by_artifact) == set(current) and set(state["released"]) == set(current),
            "Stable catalog and state plugin sets differ")
    require(entries == catalog_order(entries),
            "Stable catalog ordering is noncanonical")
    return plan, facts, by_artifact, state, actual, manifests


def source_records(source):
    files = frozen_files(source)
    require(type(files) is list and len(files) == source["fileCount"], "Candidate source manifest is incomplete")
    records = {item["path"]: item for item in files}
    require(len(records) == len(files), "Candidate source manifest has duplicate members")
    exported = ordinary_path(source["exportRoot"]).resolve(strict=True)
    return exported, records


def sdk_producer(receipt, build_receipt, partner, profile):
    raw = ordinary_path(receipt).read_bytes()
    sdk = parse(raw)
    build_raw = ordinary_path(build_receipt).read_bytes()
    build = parse(build_raw)
    require(sdk.get("status") == "PASS" and hashlib.sha256(build_raw).hexdigest() == sdk.get("hostBuildReceiptSha256") and
            build.get("exitCode") == 0 and build.get("profile") == profile and
            "NexusPipeline.Extensibility" in build.get("componentInputs", {}).get("projectNames", []),
            "Candidate SDK requires a successful matching-profile Host build")
    require(build.get("source") == sdk.get("hostSource") and
            sdk["hostSource"]["sourceSnapshotHash"] == partner["sourceSnapshotHash"], "Candidate SDK producer differs from fixed Host source")
    if profile == "production":
        require(partner.get("sourceMode") == "git-commit" and
                all(partner[key] and sdk["hostSource"].get(key) == partner[key]
                    for key in ("sourceMode", "sourceCommit", "sourceTree", "sourceSnapshotHash")),
                "Production SDK producer requires the fixed Host Git identity")
    source_records(sdk["hostSource"])
    return raw, sdk, {"profile": profile, "sdkReceiptSha256": hashlib.sha256(raw).hexdigest(),
                      "hostBuildReceiptSha256": hashlib.sha256(build_raw).hexdigest(), "packages": {}}


def candidate_package(root, original, declaration, raw, value, sdk_receipt, sdk_raw, sdk, original_records, profile):
    require(value.get("status") == "PASS" and value.get("extensionId") == declaration["extensionId"] and
            value.get("packageVersion") == declaration["version"] and value.get("sdkReceiptSha256") == hashlib.sha256(sdk_raw).hexdigest() and
            value.get("sdkHostSource") == sdk["hostSource"] and value.get("contractFingerprint") == sdk["contractFingerprint"],
            "Candidate package receipt differs from its fixed SDK or plugin")
    exported, records = source_records(value["source"])
    exclude = lambda name: name == "contracts/sdk-source-lock.json"
    require({name: item for name, item in records.items() if not exclude(name)} ==
            {name: item for name, item in original_records.items() if not exclude(name)}, "Candidate package uses different source inputs")
    if profile == "production":
        origin = value["source"].get("originalSource", {})
        require(original.get("sourceMode") == "git-commit" and all(
            origin.get(key) == original[key] for key in
            ("sourceMode", "sourceCommit", "sourceTree", "sourceSnapshotHash", "fileCount")),
            "Production package requires the original Plugins Git identity")
        source_manifest = ordinary_path(origin["sourceManifestPath"]).read_bytes()
        require(hashlib.sha256(source_manifest).hexdigest() == original["sourceSnapshotHash"] and
                parse(source_manifest)["files"] == list(original_records.values()),
                "Production package original source manifest differs from the fixed Git inputs")
    frontend = ordinary_path(value["frontendReceipt"]) if value.get("frontendReceipt") else None
    runtime = ordinary_path(value["runtimeInput"]["inputReceipt"]) if value.get("runtimeInput") else None
    compiled, expected_members, binding = inputs(exported, ordinary_path(value["buildReceipt"]), sdk_receipt,
                                                  frontend, runtime, production=profile == "production", sdk_input=None)
    require(all(value.get(key) == item for key, item in binding.items()), "Candidate package input receipts differ from the original producer")
    data = archive_bytes(value["artifact"]["path"])
    manifest = parse(ordinary_path(exported / declaration["path"] / "extension.json").read_bytes())
    expected = project_metadata(root / declaration["path"], {"format": "nexus.extension.manifest", "version": 1,
        "sdkVersion": "0.1.0", "contractFingerprint": sdk["contractFingerprint"], **manifest})
    actual_source = parse((root / declaration["path"] / "extension.json").read_bytes())
    require(manifest == actual_source and compiled == expected, "Candidate package declaration differs from original source")
    artifact = expected["artifactName"]
    source_commit = original["sourceCommit"]
    source_tree = None
    if source_commit:
        from git_source import git
        source_tree = git(root, "rev-parse", source_commit + ":" + declaration["path"], data=None).decode().strip()
        require(object_json(root, source_commit, declaration["path"] + "/extension.json") == manifest,
                "Candidate declaration differs from its fixed Git source")
    fact = {"path": stable_path(artifact, expected["packageVersion"]),
            "sha256": value["artifact"]["sha256"], "sizeBytes": value["artifact"]["sizeBytes"],
            "manifestSha256": value["manifestSha256"], "sourceTree": source_tree}
    members = {item["path"]: item for item in value["members"]}
    require(len(members) == len(value["members"]) and members.keys() == expected_members.keys(),
            "Candidate package member receipt differs")
    require(all(len(content) == members[name]["sizeBytes"] and hashlib.sha256(content).hexdigest() == members[name]["sha256"]
                for name, content in expected_members.items()), "Candidate package member receipt differs")
    require(package(data, fact, declaration, profile, expected_members=expected_members) == expected,
            "Candidate package metadata differs from original localization")
    return artifact, fact, expected, data, {"receiptSha256": hashlib.sha256(raw).hexdigest(),
        "buildReceiptSha256": value["buildReceiptSha256"], "sourceSnapshotHash": value["source"]["sourceSnapshotHash"],
        "sdkReceiptSha256": value["sdkReceiptSha256"], "contractFingerprint": value["contractFingerprint"]}


DECLARATION_KEYS = ("extensionId", "artifactName", "packageVersion", "kind", "minHostVersion", "capabilities",
                    "permissions", "managed", "specialized", "execution", "frontend", "localization",
                    "displayName", "gameName", "summary", "author", "tags")


def source_manifests(api, files, directories, plan, facts, manifests):
    declared = {path for path in files if path.startswith(("plugins/managed/", "plugins/specialized/")) and
                path.count("/") == 3 and path.endswith("/extension.json")}
    require(declared == {item["path"] + "/extension.json" for item in plan["plugins"].values()},
            "Plan omits or adds a source plugin")
    for artifact, declaration in plan["plugins"].items():
        path = declaration["path"]
        source = parse(blob(api, files[path + "/extension.json"]["sha"], 262144))
        expected = dict(extensionId=declaration["extensionId"], artifactName=artifact, packageVersion=declaration["version"],
                        kind="managed-code" if declaration["kind"] == "managed" else "data-specialized")
        require(all(source.get(key) == value for key, value in expected.items()) and
                (source.get("frontend") is not None) == declaration["frontend"], "Declaration differs from fixed source")
        if artifact in facts:
            require(facts[artifact]["sourceTree"] == directories.get(path), "Package source tree differs")
            for key in DECLARATION_KEYS:
                require(source.get(key) == manifests[artifact].get(key), "Manifest differs from fixed source: " + key)


def check_metadata(api, files, source_files, directories, payload):
    plan, facts, entries, state, _, manifests = payload
    require(METADATA <= files.keys(), "Published baseline lacks catalog or state")
    baseline = plan["distribution"]
    require(files[CATALOG]["sha"] == baseline["catalogBlob"] and files[STATE]["sha"] == baseline["stateBlob"],
            "Stable baseline metadata identity differs")
    require(files[CATALOG]["sha"] == files["catalog.json"]["sha"], "Published catalog projection differs")
    catalog = parse(blob(api, files[CATALOG]["sha"], maximum=8 * 1024 ** 2))
    previous = catalog_entries(catalog)
    old_state = parse(blob(api, files[STATE]["sha"], maximum=8 * 1024 ** 2))
    require(distribution_cursor(catalog, previous, old_state, files) == plan["base"], "Stable published cursor differs")
    current = plan["plugins"]
    source_manifests(api, source_files, directories, plan, facts, manifests)
    require(plan["deleted"] == sorted(set(previous) - set(current)), "Stable deleted artifact scope differs")
    require(plan["removeArtifacts"] == ["packages/" + name for name in plan["deleted"]], "Stable artifact deletion differs")
    removals = sorted(path for name in plan["requiresPackage"] for path in retention(files, name, current[name]["version"]))
    require(plan["removePackages"] == removals, "Stable package retention differs")
    require(set(plan.get("reasons", {})) == set(facts), "Stable change reasons differ from its package scope")
    for artifact, declaration in current.items():
        old = previous.get(artifact)
        require(old is None or version(declaration["version"]) >= version(old["version"]), "Stable source version regresses")
        if artifact not in facts:
            require(old is not None and entries[artifact] == old and state["released"][artifact] == old_state["released"][artifact],
                    "Stable candidate changes an unselected entry")
            continue
        fact, manifest = facts[artifact], manifests[artifact]
        require(old is None or version(declaration["version"]) > version(old["version"]), "Changed stable package requires a newer version")
        record = {"artifactName": artifact, "name": declaration["extensionId"], "version": declaration["version"],
                  "sha256": fact["sha256"], "sizeBytes": fact["sizeBytes"], "sourceTree": fact["sourceTree"]}
        require(state["released"][artifact] == record and all(entries[artifact].get(key) == record[key] for key in
                ("artifactName", "name", "version", "sha256", "sizeBytes")), "Stable catalog, state and PackageMetadata disagree")
        entry = entries[artifact]
        require(entry.get("kind") == manifest["kind"] and entry.get("minHostVersion") == manifest["minHostVersion"] and
                entry.get("sdkVersion") == manifest["sdkVersion"] and entry.get("manifestSha256") == fact["manifestSha256"] and
                entry.get("packageUrl") == "https://raw.githubusercontent.com/" + REPOSITORY + "/main/" + fact["path"],
                "Stable catalog package binding differs")
        for key, value in manifest.get("metadata", {}).items():
            require(entry.get("metadata", {}).get(key) == value, "Stable catalog presentation differs from its package")
    for artifact, entry in previous.items():
        record = old_state["released"][artifact]
        require(type(record) is dict and all(record.get(key) == entry.get(key) for key in
                ("artifactName", "name", "version", "sha256", "sizeBytes")), "Published package facts disagree")
        require(stable_path(artifact, entry["version"]) in files, "Published current package is missing")
        if artifact in plan["deleted"]:
            retention(files, artifact, entry["version"])


def expected_tree(files, replacements, plan):
    result = dict(files)
    for name in plan["removePackages"]:
        require(name in result, "Stable retention target is missing")
        del result[name]
    for directory in plan["removeArtifacts"]:
        for name in list(result):
            if name.startswith(directory + "/"):
                del result[name]
    for name, data in replacements.items():
        result[name] = {"mode": "100644", "type": "blob", "sha": blob_sha(data)}
    return result


def publish_stable(api, directory, verified, publish):
    payload = read_payload(directory, verified)
    plan, _, _, _, actual, _ = payload
    source = sha(verified["source"]["sourceCommit"])
    baseline = plan["distribution"]
    require(type(baseline) is dict and set(baseline) == {"commit", "tree", "catalogBlob", "stateBlob"},
            "Stable distribution snapshot differs")
    fixed = commit(api, sha(baseline["commit"]))
    require(fixed["tree"]["sha"] == baseline["tree"], "Stable distribution tree differs")
    base_files, _ = tree(api, fixed["tree"]["sha"])
    source_files, source_directories = tree(api, sha(verified["source"]["sourceTree"]))
    check_metadata(api, base_files, source_files, source_directories, payload)
    if plan["base"] is not None:
        ancestor(api, plan["base"], baseline["commit"])
        ancestor(api, plan["base"], source)
        cursor = commit(api, plan["base"])
        cursor_files, _ = tree(api, cursor["tree"]["sha"])
        paths = sorted(name for name in cursor_files.keys() | source_files.keys() if cursor_files.get(name) != source_files.get(name))
        require(paths == plan["changedPaths"], "Stable cumulative source paths differ")
    replacements = {name: (directory / name).read_bytes() for name in actual}
    for name, data in replacements.items():
        require(len(data) == actual[name]["sizeBytes"] and hashlib.sha256(data).hexdigest() == actual[name]["sha256"],
                "Stable candidate changed before writing")
    current = head(api)
    ancestor(api, source, current)
    current_commit = commit(api, current)
    current_files, _ = tree(api, current_commit["tree"]["sha"])
    expected = expected_tree(base_files, replacements, plan)
    expected_published = {name: value for name, value in expected.items() if published(name)}
    current_published = {name: value for name, value in current_files.items() if published(name)}
    result = {"status": "VERIFIED_NOT_PUBLISHED", "remoteWritten": False, "sourceCommit": source, "parent": current}
    if current_published == expected_published:
        return {**result, "status": "ALREADY_PUBLISHED", "publishedCommit": current, "idempotent": True}
    require(current_published == {name: value for name, value in base_files.items() if published(name)},
            "Stable distribution baseline is stale; create a new candidate")
    require({name: value for name, value in current_files.items() if not published(name)} ==
            {name: value for name, value in source_files.items() if not published(name)}, "Stable candidate is superseded by newer source")
    for name, data in replacements.items():
        if name.startswith("packages/") and name in current_files:
            require(current_files[name]["sha"] == blob_sha(data), "Same-version stable package bytes are immutable")
    if not publish:
        return result
    expected = expected_tree(current_files, replacements, plan)
    created_sha, changed_paths = publish_tree(api, current, current_commit["tree"]["sha"], current_files,
                                               expected, replacements, "Publish plugin stable packages from " + source)
    readback = []
    for name in sorted(replacements):
        data = blob(api, expected[name]["sha"], max(1, actual[name]["sizeBytes"]))
        require(len(data) == actual[name]["sizeBytes"] and hashlib.sha256(data).hexdigest() == actual[name]["sha256"],
                "Published stable file readback differs")
        readback.append(actual[name])
    require(head(api) == created_sha, "Stable main changed during publication readback")
    return {**result, "status": "PUBLISHED", "remoteWritten": True, "publishedCommit": created_sha,
            "changedPaths": changed_paths, "files": readback}


def publish_tree(api, current, current_tree, current_files, expected, replacements, message):
    changes = []
    uploaded = set()
    for name in sorted(current_files.keys() | expected.keys()):
        if current_files.get(name) == expected.get(name):
            continue
        require(published(name), "Stable writer attempted an unowned path")
        item = expected.get(name)
        if name in replacements and item["sha"] not in uploaded:
            record = api.request(PREFIX + "/git/blobs", "POST", {"encoding": "base64",
                "content": base64.b64encode(replacements[name]).decode("ascii")}, accept='application/vnd.github+json', limit=8388608)
            require(record.get("sha") == item["sha"], "Uploaded Git blob identity differs")
            uploaded.add(item["sha"])
        changes.append({"path": name, "mode": "100644", "type": "blob", "sha": item["sha"] if item else None})
    require(changes, "Stable writer refuses an empty commit")
    prepared = api.request(PREFIX + "/git/trees", "POST", {"base_tree": current_tree, "tree": changes}, accept='application/vnd.github+json', limit=8388608)
    prepared_tree = sha(prepared.get("sha"))
    require(tree(api, prepared_tree)[0] == expected, "Prepared stable tree exceeds its exact whitelist")
    created = api.request(PREFIX + "/git/commits", "POST", {"message": message, "tree": prepared_tree, "parents": [current]}, accept='application/vnd.github+json', limit=8388608)
    created_sha = sha(created.get("sha"))
    prepared_commit = commit(api, created_sha)
    require(prepared_commit["tree"]["sha"] == prepared_tree and
            [item.get("sha") for item in prepared_commit.get("parents", [])] == [current], "Prepared stable commit identity differs")
    require(head(api) == current, "Stable main advanced before the atomic update")
    updated = api.request(PREFIX + "/git/refs/heads/main", "PATCH", {"sha": created_sha, "force": False}, accept='application/vnd.github+json', limit=8388608)
    require(updated.get("object", {}).get("sha") == created_sha and head(api) == created_sha,
            "Stable main did not reach its prepared commit")
    return created_sha, [item["path"] for item in changes]
