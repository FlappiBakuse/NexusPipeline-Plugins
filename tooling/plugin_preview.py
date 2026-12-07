"""Validate and publish the develop preview and its immutable release assets."""
import hashlib
import json
import re
import urllib.error
from plugin_release_plan import ARTIFACT, version
from plugin_release_publish import ancestor, blob, commit, identities, package, tree
from release_candidate import inventory, parse
from release_candidate import bind_producer, positive, require, sha
from source_snapshot import ordinary_path


REPOSITORY = "FlappiBakuse/NexusPipeline-Plugins"
RELEASE = "https://github.com/" + REPOSITORY + "/releases/download/plugins-develop/"


def package_name(artifact, package_version, digest):
    require(type(artifact) is str and ARTIFACT.fullmatch(artifact) and
            type(digest) is str and re.fullmatch("[0-9a-f]{64}", digest), "Preview immutable package identity is invalid")
    version(package_version)
    return artifact + "-" + package_version + "-" + digest + ".zip"


def catalog_entries(catalog, source):
    require(type(catalog) is dict and type(catalog.get("schemaVersion")) is int and catalog["schemaVersion"] == 1 and
            catalog.get("repository") == REPOSITORY and catalog.get("channel") == "develop" and
            catalog.get("sourceCommit") == sha(source) and type(catalog.get("plugins")) is list and catalog["plugins"],
            "Preview catalog contract differs")
    entries = catalog["plugins"]
    require(all(type(entry) is dict for entry in entries), "Preview catalog entries must be objects")
    result = {}
    for entry in entries:
        artifact = entry.get("artifactName")
        name = package_name(artifact, entry.get("version"), entry.get("sha256"))
        require(artifact not in result and artifact.casefold() not in {value.casefold() for value in result} and
                entry.get("sourceCommit") == source and entry.get("packageUrl") == RELEASE + name and
                type(entry.get("sizeBytes")) is int and 0 < entry["sizeBytes"] <= 100 * 1024 ** 2,
                "Preview catalog package binding differs")
        result[artifact] = entry
    require(entries == sorted(entries, key=lambda entry: (entry.get("kind") != "managed-code", entry.get("name", ""))),
            "Preview catalog ordering is noncanonical")
    return result


def read_payload(directory, verified):
    candidate = bind_producer(verified["candidate"], verified["provenance"])
    require(candidate.get("kind") == "preview" and verified["provenance"].get("kind") == "preview" and
            verified["provenance"].get("repository") == REPOSITORY, "Preview candidate owner differs")
    release = candidate["release"]
    require(type(release) is dict and set(release) == {"plan", "packageMetadata"}, "Preview release fields differ")
    plan, facts = release["plan"], release["packageMetadata"]
    require(type(plan) is dict, "Preview plan must be an object")
    current, selected = identities(plan, "preview")
    require(plan.get("source") == candidate["source"] and candidate["source"].get("sourceMode") == "git-commit" and
            candidate["source"].get("sourceCommit") == verified["source"]["sourceCommit"] and
            candidate["source"].get("sourceTree") == verified["source"]["sourceTree"] and
            plan["removePackages"] == plan["removeArtifacts"] == [], "Preview source or retention differs")
    require(type(facts) is dict and set(facts) == set(current) == set(selected),
            "Preview package facts do not cover the complete catalog")
    expected = {"catalog.json"}
    for artifact, declaration in current.items():
        fact = facts[artifact]
        require(type(fact) is dict and fact.get("path") == "packages/" + package_name(artifact, declaration["version"], fact.get("sha256")),
                "Preview package path differs from immutable naming")
        expected.add(fact["path"])
    actual = inventory(directory)
    actual.pop("candidate.json", None)
    require(set(actual) == expected and candidate["files"] == [actual[name] for name in sorted(actual)],
            "Preview candidate exceeds its exact file whitelist")
    entries = catalog_entries(parse((directory / "catalog.json").read_bytes()), candidate["source"]["sourceCommit"])
    require(set(entries) == set(current), "Preview catalog declaration set differs")
    manifests = {}
    for artifact, declaration in current.items():
        fact, entry = facts[artifact], entries[artifact]
        require(all(actual[fact["path"]][key] == fact[key] for key in ("path", "sha256", "sizeBytes")),
                "Preview package bytes differ from PackageMetadata")
        manifest = package(directory / fact["path"], fact, declaration, profile="production")
        require(manifest.get("artifactName") == artifact and entry.get("name") == declaration["extensionId"] and
                entry.get("version") == declaration["version"] and entry.get("kind") == manifest["kind"] and
                entry.get("sdkVersion") == manifest["sdkVersion"] and entry.get("minHostVersion") == manifest["minHostVersion"] and
                entry.get("manifestSha256") == fact["manifestSha256"] and entry.get("sha256") == fact["sha256"] and
                entry.get("sizeBytes") == fact["sizeBytes"], "Preview catalog identity differs from its original package")
        for key, value in manifest.get("metadata", {}).items():
            require(entry.get("metadata", {}).get(key) == value, "Preview catalog localization differs from its package")
        manifests[artifact] = manifest
    return plan, facts, entries, actual, manifests


PREFIX = "repos/" + REPOSITORY


def find_release(api):
    try:
        value = api.fetch(PREFIX + "/releases/tags/plugins-develop")
    except urllib.error.HTTPError as error:
        if error.code == 404:
            return None
        raise
    require(value.get("tag_name") == "plugins-develop" and value.get("prerelease") is True and
            type(value.get("draft")) is bool, "Preview release identity differs")
    positive(value.get("id"))
    return value


def assets(api, release_id):
    result, names = {}, set()
    for page in range(1, 101):
        values = api.fetch(PREFIX + f"/releases/{positive(release_id)}/assets?per_page=100&page={page}")
        require(type(values) is list and len(values) <= 100, "Preview asset collection is invalid")
        for item in values:
            require(type(item) is dict and type(item.get("name")) is str and item["name"].casefold() not in names,
                    "Preview assets have duplicate or invalid names")
            positive(item.get("id"))
            names.add(item["name"].casefold())
            result[item["name"]] = item
        if len(values) < 100:
            return result
    raise ValueError("Preview asset collection exceeds its bound")


def read_asset(api, record, output, expected, maximum):
    identity = positive(record.get("id"))
    current = api.fetch(PREFIX + "/releases/assets/" + str(identity))
    require(current.get("id") == identity and current.get("name") == record.get("name") and current.get("state") == "uploaded" and
            type(current.get("size")) is int and 0 < current["size"] <= maximum and
            type(current.get("digest")) is str and re.fullmatch("sha256:[0-9a-f]{64}", current["digest"]),
            "Preview asset server identity differs")
    fact = dict(path=current["name"], sizeBytes=current["size"], sha256=current["digest"][7:])
    if expected is not None:
        require(fact == expected, "Immutable preview asset bytes differ")
    path = output / str(identity)
    api.download(PREFIX + "/releases/assets/" + str(identity), path, fact["sizeBytes"], fact["sha256"])
    raw = path.read_bytes()
    require(len(raw) == fact["sizeBytes"] and hashlib.sha256(raw).hexdigest() == fact["sha256"], "Preview asset byte readback differs")
    return raw


def upload_immutable(api, release_id, path, name, expected, current, output):
    raw = path.read_bytes()
    require(len(raw) == expected["sizeBytes"] and hashlib.sha256(raw).hexdigest() == expected["sha256"],
            "Preview candidate changed before upload")
    record = current.get(name)
    if record is None:
        record = api.upload(REPOSITORY, release_id, path, name)
    require(record.get("name") == name, "Preview upload asset name differs")
    read_asset(api, record, output, expected, maximum=100 * 1024 ** 2)
    current[name] = record
    return record


def restore_catalog(api, release_id, previous, candidate, owned_id, output):
    current = assets(api, release_id).get("catalog.json")
    if current is not None:
        raw = read_asset(api, current, output / "current", maximum=8 * 1024 ** 2, expected=None)
        if raw == previous:
            return
        require(current["id"] == owned_id or raw == candidate, "Preview catalog changed outside this publisher; preserve remote state")
        api.request(PREFIX + "/releases/assets/" + str(current["id"]), "DELETE", data=None, accept='application/vnd.github+json', limit=8388608)
    if previous is not None:
        path = output / "original/catalog.json"
        path.parent.mkdir(parents=True)
        with path.open("xb") as stream:
            stream.write(previous)
        expected = dict(path="catalog.json", sizeBytes=len(previous), sha256=hashlib.sha256(previous).hexdigest())
        upload_immutable(api, release_id, path, "catalog.json", expected, {}, output / "readback")
    restored = assets(api, release_id).get("catalog.json")
    if previous is None:
        require(restored is None, "Preview catalog removal was not observed")
    else:
        require(restored is not None and read_asset(api, restored, output / "final", maximum=8 * 1024 ** 2, expected=None) == previous,
                "Original preview catalog was not restored")


def require_head(api, source):
    require(sha(api.fetch(PREFIX + "/commits/next").get("sha")) == source, "Preview is superseded by the current next source")


def require_source(api, verified, payload):
    plan, facts, _, _, manifests = payload
    source = sha(verified["source"]["sourceCommit"])
    original = commit(api, source)
    require(original["tree"]["sha"] == verified["source"]["sourceTree"], "Preview source tree differs from the verified candidate")
    files, directories = tree(api, original["tree"]["sha"])
    declared = {path for path in files if path.startswith(("plugins/managed/", "plugins/specialized/")) and path.endswith("/extension.json")}
    require(declared == {item["path"] + "/extension.json" for item in plan["plugins"].values()}, "Preview omits or adds a source plugin")
    for artifact, declaration in plan["plugins"].items():
        path = declaration["path"] + "/extension.json"
        source_manifest = parse(blob(api, files[path]["sha"], 262144))
        require(facts[artifact]["sourceTree"] == directories.get(declaration["path"]), "Preview package source subtree differs")
        manifest = manifests[artifact]
        for key in ("extensionId", "artifactName", "packageVersion", "kind", "minHostVersion", "capabilities", "permissions",
                    "managed", "specialized", "execution", "frontend", "localization", "displayName", "gameName", "summary", "author", "tags"):
            require(source_manifest.get(key) == manifest.get(key), "Preview manifest differs from fixed source: " + key)
    require_head(api, source)
    return source


def previous_catalog(api, release, output, source):
    current = assets(api, release["id"]) if release is not None else {}
    record = current.get("catalog.json")
    previous = read_asset(api, record, output, maximum=8 * 1024 ** 2, expected=None) if record is not None else None
    if previous is not None:
        catalog = parse(previous)
        require(catalog.get("schemaVersion") == 1 and catalog.get("repository") == REPOSITORY and catalog.get("channel") == "develop",
                "Previous preview catalog owner differs")
        older = sha(catalog.get("sourceCommit"))
        if older != source:
            ancestor(api, older, source)
    return current, previous


def publish_preview(api, directory, verified, output, publish):
    directory = ordinary_path(directory).resolve(strict=True)
    output = ordinary_path(output)
    require(not output.exists() and directory not in output.parents and output not in directory.parents,
            "Preview writer requires a new external output directory")
    payload = read_payload(directory, verified)
    source = require_source(api, verified, payload)
    output.mkdir(parents=True)
    release = find_release(api)
    current, previous = previous_catalog(api, release, output / "before", source)
    result = dict(status="VERIFIED_NOT_PUBLISHED", remoteWritten=False, sourceCommit=source)
    if not publish:
        return result
    if release is None:
        release = api.request(PREFIX + "/releases", "POST", dict(tag_name="plugins-develop", target_commitish=source,
            name="Plugins develop preview", body="sourceCommit=" + source, draft=True, prerelease=True), accept='application/vnd.github+json', limit=8388608)
    release_id = positive(release.get("id"))
    require(release.get("tag_name") == "plugins-develop" and release.get("prerelease") is True,
            "Preview release changed before writing")
    _, facts, _, actual, _ = payload
    for artifact in sorted(facts):
        fact = facts[artifact]
        name = fact["path"].split("/")[-1]
        expected = dict(path=name, sizeBytes=fact["sizeBytes"], sha256=fact["sha256"])
        upload_immutable(api, release_id, directory / fact["path"], name, expected, current, output / "packages")
    catalog = (directory / "catalog.json").read_bytes()
    catalog_sha = hashlib.sha256(catalog).hexdigest()
    require(dict(path="catalog.json", sizeBytes=len(catalog), sha256=catalog_sha) == actual["catalog.json"],
            "Preview catalog changed before switching")
    sidecar = output / "publisher.json"
    sidecar.write_bytes((json.dumps(dict(schemaVersion=1, sourceSha=source, catalogSha256=catalog_sha), sort_keys=True) + "\n").encode())
    sidecar_name = "preview-publisher-" + source + "-" + catalog_sha + ".json"
    expected = dict(path=sidecar_name, sizeBytes=sidecar.stat().st_size, sha256=hashlib.sha256(sidecar.read_bytes()).hexdigest())
    upload_immutable(api, release_id, sidecar, sidecar_name, expected, current, output / "publisher")
    require_head(api, source)
    latest = assets(api, release_id).get("catalog.json")
    require((latest is None) == (current.get("catalog.json") is None) and
            (latest is None or latest["id"] == current["catalog.json"]["id"]), "Preview catalog changed before switching")
    mutated, owned_id = False, None
    try:
        if previous != catalog:
            mutated = True
            if latest is not None:
                api.request(PREFIX + "/releases/assets/" + str(latest["id"]), "DELETE", data=None, accept='application/vnd.github+json', limit=8388608)
            uploaded = api.upload(REPOSITORY, release_id, directory / "catalog.json", "catalog.json")
            owned_id = positive(uploaded.get("id"))
            read_asset(api, uploaded, output / "catalog", actual["catalog.json"], maximum=8 * 1024 ** 2)
        final = assets(api, release_id)
        require(final.get("catalog.json") is not None and read_asset(api, final["catalog.json"], output / "final-catalog",
            actual["catalog.json"], maximum=8 * 1024 ** 2) == catalog, "Preview catalog readback differs")
        for artifact in sorted(facts):
            fact = facts[artifact]
            name = fact["path"].split("/")[-1]
            require(name in final and final[name]["id"] == current[name]["id"], "Preview package asset identity changed")
            read_asset(api, final[name], output / "final-packages", dict(path=name, sizeBytes=fact["sizeBytes"], sha256=fact["sha256"]), maximum=100 * 1024 ** 2)
        require_head(api, source)
        if release.get("draft") is True:
            api.request(PREFIX + "/releases/" + str(release_id), "PATCH", dict(draft=False, prerelease=True), accept='application/vnd.github+json', limit=8388608)
        published = find_release(api)
        require(published is not None and published["id"] == release_id and published.get("draft") is False,
                "Preview release did not reach its public prerelease state")
    except Exception:
        if mutated:
            restore_catalog(api, release_id, previous, catalog, owned_id, output / "restoration")
        raise
    return dict(status="ALREADY_PUBLISHED" if previous == catalog else "PUBLISHED", remoteWritten=mutated or release.get("draft") is True,
        sourceCommit=source, releaseId=release_id, catalogSha256=catalog_sha)
