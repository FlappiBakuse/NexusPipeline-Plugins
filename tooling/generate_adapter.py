"""Combine the finite handwritten sources declared by one specialized plugin."""
import json
from pathlib import PurePosixPath
from source_snapshot import ordinary_path, sha
from localization import adapter_titles


def assemble_adapter(plugin):
    plugin = plugin.absolute()
    manifest = plugin / "adapter/sources.json"
    declared = ordinary_path(manifest).read_bytes()
    names = json.loads(declared)
    if not isinstance(names, list) or not 1 <= len(names) <= 32 or any(not isinstance(name, str) for name in names):
        raise ValueError("Adapter source list must contain one to 32 paths")
    if len({name.casefold() for name in names}) != len(names):
        raise ValueError("Adapter source list repeats a path")
    records = [{"path": "adapter/sources.json", "sha256": sha(declared)}]
    extension = ordinary_path(plugin / "extension.json").read_bytes()
    value = json.loads(extension)
    records.append({"path": "extension.json", "sha256": sha(extension)})
    localized, locale_records = adapter_titles(plugin, value)
    parts = [localized] if localized else []
    records.extend(locale_records)
    if "adapter-runtime/frameworks/maa-data.js" in names:
        entries = value["specialized"]["readOnlySources"]["entries"]
        parts.append(("const nexusReadOnlySources = new Set(" + json.dumps(entries, separators=(",", ":")) + ");\n").encode())
    for name in names:
        relative = PurePosixPath(name)
        shared = name.startswith(("adapter-runtime/core/", "adapter-runtime/frameworks/"))
        if relative.is_absolute() or ".." in relative.parts or "\\" in name or ":" in name or \
                not (name.startswith("adapter/") or shared) or relative.suffix != ".js":
            raise ValueError("Adapter source is not a portable handwritten JavaScript path")
        owner = plugin.parents[2] if shared else plugin
        data = ordinary_path(owner / name).read_bytes()
        text = data.decode("utf-8")
        if not text or "\r" in text or "\0" in text or text.startswith("\ufeff") or not text.endswith("\n"):
            raise ValueError("Adapter source must be nonempty UTF-8 with LF and no BOM or NUL")
        parts.append(data)
        records.append({"path": name, "sha256": sha(data)})
    actual = {path.relative_to(plugin).as_posix() for path in (plugin / "adapter").rglob("*.js")}
    if actual != {name for name in names if name.startswith("adapter/")}:
        raise ValueError("Adapter source list must own every JavaScript input")
    combined = b"\n".join(parts)
    if len(combined) > 262144:
        raise ValueError("Combined adapter exceeds the actual Host interpreter input bound")
    return combined, records
