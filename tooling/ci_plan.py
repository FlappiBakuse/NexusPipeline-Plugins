"""Select production inputs from the complete fixed pull-request difference."""
import json
from pathlib import Path
import re

from git_source import clean_commit, git, git_identity
from source_snapshot import ALGORITHM, encode, sha, source_files

REPOSITORIES = {"host": "FlappiBakuse/NexusPipeline", "plugins": "FlappiBakuse/NexusPipeline-Plugins"}


def source_identity(root, commit):
    records = source_files(root, captured=None)
    manifest = encode({"manifestAlgorithm": ALGORITHM, "files": records})
    identity = git_identity(root, commit, records) if commit else {
        "sourceMode": "local-uncommitted", "sourceCommit": None, "sourceTree": None}
    return {**identity, "sourceSnapshotHash": sha(manifest), "fileCount": len(records)}


def full_sha(value):
    if not value or not re.fullmatch(r"[0-9a-f]{40}", value):
        raise ValueError("PR identities require full lowercase Git SHAs")
    return value


def difference(root, base, head, checkout, local):
    if local:
        changed = git(root, "diff", "--name-only", "--no-renames", "-z", "HEAD", data=None)
        changed += git(root, "ls-files", "--others", "--exclude-standard", "-z", data=None)
        return sorted(set(changed.decode("utf-8").split("\0")) - {""}), None
    for value in (base, head, checkout):
        full_sha(value)
    clean_commit(root, checkout)
    if checkout != head:
        parents = git(root, "show", "-s", "--format=%P", checkout, data=None).decode().split()
        if len(parents) != 2 or set(parents) != {base, head}:
            raise ValueError("Checkout is neither the PR head nor its exact base/head merge")
    merge = git(root, "merge-base", base, head, data=None).decode().strip()
    paths = git(root, "diff", "--name-only", "--no-renames", "-z", merge, head, data=None).decode("utf-8")
    return sorted(set(paths.split("\0")) - {""}), merge


def documentation(path):
    name = Path(path).name.lower()
    return path.startswith(("docs/", "tests/", ".github/ISSUE_TEMPLATE/")) or \
        name.endswith(".md") or name in {"license", "copying"}


def plugins(root, revision=None):
    result = {}
    for kind in ("managed", "specialized"):
        folder = f"plugins/{kind}"
        if revision is None:
            paths = [file.relative_to(root).as_posix() for file in (root / folder).glob("*/extension.json")]
        else:
            paths = git(root, "ls-tree", "-r", "--name-only", "-z", revision, "--", folder, data=None).decode().split("\0")
        for path in paths:
            if not re.fullmatch(folder + r"/[^/]+/extension\.json", path):
                continue
            data = (root / path).read_bytes() if revision is None else git(root, "show", revision + ":" + path, data=None)
            manifest = json.loads(data)
            result[manifest["extensionId"]] = {"kind": kind, "frontend": manifest.get("frontend") is not None,
                                                 "specialized": manifest.get("specialized") is not None,
                                                 "path": path.rsplit("/", 1)[0]}
    return result


def plugin_scope(root, paths, prior=None):
    declarations = plugins(root)
    before = plugins(root, prior) if prior is not None else declarations
    retired = tuple(item["path"] + "/" for name, item in before.items()
                    if name not in declarations or declarations[name]["path"] != item["path"])
    selected = declarations.keys() - before.keys()
    for path in paths:
        matched = [name for name, item in declarations.items() if path.startswith(item["path"] + "/")]
        if matched:
            selected.update(matched)
        elif path.startswith(retired) or documentation(path):
            continue
        elif path.startswith("plugins/managed/frontend-ui/"):
            selected.update(name for name, item in declarations.items() if item["frontend"])
        elif path.startswith("adapter-runtime/"):
            selected.update(name for name, item in declarations.items() if item["specialized"])
        else:
            selected.update(declarations)
    return {"projects": [], "web": False, "desktop": False, "extensions": sorted(selected)}


def make_plan(root, kind, base, head, checkout, local, partner_root):
    if kind != "plugins":
        raise ValueError("This CI owner accepts only the plugins repository")
    paths, merge = difference(root, base, head, checkout, local)
    forbidden = [path for path in paths if path in ("catalog.json", "metadata/catalog/stable.json", "metadata/releases/stable-state.json")
                 or path.startswith("packages/")]
    scope = plugin_scope(root, paths, "HEAD" if local else merge)
    partner_kind = "host"
    production = bool(scope["extensions"])
    partner = None
    if production:
        if local:
            if partner_root is None:
                raise ValueError("Local production plans require an explicit partner root")
            partner = {"repository": REPOSITORIES[partner_kind], "ref": "local-uncommitted",
                       "source": source_identity(partner_root, commit=None)}
        else:
            url = "https://github.com/" + REPOSITORIES[partner_kind] + ".git"
            values = git(root, "ls-remote", "--exit-code", url, "refs/heads/next", data=None).decode().splitlines()
            if len(values) != 1:
                raise ValueError("Partner next is unavailable")
            partner = {"repository": REPOSITORIES[partner_kind], "ref": "refs/heads/next",
                       "commit": full_sha(values[0].split()[0])}
    return {"format": "nexus.ci.plan", "version": 1, "kind": kind, "repository": REPOSITORIES[kind],
            "qualification": "local-plan-only" if local else "pull-request-check-only", "publishable": False,
            "base": base, "head": head, "checkout": checkout, "mergeBase": merge,
            "source": source_identity(root, None if local else checkout), "changedPaths": paths,
            "forbiddenChanges": forbidden, "scope": scope, "partner": partner,
            "partnerRequired": production, "dotnetRequired": production,
            "nodeRequired": production, "productionRequired": production}


def verify_plan(root, plan):
    if plan.get("format") != "nexus.ci.plan" or plan.get("version") != 1 or plan.get("publishable") is not False or \
            plan.get("qualification") != "pull-request-check-only":
        raise ValueError("Only a fixed clean PR plan can execute the PR production check")
    if plan.get("kind") != "plugins" or plan.get("repository") != REPOSITORIES["plugins"]:
        raise ValueError("PR plan repository identity differs")
    paths, merge = difference(root, plan["base"], plan["head"], plan["checkout"], False)
    forbidden = [path for path in paths if path in ("catalog.json", "metadata/catalog/stable.json", "metadata/releases/stable-state.json")
                 or path.startswith("packages/")]
    if forbidden or plan.get("forbiddenChanges") != forbidden:
        raise ValueError("Stable generated catalog, state and packages are publisher-owned")
    scope = plugin_scope(root, paths, merge)
    if paths != plan["changedPaths"] or merge != plan["mergeBase"] or scope != plan["scope"] or \
            source_identity(root, plan["checkout"]) != plan["source"]:
        raise ValueError("PR source or production scope changed after planning")
    production = bool(scope["extensions"])
    required = ("productionRequired", "partnerRequired", "dotnetRequired", "nodeRequired")
    if any(plan.get(name) is not production for name in required) or (plan["partner"] is not None) != production:
        raise ValueError("PR toolchain or partner selection differs from its production scope")
    if production:
        partner = plan["partner"]
        other = "host"
        if set(partner) != {"repository", "ref", "commit"} or partner["repository"] != REPOSITORIES[other] or \
                partner["ref"] != "refs/heads/next":
            raise ValueError("PR partner does not use the fixed official next source")
        full_sha(partner["commit"])
