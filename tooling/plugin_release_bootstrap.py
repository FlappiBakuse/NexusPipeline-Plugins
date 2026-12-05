"""Replace the pinned legacy distribution with the empty stable v1 baseline."""
import argparse
import json
from pathlib import Path
import sys

from ci_plan import source_identity
from plugin_release_check import writer_control
from plugin_release_git import REPOSITORY, blob, commit, head, tree
from plugin_release_inputs import CATALOG, STATE
from plugin_release_payload import METADATA
from plugin_release_publish import expected_tree, publish_tree
from release_candidate import parse
from release_github import GitHub
from release_provenance import require, sha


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


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--expected-main", required=True)
    parser.add_argument("--publish", action="store_true")
    args = parser.parse_args()
    try:
        if args.publish:
            control = writer_control(kind="stable")
            source_identity(Path(__file__).resolve().parents[1], control["workflowCommit"])
            require(control["workflowCommit"] == args.expected_main, "Bootstrap requires the dispatched main commit")
        print(json.dumps(bootstrap_stable(GitHub(token=None), args.expected_main, args.publish), indent=2))
        return 0
    except (OSError, ValueError, KeyError) as error:
        print("ERROR: " + str(error), file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
