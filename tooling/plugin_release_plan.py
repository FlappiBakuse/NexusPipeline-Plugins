"""Plan plugin releases against the pinned source and stable distribution."""
import argparse
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from ci_plan import source_identity
from copy import deepcopy
from datetime import date, datetime, timezone
from git_source import git
from pathlib import Path, PurePosixPath
from release_candidate import parse, require, sha
from source_snapshot import external_directory, ordinary_path


REPOSITORY = "FlappiBakuse/NexusPipeline-Plugins"
CATALOG = "metadata/catalog/stable.json"
STATE = "metadata/releases/stable-state.json"
ARTIFACT = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]{0,79}")
EXTENSION = re.compile(r"[a-z][a-z0-9]*(?:-[a-z0-9]+)*")
SEMVER = re.compile(r"(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(?:-(beta|rc)\.(0|[1-9][0-9]*))?")


def version(value):
    match = SEMVER.fullmatch(value) if isinstance(value, str) else None
    require(match is not None, "Release versions require canonical stable, beta.N or rc.N SemVer")
    major, minor, patch, stage, ordinal = match.groups()
    return int(major), int(minor), int(patch), {"beta": 0, "rc": 1, None: 2}[stage], int(ordinal or 0)


def tree_files(root, commit, prefix):
    arguments = ["ls-tree", "-r", "-z", "--full-tree", sha(commit)]
    if prefix:
        arguments += ["--", prefix]
    result = {}
    for row in git(root, *arguments, data=None).split(b"\0"):
        if not row:
            continue
        metadata, path = row.split(b"\t", 1)
        mode, kind, identity = metadata.decode().split()
        name = path.decode("utf-8")
        require(mode in ("100644", "100755") and kind == "blob", "Release inputs require ordinary Git files")
        result[name] = identity
    return result


def object_json(root, commit, path):
    return parse(git(root, "show", sha(commit) + ":" + path, data=None))


def ancestor(root, older, newer):
    result = subprocess.run(["git", "-C", str(root), "merge-base", "--is-ancestor", sha(older), sha(newer)],
                            capture_output=True)
    require(result.returncode == 0, "Published source cursor must precede the candidate and distribution snapshots")


def catalog_entries(catalog):
    require(type(catalog.get("schemaVersion")) is int and catalog["schemaVersion"] == 1 and
            catalog.get("repository") == REPOSITORY and
            isinstance(catalog.get("plugins"), list), "Published catalog contract is invalid")
    entries, names = {}, set()
    for entry in catalog["plugins"]:
        require(isinstance(entry, dict), "Published catalog entry must be an object")
        artifact = entry.get("artifactName")
        require(isinstance(artifact, str) and ARTIFACT.fullmatch(artifact) and artifact.casefold() not in names,
                "Published artifact identity is missing or duplicated")
        entries[artifact] = entry
        names.add(artifact.casefold())
    return entries


def distribution_cursor(catalog, entries, state, files):
    require(type(state.get("schemaVersion")) is int and state["schemaVersion"] == 1 and
            "sourceCommit" in state and isinstance(state.get("released"), dict) and
            set(entries) == set(state["released"]), "Published catalog and state plugin sets differ or are invalid")
    cursor = state["sourceCommit"]
    if cursor is None:
        require(not entries and "generatedAt" in catalog and catalog["generatedAt"] is None and
                not any(path.startswith("packages/") for path in files), "Stable bootstrap baseline must be empty")
        return None
    require(type(catalog.get("generatedAt")) is str and catalog["generatedAt"], "Published catalog timestamp is missing")
    return sha(cursor)


def catalog_order(entries):
    return sorted(entries, key=lambda entry: (entry.get("kind") != "managed-code", entry.get("name", "")))


def stable_path(artifact, package_version):
    return f"packages/{artifact}/{artifact}-{package_version}.zip"


def distribution(root, commit):
    files = tree_files(root, commit, prefix=None)
    require({CATALOG, STATE, "catalog.json"} <= files.keys(), "Distribution snapshot lacks canonical catalog, projection or state")
    require(files[CATALOG] == files["catalog.json"], "Published catalog projection differs from its authority")
    catalog, state = object_json(root, commit, CATALOG), object_json(root, commit, STATE)
    entries = catalog_entries(catalog)
    cursor = distribution_cursor(catalog, entries, state, files)
    for artifact, record in state["released"].items():
        entry = entries[artifact]
        require(isinstance(record, dict) and all(record.get(key) == entry.get(key) for key in
                ("artifactName", "name", "version", "sha256", "sizeBytes")), "Published package facts disagree")
        require(record["artifactName"] == artifact and EXTENSION.fullmatch(str(record.get("name"))) and
                re.fullmatch("[0-9a-f]{64}", str(record.get("sha256"))) and type(record.get("sizeBytes")) is int and
                record["sizeBytes"] > 0, "Published package identity is invalid")
        version(record["version"])
        sha(record.get("sourceTree"))
        require(stable_path(artifact, record["version"]) in files, "Published package path is missing")
    if cursor is not None:
        ancestor(root, cursor, commit)
    return {"commit": commit, "tree": git(root, "rev-parse", commit + "^{tree}", data=None).decode().strip(),
            "catalogBlob": files[CATALOG], "stateBlob": files[STATE]}, state, files


def previous_plugins(root, cursor):
    result, names, identities = {}, set(), set()
    for path in tree_files(root, cursor, "plugins"):
        parts = PurePosixPath(path).parts
        if len(parts) != 4 or parts[1] not in ("managed", "specialized") or parts[3] != "extension.json":
            continue
        manifest = object_json(root, cursor, path)
        identity = manifest.get("extensionId")
        artifact = manifest.get("artifactName")
        require(EXTENSION.fullmatch(str(identity)) and ARTIFACT.fullmatch(str(artifact)) and
                artifact.casefold() not in names and identity not in identities,
                "Published source identities are ambiguous")
        result[artifact] = {"extensionId": identity, "path": "/".join(parts[:3])}
        names.add(artifact.casefold())
        identities.add(identity)
    return result


def changed_paths(root, cursor, commit):
    arguments = ["diff", "--name-only", "--no-renames", "-z", sha(cursor)]
    if commit:
        arguments.append(sha(commit))
    data = git(root, *arguments, data=None)
    if commit is None:
        data += git(root, "ls-files", "--others", "--exclude-standard", "-z", data=None)
    return sorted(set(data.decode("utf-8").split("\0")) - {""})


def project_signature(data):
    root = ET.fromstring(data)
    result = []
    for node in root.iter():
        if node.tag in ("Project", "PropertyGroup", "ItemGroup") and not node.attrib:
            continue
        attributes = dict(node.attrib)
        if node.tag == "ProjectReference" and "Include" in attributes:
            attributes["Include"] = attributes["Include"].replace("\\", "/").rsplit("/", 1)[-1]
        result.append((node.tag, sorted(attributes.items()), (node.text or "").strip()))
    return result


def payload_change(root, cursor, commit, path, previous, current):
    relative = path[len(current["path"]) + 1:] if path.startswith(current["path"] + "/") else path[len(previous["path"]) + 1:]
    if "tests" in PurePosixPath(relative).parts or relative.endswith((".sln", ".slnx")):
        return False
    if not relative.endswith((".csproj", ".fsproj", ".vbproj")):
        return True
    try:
        before = git(root, "show", cursor + ":" + previous["path"] + "/" + relative, data=None)
        after = git(root, "show", commit + ":" + path, data=None) if commit else (root / path).read_bytes()
        return project_signature(before) != project_signature(after)
    except (OSError, subprocess.CalledProcessError, ET.ParseError):
        return True


def changelog(path, current, production):
    require(path.is_file(), "Current package changelog is missing: " + str(path))
    raw = path.read_bytes()
    require(len(raw) <= 65536, "Package changelog exceeds its bound")
    selected, entries, released, count = False, [], None, 0
    for line in raw.decode("utf-8").splitlines():
        if line.startswith("## "):
            match = re.fullmatch(r"## (\S+)(?: - (\d{4}-\d{2}-\d{2}))?", line)
            require(match is not None, "Package changelog heading is noncanonical")
            value, declared = match.groups()
            version(value)
            selected = value == current
            if declared:
                require(date.fromisoformat(declared).isoformat() == declared, "Package release date is invalid")
            if selected:
                count += 1
                released = declared
        elif selected and line.startswith("- "):
            text = line[2:].strip()
            require(0 < len(text) <= 512 and "<" not in text and ">" not in text, "Package release note is invalid")
            entries.append(text)
    require(count == 1 and 0 < len(entries) <= 32, "Package changelog must contain one nonempty current release")
    require(not production or released is not None, "Production candidate requires the authored current release date: " + str(path))
    return {"version": current, "date": released, "items": entries}


def history(head, previous):
    values = [head, *[deepcopy(item) for item in previous if item["version"] != head["version"]]]
    values.sort(key=lambda item: version(item["version"]), reverse=True)
    require(values[0]["version"] == head["version"], "Published release notes contain a newer version")
    return values[:3]


def published_time(value):
    if value is None:
        return None
    require(type(value) is str, "Published date must be a string or null")
    if len(value) == 10:
        require(date.fromisoformat(value).isoformat() == value, "Published day is noncanonical")
        return value + "T00:00:00Z"
    instant = datetime.fromisoformat(value)
    require(instant.utcoffset() is not None, "Published timestamp requires a timezone")
    return instant.astimezone(timezone.utc).isoformat().replace("+00:00", "Z")


def catalog_entry(root, declaration, manifest, fact, previous, production):
    current = manifest["packageVersion"]
    plugin = root / declaration["path"]
    head = changelog(plugin / "CHANGELOG.md", current, production)
    previous = previous or {}
    metadata = deepcopy(manifest.get("metadata", {}))
    created = previous.get("metadata", {}).get("createdAt") or previous.get("createdAt")
    if not previous:
        created = head["date"]
    if metadata:
        metadata["createdAt"] = published_time(created)
        metadata["updatedAt"] = published_time(head["date"])
    entry = {"name": manifest["extensionId"], "artifactName": manifest["artifactName"], "version": current,
        "displayName": manifest["displayName"], "gameName": manifest.get("gameName", ""), "description": manifest.get("summary", ""),
        "authors": [{"name": manifest["author"]}] if manifest.get("author") else [], "tags": manifest.get("tags", []),
        "homepage": "https://github.com/" + REPOSITORY + "/tree/main/" + declaration["path"],
        "updatedAt": head["date"], "createdAt": published_time(created)[:10] if created else None, "hasReadme": (plugin / "README.md").is_file(),
        "kind": manifest["kind"], "apiVersion": ".".join(manifest["sdkVersion"].split(".")[:2]), "sdkVersion": manifest["sdkVersion"],
        "minHostVersion": manifest["minHostVersion"], "capabilities": sorted(manifest["capabilities"]),
        "packageUrl": "https://raw.githubusercontent.com/" + REPOSITORY + "/main/" + fact["path"],
        "sha256": fact["sha256"], "sizeBytes": fact["sizeBytes"], "manifestSha256": fact["manifestSha256"],
        "changelog": history(head, previous.get("changelog", []))}
    if metadata:
        entry["metadata"] = metadata
        localized = {}
        for locale, value in metadata["locales"].items():
            notes = head
            if locale == "en-US":
                notes = changelog(plugin / "CHANGELOG.en.md", current, production)
                require(notes["date"] == head["date"], "Localized current release dates differ")
            localized[locale] = {"displayName": value["displayName"], "gameName": value["gameName"], "description": value["summary"],
                "tags": metadata["tags"], "changelog": history(notes, previous.get("locales", {}).get(locale, {}).get("changelog", []))}
        entry["locales"] = localized
    return entry


def declarations(root):
    result, names, identities = {}, set(), set()
    paths = [*root.glob("plugins/managed/*/extension.json"), *root.glob("plugins/specialized/*/extension.json")]
    require(paths, "Plugin production declarations are missing")
    for file in paths:
        kind = file.parent.parent.name
        manifest = parse(file.read_bytes())
        identity = manifest.get("extensionId")
        artifact = manifest.get("artifactName")
        require(isinstance(identity, str) and EXTENSION.fullmatch(identity) and file.parent.name == identity and identity not in identities and
                isinstance(artifact, str) and ARTIFACT.fullmatch(artifact) and artifact.casefold() not in names,
                "Current plugin identities are ambiguous or noncanonical")
        require(manifest.get("kind") == ("managed-code" if kind == "managed" else "data-specialized"),
                "Plugin kind differs from its source declaration")
        version(manifest.get("packageVersion"))
        names.add(artifact.casefold())
        identities.add(identity)
        result[artifact] = dict(extensionId=identity, kind=kind, path=file.parent.relative_to(root).as_posix(),
            frontend=manifest.get("frontend") is not None, specialized=manifest.get("specialized") is not None,
            version=manifest["packageVersion"])
    return result


def sdk_contract_changed(root, cursor, commit):
    path = "contracts/sdk-source-lock.json"
    try:
        before = parse(git(root, "show", cursor + ":" + path, data=None))
        after = parse(git(root, "show", commit + ":" + path, data=None) if commit else (root / path).read_bytes())
        return before.get("contractFingerprint") != after.get("contractFingerprint")
    except (OSError, ValueError, subprocess.CalledProcessError):
        return True


def select_changes(root, cursor, commit, paths, current, prior):
    reasons = {}
    for path in paths:
        matched = False
        for artifact, item in current.items():
            previous = prior.get(artifact, item)
            if path.startswith((item["path"] + "/", previous["path"] + "/")):
                matched = True
                if payload_change(root, cursor, commit, path, previous, item):
                    reasons.setdefault(artifact, []).append(path)
        if path == "contracts/sdk-source-lock.json":
            if not sdk_contract_changed(root, cursor, commit):
                continue
            for artifact in current:
                reasons.setdefault(artifact, []).append(path)
            continue
        if matched or path.startswith(("docs/", "tests/", "tooling/", ".github/", "metadata/", "packages/")) or path in (
                "catalog.json", "LICENSE", "COPYING") or path.lower().endswith(".md") or "tests" in Path(path).parts:
            continue
        if path.startswith("plugins/managed/frontend-ui/"):
            selected = [artifact for artifact, item in current.items() if item["frontend"]]
        elif path.startswith("adapter-runtime/"):
            selected = [artifact for artifact, item in current.items() if item["kind"] == "specialized" or item["extensionId"] == "maa-framework"]
        elif any(path.startswith(item["path"] + "/") for item in prior.values()):
            selected = []
        else:
            selected = list(current)
        for artifact in selected:
            reasons.setdefault(artifact, []).append(path)
    return reasons


def retention(files, artifact, target_version):
    versions = {}
    prefix = "packages/" + artifact + "/"
    for path in files:
        if not path.startswith(prefix):
            continue
        name = path[len(prefix):]
        require(name.startswith(artifact + "-") and name.endswith(".zip") and "/" not in name,
                "Affected published artifact contains an unowned package path")
        value = name[len(artifact) + 1:-4]
        versions[value] = path
        version(value)
    versions[target_version] = stable_path(artifact, target_version)
    return sorted(versions[value] for value in sorted(versions, key=version, reverse=True)[3:])


def make_plan(root, distribution_root, distribution_commit, source_commit, channel):
    root, distribution_root = ordinary_path(root).resolve(strict=True), ordinary_path(distribution_root).resolve(strict=True)
    require(channel in ("stable", "preview"), "Unknown plugin release channel")
    fixed = sha(distribution_commit)
    baseline, state, files = distribution(distribution_root, fixed)
    cursor = state["sourceCommit"]
    head = sha(source_commit) if source_commit else sha(git(root, "rev-parse", "HEAD", data=None).decode().strip())
    source = source_identity(root, source_commit)
    current = declarations(root)
    paths, reasons = [], {}
    if cursor is not None:
        ancestor(root, cursor, head)
        prior = previous_plugins(root, cursor)
        require(set(state["released"]) <= prior.keys(), "Released cursor lacks its original source identities")
        for artifact, record in state["released"].items():
            require(prior[artifact]["extensionId"] == record["name"], "Published source and distribution identities differ")
        paths = changed_paths(root, cursor, source_commit)
        reasons = select_changes(root, cursor, source_commit, paths, current, prior)
    deleted = sorted(set(state["released"]) - set(current))
    for artifact in current.keys() - state["released"].keys():
        reasons.setdefault(artifact, []).append("new-plugin")
    selected = sorted(reasons)
    for artifact in selected:
        previous = state["released"].get(artifact)
        require(previous is None or channel == "preview" or version(current[artifact]["version"]) > version(previous["version"]),
                "Changed stable package requires a newer version: " + artifact)
    for artifact, item in current.items():
        previous = state["released"].get(artifact)
        require(previous is None or item["extensionId"] == previous["name"], "Published artifact cannot change its extension identity")
        require(previous is None or version(item["version"]) >= version(previous["version"]), "Plugin source version regresses: " + artifact)
    removed = sorted(path for artifact in selected for path in retention(files, artifact, current[artifact]["version"])) if channel == "stable" else []
    for artifact in deleted:
        retention(files, artifact, state["released"][artifact]["version"])
    require(source_identity(root, source_commit) == source, "Release source changed while planning")
    return {"format": "nexus.plugins.release-plan", "version": 1, "channel": channel,
            "status": "PLANNED" if selected or deleted else "NO_CHANGES", "publishable": False,
            "source": source, "distribution": baseline, "base": cursor, "changedPaths": paths,
            "changed": selected, "deleted": deleted, "requiresPackage": selected,
            "managed": [artifact for artifact in selected if current[artifact]["kind"] == "managed"],
            "reasons": {artifact: sorted(set(reasons[artifact])) for artifact in selected},
            "plugins": {artifact: current[artifact] for artifact in sorted(current)},
            "removePackages": removed, "removeArtifacts": ["packages/" + artifact for artifact in deleted] if channel == "stable" else []}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("source-root", "distribution-root", "output"):
        parser.add_argument("--" + name, type=Path, required=True)
    parser.add_argument("--distribution-commit", required=True)
    parser.add_argument("--source-commit")
    parser.add_argument("--channel", choices=("stable", "preview"), default="stable")
    args = parser.parse_args()
    try:
        output = external_directory(args.source_root, args.output)
        external_directory(args.distribution_root, output)
        require(not output.exists() or output.is_dir() and not any(output.iterdir()),
                "Release plan output must be new or empty")
        plan = make_plan(args.source_root, args.distribution_root, args.distribution_commit, args.source_commit, args.channel)
        output.mkdir(parents=True, exist_ok=True)
        (output / "release-plan.json").write_text(json.dumps(plan, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(json.dumps({"status": plan["status"], "publishable": False, "report": str(output / "release-plan.json")}))
        return 0
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        print("ERROR: " + str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
