"""Execute a fixed PR production closure through the existing product owners."""
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import subprocess
import sys
import time

from ci_plan import REPOSITORIES, full_sha, source_identity, verify_plan


def external(root, partner, output):
    output = output.absolute()
    if any(path.is_symlink() or path.is_junction() for path in (output, *output.parents)):
        raise ValueError("CI output cannot cross a link")
    output = output.resolve()
    for source in (root, partner):
        if source and (source == output or source in output.parents or output in source.parents):
            raise ValueError("CI output must be disjoint from both input repositories")
    if output.exists() and any(output.iterdir()):
        raise ValueError("CI output must be new or empty")
    output.mkdir(parents=True, exist_ok=True)
    return output


def run_check(root, kind, plan, partner, output):
    if kind != "plugins" or plan["kind"] != kind or plan["repository"] != REPOSITORIES[kind]:
        raise ValueError("PR plan belongs to a different repository")
    verify_plan(root, plan)
    output = external(root, partner, output)
    environment = os.environ.copy()
    temporary = output / "cache/tmp"
    temporary.mkdir(parents=True)
    environment.update(TEMP=str(temporary), TMP=str(temporary), PYTHONDONTWRITEBYTECODE="1")
    environment.setdefault("npm_config_cache", str(output / "cache/npm"))
    report = {"status": "IN_PROGRESS", "qualification": "pull-request-check-only", "publishable": False,
              "plan": plan, "commands": [], "startedAt": datetime.now(timezone.utc).isoformat()}

    def save():
        (output / "report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    def run(label, command, cwd):
        started = time.monotonic()
        log = output / (label + ".log")
        with log.open("w", encoding="utf-8") as stream:
            result = subprocess.run(command, cwd=cwd, env=environment, stdout=stream, stderr=subprocess.STDOUT)
        report["commands"].append({"label": label, "command": command, "cwd": str(cwd),
            "exitCode": result.returncode, "seconds": time.monotonic() - started, "log": str(log)})
        save()
        if result.returncode:
            raise ValueError("Production input failed: " + label + "; see " + str(log))
        return log.read_text(encoding="utf-8")

    def python(label, repository, script, *arguments):
        return run(label, [sys.executable, "-B", str(repository / script), *map(str, arguments)], repository)

    save()
    try:
        python("source-check", root, "tooling/source_checks.py")
        if not plan["productionRequired"]:
            report.update(status="PASS", scope="Source check only; no product compiler or tests invoked")
            return report
        if partner is None:
            raise ValueError("Fixed partner checkout is required")
        partner_commit = full_sha(plan["partner"]["commit"])
        partner_before = source_identity(partner, partner_commit)
        report["partnerSource"] = partner_before
        plugin_commit = plan["checkout"]
        if source_identity(root, plugin_commit) != plan["source"]:
            raise ValueError("Isolated consumer differs from its fixed source")
        build = output / "host-build"
        python("host-production", partner, "tooling/nexus.py", "build", "--profile", "production", "--output", build,
               "--project", "NexusPipeline.Extensibility", "--project", "NexusPipeline.Boundaries", "--git-commit", partner_commit)
        package_plugins(python, run, partner, root, build, output, plan["scope"]["extensions"], report,
                        git_commit=plugin_commit, jobs=2, maa_archive=None, release=False)
        verify_plan(root, plan)
        if source_identity(partner, partner_commit) != partner_before:
            raise ValueError("Partner source changed during its production check")
        report.update(status="PASS", scope="Selected production compilation, SDK consumers and package assembly; no project tests")
        return report
    except Exception as failure:
        report.update(status="FAIL", error=str(failure))
        raise
    finally:
        report["completedAt"] = datetime.now(timezone.utc).isoformat()
        save()


def package_plugins(python, run, host, consumer, build, output, selected, report, *,
                    git_commit, jobs, maa_archive, release):
    python("sdk-packages", host, "tooling/nexus.py", "sdk-packages", "--build-root", build,
           "--consumer-root", consumer / "tests/consumers", "--output", output / "sdk", "--cache", output / "cache", "--compile-only")
    sdk = Path(json.loads((output / "sdk/sdk-consumers-current.json").read_bytes())["receipt"])
    arguments = ["--sdk-receipt", sdk, "--output", output / "plugin-batch", "--jobs", jobs]
    for option, value in (("--git-commit", git_commit), ("--maa-archive", maa_archive)):
        if value is not None:
            arguments.extend([option, value])
    if release:
        arguments.append("--release")
    for name in selected:
        arguments.extend(["--extension", name])
    if not selected:
        report.update(packages=[], sdkReceipt=str(sdk))
        return
    python("plugin-batch", consumer, "tooling/build_plugins_batch.py", *arguments)
    batch = json.loads((output / "plugin-batch/batch-current.json").read_bytes())
    if batch.get("format") != "nexus.plugins.batch" or batch.get("version") != 1 or batch.get("status") != "PASS":
        raise ValueError("Plugin batch receipt did not qualify")
    report.update(packages=batch["packages"], sdkReceipt=str(sdk), pluginBatch=batch["receipt"])
