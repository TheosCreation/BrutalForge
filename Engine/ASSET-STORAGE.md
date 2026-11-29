# Editable assets and compiled caches

Project-owned documents use version-1 `brutalforge.asset` JSON, including project
settings, asset catalogs, imported metadata, scenes, prefabs, and authored data.
XML is accepted only as a legacy import/compatibility format; editor and import
tools write JSON.

## Source format and Git

`entities` is a dictionary keyed by the object's permanent ID. Each record has a
`parentId`, a sibling `order` rank, its attributes and non-component data.
`components` is a separate dictionary keyed by component ID, with an `entityId`
owner, order, attributes and property data. Imported components without an ID use a
deterministic storage key. Existing IDs, references, unknown fields, coordinates and
meaningful ordering survive migration. Non-entity extension data remains structured
under `data`; no scene entity is nested inside another entity in the source file.

Dictionary keys use ordinal sorting. Saves are UTF-8, indented, LF and atomic. A
no-change save produces identical bytes. Save preserves existing sibling ranks;
insertions, deletions and reparenting do not renumber unrelated records. Moving a
sibling assigns a rank between neighbors. Source validation rejects duplicate JSON
keys/IDs, missing parents or component owners, cycles and conflicting sibling ranks.
Conflicting ordering in a Git merge must be resolved explicitly.

Track JSON sources, project/catalog files, schemas, compiler code and original assets.
Ignore `.cache/`, `.build/` and `.bfbin` outputs. Original textures/models/audio and
other binary source assets still belong in Git or Git LFS. `.gitattributes` declares
JSON/XML/FBS as LF text and BF binaries as binary. No custom merge driver is required
or silently installed; ordinary three-way merges work for independent edits. Same-field
edits and delete-versus-edit conflicts still require resolution and validation.

## Loading and cooking

`AssetDocument` is the shared source reader/writer used by both the editor and player.
It hashes the source bytes and uses a compiled cache under the owning project's
`.cache/assets/`. Missing, stale or corrupt caches rebuild from the source. The cache
identity includes the source content hash, schema hash, format/compiler version and
pinned FlatBuffers version. Referenced documents are compiled independently; referenced
asset contents are not embedded in a parent's cache.

The binary is a genuine FlatBuffers document with structured element and attribute
tables and a `BFAS` file identifier. It is not JSON text in a binary envelope. A
schema-specific bounds verifier checks binary tables, offsets, vectors, strings and
the parent graph. The pinned upstream C# verifier has an absolute-position Int16
overflow on large buffers; our validator retains 32-bit positions throughout.

The current editor/game APIs use the in-memory JSON node model (AssetNode).
Binary loading reconstructs that model; this is not an allocation-free scene system.
The persistence boundary allows a later native runtime representation without another
authoring-file migration. No performance claim replaces profiling.

Open/edit/save and Play snapshots use the new storage layer. A packaged scene may
resolve `Main.scene.json` to `Main.scene.json.bfbin` when only the binary exists.
Compiled files are read-only: edit and save their JSON sources.

```powershell
# Validate and convert all project XML data, preserving IDs and references.
dotnet run --project Engine/BrutalForge.Cli -- migrate-assets Games/YoureHereAgain/game.project.json --dry-run
dotnet run --project Engine/BrutalForge.Cli -- migrate-assets Games/YoureHereAgain/game.project.json

# Explicitly rebuild local binary caches, or generate binaries into another directory.
dotnet run --project Engine/BrutalForge.Cli -- cook-assets Games/YoureHereAgain/game.project.json
dotnet run --project Engine/BrutalForge.Cli -- cook-assets Games/YoureHereAgain/game.project.json --output .build/cooked
```

Migration validates every non-hidden legacy XML document in the project, rewrites
references in XML and native JSON sources, and checks round-trip equivalence and deterministic
serialization before replacing anything. It stages files and keeps originals plus a
mapping in `.cache/migrations/<run>/`; installation errors restore originals. It refuses
to overwrite a JSON source when an XML peer also exists. Resolve reimport collisions
explicitly so native edits cannot be overwritten by a fresh export.

## Published games and schema changes

The supplied Player projects import `BrutalForge.AssetCooking.targets`. Publishing
creates a loose content directory that preserves per-asset files and paths, compiles
native JSON assets to individual `.bfbin` files, and removes only their packaged JSON
copies. It writes `content.json` with the packaged file sizes and SHA-256 hashes.
Project source JSON is untouched. Asset catalogs contain metadata only: image, audio,
mesh, scene, and other payloads are read when requested rather than loaded as one
archive. The renderer releases scene textures when the scene changes; no per-asset
bundle assignment is required. Ordinary non-native JSON and legacy import assets remain
in the package. Hidden editor scratch/cache folders are excluded. Build Player in the
editor uses the same publish target. Set `SkipAssetCooking=true` only for explicit
diagnostics; normal publishing cooks assets automatically.

### Content directories and mods

Content stays as ordinary files in a directory, with `assets.json` as the small
ID-to-path catalog. A mod is a folder under `Assets/Game/Mods/<mod-id>/` containing a
`mod.json`, an `assets.json`, and only the files it adds or replaces. Copying a mod
folder into `Mods` mounts it at startup; it does not execute mod code. Mod assets use
paths relative to their mod folder. New IDs are added automatically. Replacing an
existing ID must be explicit:

```json
{
  "format": "brutalforge.mod",
  "version": 1,
  "id": "example.mod",
  "name": "Example Mod",
  "priority": 10,
  "overrides": ["asset-id-to-replace"]
}
```

Mods are applied in ascending priority, then ID order; a later mod can override a base
asset or earlier mod only by listing that ID in `overrides`. Invalid paths, missing
files, undeclared collisions, and unsupported manifests fail with diagnostics. Use the
editor to create/edit JSON assets and catalogs, then distribute the mod folder or cook
it for binary-only delivery:

```powershell
dotnet run --project Engine/BrutalForge.Cli -- package-mod path/to/example.mod path/to/Mods
```

The resulting folder includes a `content.json` hash manifest and mounts the same way.
Because assets remain separate files, mods can replace or add individual assets
without rebuilding or downloading a monolithic archive.

The FlatBuffers schema and generated C# are checked in. The runtime package and
compiler are pinned to 25.2.10. Run `tools/Generate-AssetSchema.ps1` after changing
`Documents/Schemas/asset.fbs`; it downloads a checksum-verified compiler into `.build/`.
Schema changes invalidate caches automatically. Bump the compiler identity for a
semantic cooker change that alters the meaning of an unchanged schema.

Verification: `--asset-storage-test` exercises deterministic round trips, unknown
data, sparse ordering, malformed merges, an actual Git merge, large binary buffers,
invalid offsets, stale/corrupt cache rebuilding, binary-only loading, editor saves,
and project migration. Existing scene, gameplay, UI and authoring checks cover the
converted project. The new-game template builds and loads its binary scene. The full
game publishes 4,896 native documents as binary-only assets in a loose content
directory; the published binary-only game passes the 120-frame render smoke.
