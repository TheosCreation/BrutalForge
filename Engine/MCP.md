# Coding-agent MCP server

`BrutalForge.Mcp` is a local stdio MCP server built with the official C# SDK.
It uses engine document and catalog APIs. It runs separately from the editor and
reads saved project files; it cannot inspect unsaved changes or control Play mode.

## Build and connect

From the repository root:

```powershell
dotnet build Engine/BrutalForge.Mcp/BrutalForge.Mcp.csproj -c AttackValidation
```

Configure your MCP client with this server entry, replacing the absolute paths:

```json
{
  "mcpServers": {
    "brutalforge": {
      "command": "dotnet",
      "args": [
        "C:/path/to/HelloBrutal/.build/bin/BrutalForge.Mcp/AttackValidation/net10.0/BrutalForge.Mcp.dll",
        "--project",
        "C:/path/to/HelloBrutal/Games/YoureHereAgain/game.project.json"
      ]
    }
  }
}
```

The client launches the server and exchanges MCP messages over stdin/stdout.
Diagnostics go to stderr. No HTTP port, API key, or hosted service is required.
Client configuration formats differ; the command and arguments above are the
actual process invocation regardless of client.

## Tools

| Tool | Behavior |
| --- | --- |
| `project_info` | Project identity, configured scenes, and capability flags |
| `list_assets` | Paginated catalog search by name, ID, path, or type |
| `inspect_scene` | Paginated entity/component summary and file SHA256 |
| `inspect_entity` | Entity document including saved component values |
| `component_template` | Built-in engine component list or typed defaults |
| `rename_entity` | Optional saved-file rename with expected hash and backup |

Document paths may be absolute or relative to the project's asset root. Only JSON
documents inside that directory are accepted; linked paths are rejected. Tools
do not run component constructors or gameplay during inspection.

## Saved-file edits

The server defaults to read-only. Add `--allow-writes` to enable `rename_entity`.
First call `inspect_scene`, then pass its `Sha256` as `expectedSha256`. Stale hashes
are rejected. Backups preserve the original bytes under the project's
`.build/McpBackups` directory. The tool returns the backup path and resulting hash.

Close the affected document in the editor before editing through this server.
These edits are not editor transactions and do not enter editor undo history.
The hash check detects changes before editing but is not an interprocess file lock.

## Verification and current limits

```powershell
pwsh -NoProfile -File tools/Test-McpServer.ps1
pwsh -NoProfile -File tools/Test-McpServer.ps1 -TestWrites -EditorSmoke
```

This exercises a real server process: protocol negotiation, tool discovery,
project/catalog/scene reads, invalid path rejection, read-only enforcement, and
protocol-only stdout. It does not launch a coding-agent application.

`-TestWrites` creates an isolated project under `.build/McpTests`, renames an entity
through the MCP protocol, reloads it through engine APIs, checks the backup bytes,
and rejects an edit with the stale hash. Add `-EditorSmoke` to launch the editor
against that edited fixture. Build `BrutalForge.Editor` in the same configuration
first. Fixtures are retained for inspection; authored game content is not changed.

Live scene edits through undo, runtime inspection, console streaming, Play control,
viewport capture, and build/test execution are not exposed yet. Those require an
editor bridge that dispatches operations on the editor thread; file tools must not
pretend to operate on that live state.

SDK reference: https://github.com/modelcontextprotocol/csharp-sdk
