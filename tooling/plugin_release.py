"""Build, assemble and publish fixed-source plugin release candidates."""
import argparse
import json
import os
import subprocess
import sys
import time
from check_shared_tooling import verify as verify_shared_tooling
from ci_build import external, package_plugins
from ci_plan import source_identity
from copy import deepcopy
from datetime import datetime, timezone
from pathlib import Path
from types import SimpleNamespace

from plugin_preview import RELEASE as PREVIEW_RELEASE, package_name, publish_preview
from plugin_release_plan import CATALOG, STATE, catalog_entries, catalog_entry, make_plan, object_json
from plugin_release_publish import (
    METADATA, REPOSITORY, blob, candidate_package, commit, expected_tree, head, publish_stable, publish_tree, sdk_producer, tree,
)
from release_candidate import POLICIES, extract, inventory, parse, positive, require, resolve_candidate, sha, validate, verify_source
from release_github import GitHub
from source_snapshot import external_directory, ordinary_path, source_files
from version_guard import emit as emit_versions, inspect as inspect_versions


def build(args):
    root = args.source_root.resolve(strict=True)
    host = args.host_root.resolve(strict=True)
    distribution = args.distribution_root.resolve(strict=True)
    require(not emit_versions(inspect_versions(root, full=True)), 'Plugins version guard failed')
    control = writer_control(args.channel)
    api = GitHub(token=None)
    source = source_identity(root, sha(args.source_commit))
    partner = source_identity(host, sha(args.host_commit))
    verify_source(api.fetch, control['repository'], source, 'next' if args.channel == 'preview' else 'main')
    verify_source(api.fetch, 'FlappiBakuse/NexusPipeline', partner, branch='main')
    baseline = source_identity(distribution, sha(args.distribution_commit))
    verify_source(api.fetch, control['repository'], baseline, branch='main')
    plan = make_plan(root, distribution, args.distribution_commit, args.source_commit, args.channel)
    output = external(root, host, args.output)
    require(distribution not in output.parents and output not in distribution.parents, 'Output overlaps distribution source')
    report = dict(status='RUNNING', source=source, partner=partner, plan=plan, commands=[])
    environment = os.environ.copy()
    temporary = output / 'tmp'
    temporary.mkdir()
    environment.update(TEMP=str(temporary), TMP=str(temporary), PYTHONDONTWRITEBYTECODE='1')
    environment.setdefault('npm_config_cache', str(output / 'cache/npm'))

    def save():
        (output / 'build.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')

    def run(label, command, cwd):
        start = time.monotonic()
        log = output / (label + '.log')
        with log.open('w', encoding='utf-8') as stream:
            completed = subprocess.run(command, cwd=cwd, env=environment, stdout=stream, stderr=subprocess.STDOUT)
        report['commands'].append(dict(label=label, command=command, cwd=str(cwd), exitCode=completed.returncode,
                                       seconds=time.monotonic() - start, log=str(log)))
        save()
        require(completed.returncode == 0, 'Release input failed: ' + label)
        return log.read_text(encoding='utf-8')

    def python(label, repository, script, *arguments):
        return run(label, [sys.executable, '-B', str(repository / script), *map(str, arguments)], repository)

    try:
        if plan['status'] == 'NO_CHANGES':
            report['status'] = 'NO_CHANGES'
            return report
        selected = sorted(plan['plugins'] if args.channel == 'preview' else plan['requiresPackage'])
        build_root = output / 'host-build'
        if selected:
            python('host-sdk', host, 'tooling/nexus.py', 'build', '--profile', 'production', '--output', build_root,
                   '--project', 'NexusPipeline.Extensibility', '--git-commit', args.host_commit)
            package_plugins(python, run, host, root, build_root, output,
                            [plan['plugins'][name]['extensionId'] for name in selected], report,
                            git_commit=args.source_commit, release=True, jobs=2, maa_archive=None)
        result = assemble(SimpleNamespace(source_root=root, partner_root=host, distribution_root=distribution,
            source_commit=args.source_commit, partner_commit=args.host_commit, distribution_commit=args.distribution_commit,
            profile='production', output=output / 'candidate', sdk_receipt=Path(report['sdkReceipt']) if selected else None,
            host_build_receipt=build_root / 'build-receipt.json' if selected else None,
            package_receipt=[Path(item['receipt']) for item in report.get('packages', [])]), channel=args.channel)
        require(source_identity(root, args.source_commit) == source and source_identity(host, args.host_commit) == partner,
                'Release source changed')
        report.update(result)
        return report
    except Exception as error:
        report.update(status='FAIL', error=str(error))
        raise
    finally:
        report['completedAt'] = datetime.now(timezone.utc).isoformat()
        save()
        if os.environ.get('GITHUB_OUTPUT'):
            with Path(os.environ['GITHUB_OUTPUT']).open('a', encoding='utf-8') as stream:
                stream.write('candidate=' + str(report['status'] == 'CANDIDATE_CREATED_NOT_QUALIFIED').lower() + '\n')


# Git object identities of the last legacy distribution, including all 42 ZIPs.
LEGACY_CATALOG = "1cb282b139ad4440fc8851f192f1f069799da0d3"
LEGACY_STATE = "a800ada16f8c5c24649428e0c51efc7c237ff96d"
LEGACY_PACKAGES = "cf4df9ac03fac04a0f06c0fb0cc17de5ce22ab94"


def canonical(value):
    return (json.dumps(value) + "\n").encode("utf-8")


def bootstrap_stable(api, expected_main, publish):
    expected_main = sha(expected_main)
    require(head(api) == expected_main, "Bootstrap expected main is stale")
    current_tree = commit(api, expected_main)["tree"]["sha"]
    files, directories = tree(api, current_tree)
    require(METADATA <= files.keys() and files["catalog.json"]["sha"] == files[CATALOG]["sha"] == LEGACY_CATALOG
            and files[STATE]["sha"] == LEGACY_STATE and directories.get("packages") == LEGACY_PACKAGES,
            "Bootstrap requires the pinned legacy distribution")
    raw = blob(api, LEGACY_CATALOG, maximum=8 * 1024 ** 2)
    catalog = parse(raw)
    require(catalog["schemaVersion"] == 2 and catalog["repository"] == REPOSITORY, "Bootstrap requires legacy schema 2")
    packages = sorted(path for path in files if path.startswith("packages/"))
    require(len(packages) == 42 and all(path.endswith(".zip") for path in packages), "Bootstrap legacy package inventory differs")
    empty = canonical(dict(schemaVersion=1, repository=REPOSITORY, generatedAt=None, plugins=[]))
    state = canonical(dict(schemaVersion=1, sourceCommit=None, released={}))
    replacements = {"catalog.json": empty, CATALOG: empty, STATE: state}
    plan = {"removePackages": packages, "removeArtifacts": []}
    result = {"status": "VERIFIED_NOT_PUBLISHED", "remoteWritten": False, "parent": expected_main,
              "changedPaths": sorted(set(packages) | replacements.keys())}
    if not publish:
        require(head(api) == expected_main, "Bootstrap main advanced during verification")
        return result
    expected = expected_tree(files, replacements, plan)
    published, changed = publish_tree(api, expected_main, current_tree, files, expected, replacements,
                                      "Initialize plugin stable v1 distribution")
    for path, data in replacements.items():
        require(blob(api, expected[path]["sha"], maximum=8 * 1024 ** 2) == data, "Bootstrap metadata readback differs")
    require(head(api) == published, "Bootstrap main advanced during publication readback")
    return {**result, "status": "PUBLISHED", "remoteWritten": True, "publishedCommit": published, "changedPaths": changed}


def writer_control(kind):
    require(kind in ("stable", "preview"), "Unknown plugin writer channel")
    policy = POLICIES[kind]
    require(os.environ.get("GITHUB_REPOSITORY") == policy["repository"] and
            os.environ.get("GITHUB_EVENT_NAME") == "workflow_dispatch" and os.environ.get("GITHUB_REF") == "refs/heads/main" and
            os.environ.get("GITHUB_WORKFLOW_REF") == policy["repository"] + "/" + policy["workflow"] + "@refs/heads/main",
            "Stable writer requires the official manual main workflow")
    return {"repository": policy["repository"], "workflow": policy["workflow"],
            "workflowCommit": sha(os.environ.get("GITHUB_SHA")), "runId": positive(int(os.environ.get("GITHUB_RUN_ID", "0"))),
            "runAttempt": positive(int(os.environ.get("GITHUB_RUN_ATTEMPT", "0")))}


def verify_original(args, api, *, channel="stable"):
    root = Path(__file__).resolve().parent.parent
    output = external_directory(root, args.output)
    require(not output.exists(), "Stable verification output requires a new owned directory")
    api = api if api is not None else GitHub(token=None)
    provenance = resolve_candidate(api.fetch, channel, args.run_id, args.writer_id, args.artifact_id)
    if args.publish:
        control = writer_control(channel)
        require(control == provenance["writer"], "Stable writer control differs from its server-owned run")
        source_identity(root, control["workflowCommit"])
    output.mkdir(parents=True)
    (output / "provenance.json").write_text(json.dumps(provenance, indent=2) + "\n", encoding="utf-8")
    result = {"status": "RUNNING", "remoteWritten": False}
    try:
        archive = output / "candidate.zip"
        api.download(f"repos/{provenance['repository']}/actions/artifacts/{provenance['artifactId']}/zip", archive,
                     provenance["artifactSizeBytes"], provenance["artifactDigest"].removeprefix("sha256:"))
        directory = extract(archive, output / "candidate")
        verified = validate(directory, provenance, api.fetch)
        result = (publish_preview(api, directory, verified, output / "publication", args.publish)
                  if channel == "preview" else publish_stable(api, directory, verified, args.publish))
        return result
    except Exception as error:
        result = {"status": "FAIL", "remoteWriteRequested": args.publish,
                  "remoteWritten": None if args.publish else False, "error": str(error)}
        raise
    finally:
        (output / "result.json").write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def assemble(args, *, channel="stable"):
    root, partner_root, distribution = (ordinary_path(path).resolve(strict=True) for path in
                                         (args.source_root, args.partner_root, args.distribution_root))
    require(args.profile in ("production", "test"), "Unknown candidate profile")
    production = args.profile == "production"
    if production:
        sha(args.source_commit)
        sha(args.partner_commit)
    control = writer_control(channel) if production else None
    output = args.output
    for source in (root, partner_root, distribution):
        output = external_directory(source, output)
    require(not output.exists() or output.is_dir() and not any(output.iterdir()), "Candidate output must be new or empty")
    plan = make_plan(root, distribution, args.distribution_commit, args.source_commit, channel)
    if plan["status"] == "NO_CHANGES":
        require(not args.package_receipt, "No-change candidate cannot consume package receipts")
        return {"status": "NO_CHANGES", "remoteWritten": False, "publishable": False, "source": plan["source"]}

    preview = channel == "preview"
    current = plan["plugins"]
    original = object_json(distribution, args.distribution_commit, CATALOG)
    previous = catalog_entries(original)
    if preview:
        require(current, "Preview requires a nonempty current plugin catalog")
        plan["requiresPackage"] = sorted(current)
        plan["managed"] = [name for name in sorted(current) if current[name]["kind"] == "managed"]
        entries, state = {}, None
    else:
        entries = deepcopy(previous)
        state = deepcopy(object_json(distribution, args.distribution_commit, STATE))
        state["sourceCommit"] = plan["source"]["sourceCommit"]
        for name in plan["deleted"]:
            del entries[name], state["released"][name]
    partner = source_identity(partner_root, args.partner_commit)
    packages, facts, bindings = {}, {}, {"profile": args.profile, "packages": {}}
    selected = {current[name]["extensionId"]: name for name in plan["requiresPackage"]}
    if selected:
        require(args.sdk_receipt is not None and args.host_build_receipt is not None,
                "Changed packages require explicit SDK and Host build receipts")
        sdk_raw, sdk, bindings = sdk_producer(args.sdk_receipt, args.host_build_receipt, partner, args.profile)
        records = {item["path"]: item for item in source_files(root, captured=None)}
        for receipt in args.package_receipt:
            value = parse(ordinary_path(receipt).read_bytes())
            name = selected.get(value.get("extensionId"))
            require(name is not None and name not in facts, "Candidate package receipt is duplicated or outside its plan")
            declaration = current[name]
            artifact, fact, manifest, data, binding = candidate_package(root, plan["source"], declaration, receipt,
                args.sdk_receipt, sdk_raw, sdk, records, args.profile)
            require(artifact == name, "Candidate artifact identity differs")
            if preview:
                fact["path"] = "packages/" + package_name(name, declaration["version"], fact["sha256"])
            entry = catalog_entry(root, declaration, manifest, fact, previous.get(name), production and not preview)
            if preview:
                entry.update(packageUrl=PREVIEW_RELEASE + Path(fact["path"]).name, sourceCommit=plan["source"]["sourceCommit"],
                             homepage="https://github.com/" + REPOSITORY + "/tree/next/" + declaration["path"])
            else:
                state["released"][name] = {"name": manifest["extensionId"], "artifactName": name,
                    "version": manifest["packageVersion"], "sha256": fact["sha256"], "sizeBytes": fact["sizeBytes"],
                    "sourceTree": fact["sourceTree"]}
            entries[name] = entry
            facts[name], packages[fact["path"]], bindings["packages"][name] = fact, data, binding
    require(set(facts) == set(selected.values()), "Preview requires original package receipts for every current plugin"
            if preview else "Candidate package receipt set is incomplete")
    require(not args.package_receipt or facts, "Deletion-only candidate cannot consume package receipts")
    require(source_identity(root, args.source_commit) == plan["source"] and source_identity(partner_root, args.partner_commit) == partner,
            "Candidate source changed during assembly")
    plan["packageInputs"] = bindings
    catalog = dict(schemaVersion=1, repository=REPOSITORY, channel="develop",
                   sourceCommit=plan["source"]["sourceCommit"]) if preview else original
    catalog = {**catalog, "generatedAt": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
               "plugins": sorted(entries.values(), key=lambda item: (item["kind"] != "managed-code", item["name"]))}

    def encode(value):
        return (json.dumps(value, ensure_ascii=False, indent=2) + "\n").encode()

    contents = {**packages, "catalog.json": encode(catalog)}
    if not preview:
        contents.update({CATALOG: contents["catalog.json"], STATE: encode(state)})
    output.mkdir(parents=True, exist_ok=True)
    for name, data in contents.items():
        target = output / name
        target.parent.mkdir(parents=True, exist_ok=True)
        with target.open("xb") as stream:
            stream.write(data)
    files = inventory(output)
    for name, fact in facts.items():
        require(all(files[fact["path"]][key] == fact[key] for key in ("path", "sizeBytes", "sha256")),
                "Candidate copy differs from PackageMetadata: " + name)
    candidate = {"format": "nexus.release.candidate", "version": 1, "profile": args.profile, "kind": channel,
        "producer": control, "source": plan["source"], "partner": {"repository": POLICIES["host"]["repository"], "identity": partner},
        "files": [files[name] for name in sorted(files)], "release": {"plan": plan, "packageMetadata": facts}}
    with (output / "candidate.json").open("xb") as stream:
        stream.write(encode(candidate))
    return {"status": "CANDIDATE_CREATED_NOT_QUALIFIED", "remoteWritten": False, "publishable": False,
            "profile": args.profile, "candidate": str(output / "candidate.json"), "requiresPackage": sorted(facts)}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    for action in ("build", "assemble", "verify"):
        command = commands.add_parser(action)
        command.add_argument("--channel", choices=("stable", "preview"), required=True)
        command.add_argument("--output", type=Path, required=True)
    build_parser, candidate, verification = (commands.choices[name] for name in ("build", "assemble", "verify"))
    for command, partner in ((build_parser, "host"), (candidate, "partner")):
        for base in ("source", partner, "distribution"):
            command.add_argument("--" + base + "-root", type=Path, required=True)
            command.add_argument("--" + base + "-commit", required=command is build_parser or base == "distribution")
    candidate.add_argument("--profile", choices=("production", "test"), required=True)
    candidate.add_argument("--sdk-receipt", type=Path)
    candidate.add_argument("--host-build-receipt", type=Path)
    candidate.add_argument("--package-receipt", type=Path, action="append", default=[])
    for name in ("run-id", "writer-id", "artifact-id"):
        verification.add_argument("--" + name, type=int, required=name != "artifact-id")
    verification.add_argument("--publish", action="store_true")
    bootstrap = commands.add_parser("bootstrap")
    bootstrap.add_argument("--expected-main", required=True)
    bootstrap.add_argument("--publish", action="store_true")
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[1]
    try:
        if args.command in ("build", "assemble"):
            verify_shared_tooling(root)
        if args.command == "build":
            result = build(args)
        elif args.command == "assemble":
            result = assemble(args, channel=args.channel)
        elif args.command == "verify":
            result = verify_original(args, api=None, channel=args.channel)
        else:
            if args.publish:
                control = writer_control("stable")
                source_identity(root, control["workflowCommit"])
                require(control["workflowCommit"] == args.expected_main, "Bootstrap requires the dispatched main commit")
            result = bootstrap_stable(GitHub(token=None), args.expected_main, args.publish)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except (OSError, ValueError, KeyError) as error:
        print("ERROR: " + str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
