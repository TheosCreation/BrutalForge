# Asset serialization unification ([JsonSerialization] for AssetNode)

Status: **Phases 1–2 implemented.** `CodeAsset` data and Sprite assets use the same
`[JsonSerialization]`-driven member encoding as scene components. Existing Sprite assets have been
migrated while preserving their atlas rectangles and authored tight meshes.

Related docs: [RUNTIME.md](RUNTIME.md) (engine boundaries, typed references), the gameplay README
(native data assets), [BrutalForge.Runtime/Assets/CodeAsset.cs](BrutalForge.Runtime/Assets/CodeAsset.cs).

## Where serialization lives today

Three tiers share one policy but not one pipeline:

| Tier | Member discovery | Storage | Entry points |
| --- | --- | --- | --- |
| Scene components | `ComponentAuthoring.DiscoverMembers` (`[JsonSerialization]` for non-public, `MemberName` overrides) | `AssetNode` component docs: `field` (references) + `property authoring="json"` (values) | `ComponentAuthoring.Template/Apply`, `ComponentDocument` |
| CodeAssets (`Attack`, `MusicTrack`, `Sprite`, ...) | shared `AuthoringMembers`/`ComponentAuthoring` rules | `AssetNode` `data` docs: component-style `field` references + `property authoring="json"` values | `CodeAsset.ToDocument/ReadObject` |
| Document assets (`GameObject`, `Material`, `StateController`, `MeshAsset`, `AudioClip`) | none — hand-authored documents | `AssetNode` documents with type-specific shapes (prefab scenes, material settings, ...) | `GameAssetCatalog.ResolveAsset`, editors, `AssetInlineSerialization` |

The shared policy is `SerializationRules` (`IsAsset`, `IsComponent`, `IsReference`/`ReferenceOverride`)
plus `AssetReferenceSerialization` converters (`Reference`/`Inline`, numeric options). Both the
component and CodeAsset tiers consume them; the document-asset tier bypasses member reflection
entirely.

Consequences of the split:

- `CodeAsset.ToDocument/ReadObject` duplicates `ComponentAuthoring` logic (two `Settings`/member
  discovery implementations, two authoring field encodings) with subtle differences (CodeAsset uses
  `kind="Json"` payloads; components use `authoring="json"` + `memberType`).
- Sprite atlas rectangles, texture dimensions, pivot, PPU, 9-slice borders, and tight mesh geometry
  are typed `[JsonSerialization]` members. Tight vertex/UV/index data must be preserved: atlas and
  custom-mesh sprites cannot be reconstructed as a full-texture quad from rect metadata alone.
- Editors hand-build asset documents (`SpriteAuthoring.Create`, `CodeAssetCreation`, ...), so every
  new asset type re-implements creation, saving, and catalog insertion.

## Target state

One member-driven pipeline for every persisted asset:

1. **One authoring engine.** `CodeAsset` document IO delegates to the same member schema and field
   encoding the component tier uses (either by absorbing `ComponentAuthoring`'s document encoding or
   extracting a shared `AuthoringDocument` core both consume). `[JsonSerialization]` name overrides,
   `ReferenceOverride`, flatten metadata, and `AssetReferenceSerialization` converters behave
   identically for components and assets.
2. **One persisted-asset base.** `CodeAsset` is the base for authored asset data and uses the same
   member engine and document encoding as scene components (see decisions above). Assets currently
   persisted as raw `AssetNode` shapes — starting with `Sprite` — become typed CodeAssets:
   - Authored members: texture reference, rect, texture size, pivot, PPU, 9-slice borders, and
     optional tight mesh positions/UVs/indices. Geometry is generated only for newly-authored
     rectangular sprites; imported tight meshes are retained exactly.
   - The catalog type stays `Engine.Sprite`; IDs and `.sprite.json` paths are preserved.
3. **One catalog loader path.** `GameAssetCatalog.ResolveAsset` reads document assets through the
   shared authoring apply (resolve = catalog), keeping the existing special cases only for truly
   non-document assets (`MeshAsset`, `AudioClip` byte resources) and prefab scene documents
   (`GameObject`).
4. **Editor reuse.** Creation dialogs and inspectors build from member templates instead of
   hand-written XML; the sprite inspector gains typed texture reference + 9-slice fields for free.

## Risks

- **Format churn:** hundreds of `.sprite.json` files plus `.bfbin` packaging read them; any schema
  change needs read-time compatibility and a `--packaged-content-test` run.
- **Catalog identity:** `GameAssetCatalog.ResolveAsset` branches on `asset.Type` strings; the
  `Engine.Sprite` catalog type and duration/source metadata must not change.
- **Embedded/inline snapshots:** `AssetInlineSerialization` and `StateController` embedded documents
  must keep resolving through `CodeStateAuthoring.ApplyResolved`.
- **Editor defaults:** `ComponentDocument.CreateTemplate<T>` invariants (defaults live in C#
  initializers, not duplicated templates) must carry over to asset authoring.
- **Undo/diff:** document-level undo compares `AssetNode` text; only imported/authored tight mesh
  data belongs in the document. Rectangular sprite geometry should stay derived to avoid noise.

## Decisions (Theo, 2026-10-30)

1. **`CodeAsset` becomes the persisted-asset base** ("the new `AssetObject`" for authored data):
   member-driven `[JsonSerialization]` authoring, the same member engine scene components use.
   Byte/scene-shaped assets (`MeshAsset`, `AudioClip`, `GameObject` prefab scenes) remain special
   `AssetObject` types because they are not settings-shaped.
2. **Namespace-qualified document type names**, matching scene-component naming; keep the
   `.sprite.json` extension and the `Engine.Sprite` catalog type so paths, IDs, and references do
   not churn.
3. **Eager migration tool**, idempotent and ID-preserving, rewrites existing asset documents to the
   unified schema. Prefer a runner flag (`--migrate-asset-documents`) implemented with the
   authoritative C# pipeline over a Python re-implementation, so migrated bytes are exactly what
   the loader would write.

## Phased plan

- **Phase 1 — one member engine.** Extract the member discovery shared by `ComponentAuthoring`,
  `CodeAsset.Settings`, `EventStructPayload`, and editors into a single source of truth; no
  on-disk change. Verify with `--typed-asset-references-test`, `--enemy-migration-test`,
  `--native-game-data-test`.
- **Phase 2 — one document encoding.** Implemented: `CodeAsset` documents use the component field
  encoding (`field` references + `property authoring="json"` values, namespace-qualified
  `data/@type`); the reader keeps a legacy branch and the migration flag rewrites catalog assets.
  Sprite is a typed CodeAsset; 727 Sprite docs were migrated, and atlas rectangles/tight meshes are
  restored by `tools/Migrate-SpriteGeometry.py` from their original documents.
- **Phase 3 — catalog + editor integration.** `GameAssetCatalog.ResolveAsset` routes CodeAssets
  through the shared apply; `SpriteAuthoring`/inspectors build from member templates; the 9-slice
  editor window consumes the typed fields. Verify with `--asset-creation-test`,
  `--content-move-test`, `--content-rename-test`, `--content-delete-test`, `--ui-prefab-test`, and
  `Build-Game.ps1 -LevelCount 3 -SmokeTest`.
- **Phase 4 — evaluate remaining document assets.** `Material`, `StateController`, `GameObject`
  may stay document-native; decide per type after Phase 2 experience. Do not force them into
  settings classes.

Next concrete step: Phase 1.
