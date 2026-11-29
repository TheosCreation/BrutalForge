"""Retire audited Unity rendering metadata and migrate live game data to CodeAssets.

Preserves IDs, authored values and unrelated catalog formatting. Re-running is a no-op.
Original changed files are backed up under ignored .build/NativeGameDataMigration.
"""
import json
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
ASSETS = ROOT / "Games/YoureHereAgain/Assets/Game"
BACKUP = ROOT / ".build/NativeGameDataMigration/before"
UNUSED = {"GameRequirements", "Easy", "Normal", "Hard", "Nightmare", "CircleStyle"}
MUSIC = {"MainMenuTrack": "MainMenuTrack", "SoundTrack_BlueHotdog": "BlueHotdog",
         "SoundTrack_SourCandy": "SourCandy", "ShutUpSO": "ShutUp"}


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def backup(path):
    destination = BACKUP / path.relative_to(ASSETS)
    if not destination.exists():
        destination.parent.mkdir(parents=True, exist_ok=True)
        destination.write_bytes(path.read_bytes())


def write(path, document):
    text = json.dumps(document, indent=2, ensure_ascii=False) + "\n"
    if path.exists():
        original = path.read_bytes()
        if original.decode("utf-8-sig").replace("\r\n", "\n") == text:
            return False
        backup(path)
        if b"\r\n" in original:
            text = text.replace("\n", "\r\n")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(text.encode("utf-8"))
    return True


def convert(document, family):
    source = {v["attributes"]["name"]: v for v in document["data"].values() if v.get("tag") == "field"}
    fields = {}

    def raw(name, fallback=""):
        field = source.get(name, {})
        return field.get("attributes", {}).get("ref", field.get("value", fallback))

    def number(name, fallback=0):
        return float(raw(name, str(fallback)))

    def add(name, value, kind="Float", reference=None):
        attributes = {"kind": kind, "name": name}
        if reference:
            attributes.update(kind="ObjectReference", assetType=reference, ref=value)
            text = ""
        elif kind == "Json":
            text = json.dumps(value, separators=(",", ":"))
        elif isinstance(value, bool):
            text = str(value).lower()
        else:
            text = str(value)
        fields["field:" + name] = {"tag": "field", "order": len(fields), "attributes": attributes, "value": text, "children": {}}

    if family == "MusicTrack":
        add("Clip", raw("calmClip"), reference="Engine.AudioClip")
    elif family == "FootstepSet":
        grounds = []
        for index in range(int(raw("footstepGroundAudioClips.Array.size"))):
            prefix = f"footstepGroundAudioClips.Array.data[{index}]"
            grounds.append({"Footsteps": [raw(f"{prefix}.audioClips.Array.data[{n}]") for n in range(int(raw(prefix + ".audioClips.Array.size")))],
                            "Land": raw(prefix + ".landClip"), "Slam": raw(prefix + ".slamClip")})
        add("Grounds", grounds, "Json")
    elif family == "ArrowStyle":
        add("ArrowHeadSprite", raw("arrowHeadSprite"), reference="Engine.Sprite")
        add("ArrowMaterial", raw("arrowMaterial"), reference="Engine.Material")
        for name, fallback in (("baseLineWidth", 1), ("baseHeadLength", 1), ("baseHeadRadius", 1),
                               ("targetOffsetMeters", 5), ("depthMetersFromCamera", 50), ("screenMargin", .03)):
            add(name[0].upper() + name[1:], number(name, fallback))
        add("UseProportionalScale", raw("useProportionalScale", "true").lower() == "true", "Boolean")
        for name, fallback in (("proportionalScale", 1), ("maxDrawLengthMeters", 150), ("drawSpeedMetersPerSecond", 150), ("fadeInSeconds", 1), ("fadeOutSeconds", 1)):
            minimum = number(name + ".min", fallback)
            add(name[0].upper() + name[1:], {"Min": minimum, "Max": number(name + ".max", minimum)}, "Json")
        add("ColorMode", "Rainbow" if int(raw("colorMode", "0")) == 1 else "Fixed", "Json")
        add("FixedColor", dict(zip("XYZW", map(float, raw("fixedColor", "1 1 1 1").split()))), "Json")
    else:
        raise ValueError(family)
    return {"format": "brutalforge.asset", "version": 1, "kind": "data", "attributes": {"type": family}, "entities": {}, "components": {}, "data": fields}


def main():
    catalog_path = ASSETS / "assets.json"
    catalog = read(catalog_path)
    removed = {}
    changed = {}
    migrations = []
    for key, node in catalog["data"].items():
        if node.get("tag") != "asset":
            continue
        asset = node["attributes"]
        path, name, typ = asset["path"], asset["name"], asset["type"]
        legacy_render = path.startswith("Rendering/") and re.search(r"_[0-9a-f]{32}_-?\d+\.json$", path) and (
            typ.startswith("Engine.Rendering.") or typ in {"PushPopLayerRenderFeature", "SupportedGraphicsApis"})
        if legacy_render or path.startswith("ScriptableObjects/") and name in UNUSED:
            removed[asset["id"]] = path
            continue
        if not path.startswith("ScriptableObjects/"):
            continue
        if name in MUSIC:
            family, destination = "MusicTrack", "Audio/Music/" + MUSIC[name] + ".json"
            if name == "ShutUpSO":
                asset["name"] = "ShutUp"
        elif name == "PlayerFootStepSet":
            family, destination = "FootstepSet", "Audio/Footsteps/PlayerFootsteps.json"
            asset["name"] = "PlayerFootsteps"
        elif name in {"ArrowStyle", "ArrowStyleQuick"}:
            family, destination = "ArrowStyle", "Presentation/Guidance/" + name + ".json"
        else:
            raise ValueError("Unaudited ScriptableObjects asset: " + path)
        target = ASSETS / destination
        if target.exists():
            raise FileExistsError("Refusing to overwrite existing asset: " + str(target))
        migrations.append((path, destination, convert(read(ASSETS / path), family)))
        asset.update(path=destination, type=family)
        changed[key] = ("asset:" + asset["name"] + "@" + destination, node)

    # Save the original bytes before changing any live data.
    for path in removed.values():
        if (ASSETS / path).exists():
            backup(ASSETS / path)
    for old, new, document in migrations:
        backup(ASSETS / old)
        write(ASSETS / new, document)

    removed_fields = 0
    changed_documents = 0

    def clean(value):
        nonlocal removed_fields
        if isinstance(value, dict):
            for key, child in list(value.items()):
                if isinstance(child, dict) and child.get("attributes", {}).get("ref") in removed:
                    del value[key]
                    removed_fields += 1
                elif isinstance(child, (dict, list)):
                    clean(child)
        elif isinstance(value, list):
            for child in value:
                clean(child)

    retiring = set(removed.values()) | {old for old, _, _ in migrations}
    for path in ASSETS.rglob("*.json"):
        if path == catalog_path or path.relative_to(ASSETS).as_posix() in retiring or ".cache" in path.parts:
            continue
        text = path.read_text(encoding="utf-8-sig")
        if not any(ident in text for ident in removed):
            continue
        document = json.loads(text)
        before = removed_fields
        clean(document)
        if removed_fields != before:
            changed_documents += write(path, document)

    # Retain the original text of every untouched catalog record.
    original = catalog_path.read_bytes()
    text = original.decode("utf-8-sig").replace("\r\n", "\n")
    data_start = text.index('"data": {')
    matches = list(re.finditer(r'^    ("(?:[^"\\]|\\.)*"):\s*', text[data_start:], re.MULTILINE))
    decoder = json.JSONDecoder()
    records, first, last = [], None, None
    for match in matches:
        start, value_start = data_start + match.start(), data_start + match.end()
        node, size = decoder.raw_decode(text[value_start:])
        end = value_start + size
        key = json.loads(match.group(1))
        if first is None:
            first = start
        last = end
        if node.get("attributes", {}).get("id") in removed:
            continue
        if key in changed:
            key, node = changed[key]
            body = json.dumps(node, indent=2, ensure_ascii=False).replace("\n", "\n    ")
            records.append("    " + json.dumps(key, ensure_ascii=False) + ": " + body)
        else:
            records.append(text[start:end])
    if removed or changed:
        result = text[:first] + ",\n".join(records) + text[last:]
        # Validate before replacing the catalog.
        json.loads(result)
        backup(catalog_path)
        if b"\r\n" in original:
            result = result.replace("\n", "\r\n")
        catalog_path.write_bytes(result.encode("utf-8"))
    for relative in retiring:
        path = (ASSETS / relative).resolve()
        if not path.is_relative_to(ASSETS.resolve()):
            raise ValueError("Asset path leaves project: " + relative)
        if path.exists():
            path.unlink()
    folder = ASSETS / "ScriptableObjects"
    if folder.exists() and not any(folder.iterdir()):
        folder.rmdir()
    print(f"Removed {len(removed)} unused assets; migrated {len(migrations)} native assets; removed {removed_fields} obsolete fields from {changed_documents} documents.")


if __name__ == "__main__":
    main()
