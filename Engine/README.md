# Engine development guide

BrutalForge.Runtime provides reusable scene, input, rendering, physics, audio, asset,
and UI services. BrutalForge.Editor provides authoring tools. Runtime must not depend
on editor or game assemblies. Editor.Contracts defines the extension boundary.

## Subsystem documentation

- [Runtime and component lifecycle](RUNTIME.md)
- [Scenes](SCENES.md)
- [Dependency injection and ownership](DEPENDENCY-INJECTION.md)
- [Input and frame phases](INPUT.md)
- [Events and UI bindings](EVENTS.md)
- [Rendering and loading](RENDERING-AND-LOADING.md)
- [Asset storage](ASSET-STORAGE.md)
- [Asset serialization](ASSET-SERIALIZATION.md)
- [Navigation](NAVIGATION.md)
- [State machines](STATE_MACHINES.md)
- [Scripting](SCRIPTING.md)
- [Plugins](PLUGINS.md)
- [Coding-agent MCP server](MCP.md)
- [Player settings](PLAYER-SETTINGS.md)
- [Editor animation](BrutalForge.Editor/ANIMATION.md)

## Code format

The repository `.editorconfig` defines C# formatting. Use four spaces, opening braces
on separate lines, and separate lines for separate statements. Preserve comments
when formatting. Run `dotnet format whitespace BrutalForge.slnx --no-restore` from
the repository root; add `--verify-no-changes` for a read-only formatting check.

## Documentation requirements

Document public types and members with XML comments describing their behavior.
Describe parameter units, coordinate spaces, return semantics, exceptional conditions,
thread restrictions, and disposal ownership where relevant. Use remarks for lifecycle
ordering and side effects. Avoid summaries that merely repeat the member name.

Document internal algorithms when their invariants, ordering, or failure handling
cannot be understood from names alone. Explain why a constraint exists; keep ordinary
control flow readable without narration. Update the linked subsystem guide when a
change alters architecture, ownership, persistence, or host integration.

The generated scripting reference is built by `tools/Build-ScriptReference.ps1`.
Generated reference pages complement these architecture guides; they do not replace
behavioral explanations or examples.
