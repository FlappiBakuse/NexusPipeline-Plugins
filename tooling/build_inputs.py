"""Expose plugin build declarations and prepare their required binary inputs."""
import argparse
import json
from pathlib import Path
from native_inputs import maa_runtime
from source_snapshot import external_directory


def plugin_manifests(root):
    for kind in ("managed", "specialized"):
        for file in sorted((root / "plugins" / kind).glob("*/extension.json")):
            yield file.parent, json.loads(file.read_bytes())


def declarations(root):
    selected = json.loads((root / "tooling/build-policy.json").read_bytes())["bundledExtensions"]
    result = {}
    for folder, value in plugin_manifests(root):
        name = value["extensionId"]
        if name != folder.name or name in result:
            raise ValueError("Invalid or duplicate plugin build declaration: " + str(folder))
        result[name] = dict(kind=folder.parent.name, frontend=bool(value.get("frontend")),
            specialized=bool(value.get("specialized")), bundled=name in selected,
            native=bool(value.get("managed", {}).get("nativeLibraries")))
    if len(set(selected)) != len(selected) or set(selected) - result.keys():
        raise ValueError("Bundled plugin selection is invalid")
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--extension")
    parser.add_argument("--maa-archive", type=Path)
    parser.add_argument("--release", action="store_true")
    args = parser.parse_args()
    root = Path(__file__).resolve().parent.parent
    values = declarations(root)
    if not args.extension:
        print(json.dumps(values))
        return
    if not args.output or args.extension not in values or not values[args.extension]["native"]:
        raise ValueError("Declared native plugin and output required")
    output = external_directory(root, args.output)
    plugin = root / "plugins" / values[args.extension]["kind"] / args.extension
    print(json.dumps({"receipt": str(maa_runtime(plugin, output, offline_archive=args.maa_archive, release=args.release))}))


if __name__ == "__main__": main()
