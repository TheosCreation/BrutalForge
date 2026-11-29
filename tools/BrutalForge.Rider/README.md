# BrutalForge for Rider

Adds **New BrutalForge Game…** directly to the solution explorer context menu and
its **Add** submenu. Open the engine workspace's `.slnx`, right-click **Games**,
choose the action, and enter a game name. The action generates
`Games/<Name>` using `BrutalForge.Cli` and the shared `Templates/EmptyGame` template.
It then adds the Game, Editor and Player projects under `/Games/<Name>/` in the
open solution. Rider reloads the saved solution change.

This action replaces the standard **Add → New Project** workflow for games.
Rider's standard template action still ignores generated solution folder layouts
when adding multiple projects to an existing solution.

Build and install against Rider 2026.3 or later on Windows:

```powershell
./Tools/Build-RiderPlugin.ps1 -Install
# Optional: -RiderHome C:/path/to/Rider
```

Restart Rider after installation. The installer uses the installed Rider's SDK
and bundled Java compiler, runs the solution layout checks, writes
`.build/BrutalForge.Rider.zip`, and installs the plugin into that Rider version's
user plugins directory. No engine workspace path is baked into the plugin.
The zip can also be installed through Rider's **Plugins → Install Plugin from Disk**.

Creation runs in the background. Solution edits use the latest IDE document so
edits made while generation runs are preserved. An existing destination or
solution folder is rejected. If adding projects fails after generation, the
generated game is retained and the error includes its location. Only the open
solution is changed; other solution files in the workspace remain independent.
