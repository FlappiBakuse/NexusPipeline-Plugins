"""Select production inputs from the complete fixed pull-request difference."""
import json
from pathlib import Path
import re

from git_source import clean_commit, git, git_identity
from source_snapshot import ALGORITHM, encode, sha, source_files

REPOSITORIES = {"host": "FlappiBakuse/NexusPipeline", "plugins": "FlappiBakuse/NexusPipeline-Plugins"}


def plan_error(reason, alternative):
    return ValueError(
        f"{reason}\n"
        f"  原因: {reason}\n"
        "  禁止绕过: 禁止手改计划 JSON、伪造提交或手改发布目录 packages/、catalog.json。\n"
        f"  替代方案: {alternative}\n"
        "  复验命令: python -B tooling/ci_check.py plan --base \"$base\" --head \"$head\" "
        "--checkout \"$checkout\" --report \"$report\""
    )


def source_identity(root, commit):
    records = source_files(root, captured=None)
    manifest = encode({"manifestAlgorithm": ALGORITHM, "files": records})
    identity = git_identity(root, commit, records) if commit else {
        "sourceMode": "local-uncommitted", "sourceCommit": None, "sourceTree": None}
    return {**identity, "sourceSnapshotHash": sha(manifest), "fileCount": len(records)}


def full_sha(value):
    if not value or not re.fullmatch(r"[0-9a-f]{40}", value):
        raise plan_error("PR identities require full lowercase Git SHAs",
                         "将实际 PR 基线、头提交及检出的 40 位小写 SHA 分别传给 --base、--head 和 --checkout。")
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
            raise plan_error("Checkout is neither the PR head nor its exact base/head merge",
                             "检出 PR 头提交，或使用父提交恰好为 PR 基线与头提交的干净合并提交。")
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
        raise plan_error("This CI owner accepts only the plugins repository",
                         "在 NexusPipeline-Plugins 仓运行其 CI 入口。")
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
                raise plan_error("Local production plans require an explicit partner root",
                                 "预览本机生产范围时运行 python -B tooling/ci_check.py plan --local "
                                 "--partner-root ../NexusPipeline --report \"$report\"。")
            partner = {"repository": REPOSITORIES[partner_kind], "ref": "local-uncommitted",
                       "source": source_identity(partner_root, commit=None)}
        else:
            url = "https://github.com/" + REPOSITORIES[partner_kind] + ".git"
            values = git(root, "ls-remote", "--exit-code", url, "refs/heads/next", data=None).decode().splitlines()
            if len(values) != 1:
                raise plan_error("Partner next is unavailable",
                                 "确认官方 NexusPipeline 仓的 refs/heads/next 可读取，再重新生成计划。")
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
        raise plan_error("Only a fixed clean PR plan can execute the PR production check",
                         "从干净的 PR 检出重新生成计划，再把新报告传给 run --plan。")
    if plan.get("kind") != "plugins" or plan.get("repository") != REPOSITORIES["plugins"]:
        raise plan_error("PR plan repository identity differs", "使用 Plugins 仓自身生成的 PR 计划。")
    paths, merge = difference(root, plan["base"], plan["head"], plan["checkout"], False)
    forbidden = [path for path in paths if path in ("catalog.json", "metadata/catalog/stable.json", "metadata/releases/stable-state.json")
                 or path.startswith("packages/")]
    if forbidden or plan.get("forbiddenChanges") != forbidden:
        raise plan_error("Stable generated catalog, state and packages are publisher-owned: " +
                         ", ".join(forbidden or plan.get("forbiddenChanges", [])),
                         "移除改动中的发布产物，从插件源码和打包输入修复后重新生成 PR 计划。")
    scope = plugin_scope(root, paths, merge)
    if paths != plan["changedPaths"] or merge != plan["mergeBase"] or scope != plan["scope"] or \
            source_identity(root, plan["checkout"]) != plan["source"]:
        raise plan_error("PR source or production scope changed after planning",
                         "以当前干净 PR 检出重新生成计划，并将新报告传给 run --plan。")
    production = bool(scope["extensions"])
    required = ("productionRequired", "partnerRequired", "dotnetRequired", "nodeRequired")
    if any(plan.get(name) is not production for name in required) or (plan["partner"] is not None) != production:
        raise plan_error("PR toolchain or partner selection differs from its production scope",
                         "重新生成计划，由工具根据变更路径计算工具链和配对仓的需求。")
    if production:
        partner = plan["partner"]
        other = "host"
        if set(partner) != {"repository", "ref", "commit"} or partner["repository"] != REPOSITORIES[other] or \
                partner["ref"] != "refs/heads/next":
            raise plan_error("PR partner does not use the fixed official next source",
                             "重新生成计划，由工具固定官方 Host 的 next 提交，按计划检出配对仓。")
        full_sha(partner["commit"])
