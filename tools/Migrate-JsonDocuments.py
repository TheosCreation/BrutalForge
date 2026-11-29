"""Convert embedded prefab baselines to JSON records without rewriting their containing assets."""
import argparse
import json
from pathlib import Path
import re
import xml.etree.ElementTree as legacy


def record(element):
    children = list(element)
    if children and element.text and element.text.strip():
        raise ValueError("Mixed legacy content requires an explicit conversion")
    result = {"kind": element.tag, "properties": dict(element.attrib), "children": [record(child) for child in children]}
    if not children:
        result["value"] = element.text or ""
    return result


def replacements(value, output):
    if isinstance(value, dict):
        if value.get("tag") == "prefab-defaults" and isinstance(value.get("value"), str) and value["value"].lstrip().startswith("<"):
            original = value["value"]
            if "<!DOCTYPE" in original or "<!ENTITY" in original:
                raise ValueError("Legacy baselines cannot contain declarations")
            output[original] = json.dumps(record(legacy.fromstring(original)), ensure_ascii=False, separators=(",", ":"))
        for child in value.values():
            replacements(child, output)
    elif isinstance(value, list):
        for child in value:
            replacements(child, output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parents[1])
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    count = 0
    for folder in (args.root / "Games", args.root / "Engine"):
        for path in folder.rglob("*.json"):
            if any(part in {".cache", ".build", "bin", "obj", "artifacts"} for part in path.parts):
                continue
            source = path.read_text(encoding="utf-8-sig")
            if '"prefab-defaults"' not in source:
                continue
            changes = {}
            replacements(json.loads(source), changes)
            if not changes:
                continue
            def replace(match):
                old = json.loads(match[0])
                return json.dumps(changes[old], ensure_ascii=False) if old in changes else match[0]
            updated = re.sub(r'"(?:[^"\\]|\\.)*"', replace, source)
            json.loads(updated)
            if not args.check:
                path.write_bytes(updated.encode("utf-8"))
            count += 1
    print(f"{'Remaining' if args.check else 'Migrated'} embedded prefab baselines: {count} files")
    return 1 if args.check and count else 0


if __name__ == "__main__":
    raise SystemExit(main())
