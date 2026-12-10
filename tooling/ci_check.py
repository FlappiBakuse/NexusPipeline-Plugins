"""Fixed-scope PR compilation and packaging; no tests or publication."""
import argparse
import json
import os
from pathlib import Path
from subprocess import CalledProcessError
import sys

sys.dont_write_bytecode = True

from ci_build import run_check
from ci_plan import make_plan

KIND = "plugins"


def main():
    from check_shared_tooling import verify
    root = Path(__file__).resolve().parents[1]
    try:
        verify(root)
    except (OSError, ValueError, KeyError, TypeError) as error:
        print_guidance(error, "先按镜像检查器指引同步已提交的 Host 主源，再重跑原 CI 命令。",
                       "python -B tooling/check_shared_tooling.py")
        return 1
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    plan = commands.add_parser("plan")
    for name in ("base", "head", "checkout"):
        plan.add_argument("--" + name)
    plan.add_argument("--local", action="store_true", help="Offline uncommitted scope preview; cannot run as a PR check")
    plan.add_argument("--partner-root", type=Path)
    plan.add_argument("--report", type=Path, required=True)
    run = commands.add_parser("run")
    run.add_argument("--plan", type=Path, required=True)
    run.add_argument("--partner-root", type=Path)
    run.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    try:
        partner = args.partner_root.resolve(strict=True) if args.partner_root else None
        if args.command == "plan":
            target = args.report.absolute()
            if target.exists() or any(p.is_symlink() or p.is_junction() for p in (target, *target.parents)):
                raise ValueError("CI plan output is occupied or crosses a link")
            target = target.resolve()
            if root == target or root in target.parents or partner and (partner == target or partner in target.parents):
                raise ValueError("CI plan must be outside both input repositories")
            result = make_plan(root, KIND, args.base, args.head, args.checkout, args.local, partner)
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(json.dumps(result, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
            if not args.local and os.environ.get("GITHUB_OUTPUT"):
                with Path(os.environ["GITHUB_OUTPUT"]).open("a", encoding="utf-8") as stream:
                    for name in ("partnerRequired", "nodeRequired", "dotnetRequired"):
                        stream.write(name + "=" + str(result[name]).lower() + "\n")
                    if result["partnerRequired"]:
                        stream.write("partnerSha=" + result["partner"]["commit"] + "\n")
            print(json.dumps({"status": "PLAN_PREPARED", "report": str(target), "scope": result["scope"],
                              "qualification": result["qualification"], "forbiddenChanges": len(result["forbiddenChanges"])}))
        else:
            result = run_check(root, KIND, json.loads(args.plan.read_bytes()), partner, args.output)
            print(json.dumps({"status": result["status"], "report": str(args.output / "report.json")}))
        return 0
    except (OSError, ValueError, CalledProcessError, KeyError, TypeError) as error:
        if args.command == "plan":
            alternative = "确认实际 Git 身份与 Host 路径，选择仓外且尚未占用的 --report 路径。"
            command = ("python -B tooling/ci_check.py plan --local --partner-root \"$hostRoot\" --report \"$report\""
                       if args.local else "python -B tooling/ci_check.py plan --base \"$base\" --head \"$head\" "
                       "--checkout \"$checkout\" --report \"$report\"")
        else:
            alternative = "从当前 PR 检出重新生成计划，按计划检出 Host 配对提交并选择仓外输出根。"
            command = 'python -B tooling/ci_check.py run --plan "$report" --partner-root "$hostRoot" --output "$output"'
        print_guidance(error, alternative, command)
        return 1


def print_guidance(error, alternative, command):
    detail = str(error)
    print("ERROR: " + detail, file=sys.stderr)
    if "\n  禁止绕过:" in detail:
        return
    print(
        f"  原因: {detail}\n"
        "  禁止绕过: 禁止手改计划或回执、复用其他提交的构建结果或跳过 CI 输入核验。\n"
        f"  替代方案: {alternative}\n"
        f"  复验命令: {command}",
        file=sys.stderr,
    )


if __name__ == "__main__":
    raise SystemExit(main())
