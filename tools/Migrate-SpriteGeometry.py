#!/usr/bin/env python3
"""Restore authored atlas rectangles and tight mesh data on migrated Engine.Sprite assets.

The original sprite document at the selected git revision is the source of truth for mesh data.
Current CodeAsset values are otherwise preserved; --apply is required to write files.
"""
import argparse
import copy
import json
import subprocess
from pathlib import Path


MEMBER_TYPES = {
    "RectX": "int", "RectY": "int", "Width": "int", "Height": "int",
    "TextureWidth": "int", "TextureHeight": "int", "Pivot": "Brutal.Numerics:Brutal.Numerics.float2",
    "BorderLeft": "int", "BorderRight": "int", "BorderTop": "int", "BorderBottom": "int",
    "MeshPositions": "Brutal.Numerics:Brutal.Numerics.float2[]",
    "MeshUvs": "Brutal.Numerics:Brutal.Numerics.float2[]", "MeshIndices": "int[]",
}


def flat_children(element):
    return sorted(element.get("children", {}).values(), key=lambda child: child.get("order", 0))


def original_document(repo, relative, revision):
    result = subprocess.run(["git", "show", f"{revision}:{relative.as_posix()}"], cwd=repo,
                            stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    if result.returncode:
        return None
    try:
        return json.loads(result.stdout)
    except (UnicodeDecodeError, json.JSONDecodeError):
        return None


def scalar_pair(value):
    values = [float(part) for part in value.split()]
    if len(values) != 2:
        raise ValueError(f"Expected two coordinates, got {value!r}")
    return values


def repair(current, original):
    before = copy.deepcopy(current)
    attrs = original.get("attributes", {})
    if original.get("kind") != "sprite" or "rect" not in attrs or "textureSize" not in attrs:
        return False
    rect = [int(float(x)) for x in attrs["rect"].split()]
    texture_size = [int(float(x)) for x in attrs["textureSize"].split()]
    if len(rect) != 4 or len(texture_size) != 2 or rect[2] <= 0 or rect[3] <= 0:
        return False
    vertices = sorted((node for node in original.get("data", {}).values() if node.get("tag") == "vertex"),
                      key=lambda node: node.get("order", 0))
    positions = [scalar_pair(node["attributes"]["position"]) for node in vertices]
    uvs = [scalar_pair(node["attributes"]["uv"]) for node in vertices]
    indices_node = original.get("data", {}).get("indices")
    indices = [int(item) for item in indices_node.get("value", "").split()] if indices_node else []
    if not positions or len(positions) != len(uvs) or not indices or max(indices) >= len(positions):
        return False
    pivot_pixels = scalar_pair(attrs.get("pivot", f"{rect[2]/2} {rect[3]/2}"))
    border = [int(float(value)) for value in attrs.get("border", "0 0 0 0").split()]
    if len(border) != 4:
        border = [0, 0, 0, 0]
    values = {
        "RectX": rect[0], "RectY": rect[1], "Width": rect[2], "Height": rect[3],
        "TextureWidth": texture_size[0], "TextureHeight": texture_size[1],
        "Pivot": {"X": pivot_pixels[0] / rect[2], "Y": pivot_pixels[1] / rect[3]},
        # Unity sprite border is (left, bottom, right, top).
        "BorderLeft": border[0], "BorderRight": border[2], "BorderTop": border[3], "BorderBottom": border[1],
        "MeshPositions": [{"X": x, "Y": y} for x, y in positions],
        "MeshUvs": [{"X": x, "Y": y} for x, y in uvs], "MeshIndices": indices,
    }
    data = current.setdefault("data", {})
    next_order = max((node.get("order", -1) for node in data.values()), default=-1) + 1
    existing_by_name = {node.get("attributes", {}).get("name"): node for node in data.values()
                        if node.get("tag") == "property"}
    for name, value in values.items():
        node = existing_by_name.get(name)
        if node is None:
            node = {"tag": "property", "order": next_order, "attributes": {}, "value": "", "children": {}}
            next_order += 1
            data[f"property:{name}"] = node
        node["attributes"].update({"authoring": "json", "memberType": MEMBER_TYPES[name],
                                   "name": name, "type": "json"})
        node["value"] = json.dumps(value, separators=(",", ":"), ensure_ascii=False)
    return current != before


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--assets-root", type=Path, default=Path("Games/YoureHereAgain/Assets/Game"))
    parser.add_argument("--revision", default="HEAD", help="Git revision containing the pre-migration sprite files")
    parser.add_argument("--apply", action="store_true", help="Write repaired sprite documents")
    args = parser.parse_args()
    repo = Path(subprocess.check_output(["git", "rev-parse", "--show-toplevel"], text=True).strip())
    assets_root = (repo / args.assets_root).resolve() if not args.assets_root.is_absolute() else args.assets_root.resolve()
    catalog_path = assets_root / "assets.json"
    catalog = json.loads(catalog_path.read_text(encoding="utf-8-sig"))
    sprites = [entry for entry in catalog.get("data", {}).values()
               if entry.get("attributes", {}).get("type") == "Engine.Sprite"]
    restored = skipped = unchanged = 0
    for entry in sprites:
        relative = Path(entry["attributes"]["path"])
        current_path = assets_root / relative
        try:
            current = json.loads(current_path.read_text(encoding="utf-8-sig"))
        except (OSError, json.JSONDecodeError):
            skipped += 1
            continue
        if current.get("kind") != "data":
            skipped += 1
            continue
        original = original_document(repo, current_path.relative_to(repo), args.revision)
        if original is None:
            skipped += 1
            continue
        if not repair(current, original):
            unchanged += 1
            continue
        if args.apply:
            current_path.write_text(json.dumps(current, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        restored += 1
    mode = "Repaired" if args.apply else "Would repair"
    print(f"{mode} sprite atlas/mesh data for {restored} assets; unchanged {unchanged}; skipped {skipped}.")
    if not args.apply:
        print("Review the count, then rerun with --apply.")


if __name__ == "__main__":
    main()
