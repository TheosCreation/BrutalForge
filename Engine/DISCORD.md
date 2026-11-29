# Discord Rich Presence

The editor and games have separate Discord applications and settings. Presence
uses the locally running Discord desktop client through IPC. It does not need
a bot, client secret, Discord login, or a native SDK DLL.

## Editor

BrutalForge bundles its editor Application ID, `1447035494872387758`.
Enable or disable **Show editor activity in Discord** under
**Project > Preferences > Discord Rich Presence**. Presence is enabled by default;
existing preferences that explicitly disabled it stay disabled. No per-user
Discord application setup is needed. The Application ID field allows a custom
override when developing an editor fork.

The editor displays the project name, scene name, Editing/Playing/Paused state,
and elapsed session time. Disable the checkbox to stop sharing these names.
Preferences apply without restarting. The main editor owns the presence;
separate prefab windows and embedded Play sessions do not replace it.

## Games

Games start with Discord presence **disabled**. In **Project > Player Settings >
Discord Rich Presence**, enable the game setting, enter the game's own
Application ID, and optionally set activity details and a large image key and
hover text. Save Player Settings. Image keys must match artwork uploaded to
that application's Rich Presence assets.

These values are stored with the project's existing `ProjectSettings/Player.json`
and included in player builds. The standard `ScenePlayer` and the You're Here Again
player start/stop presence automatically. Embedded editor Play suppresses game
presence so the editor keeps control. Standalone games use the game's identity.

Game code can update the state while keeping the configured details, artwork,
and elapsed timer:

```csharp
using BrutalForge.Runtime.Platform;

DiscordServices.SetState("Exploring the foundry");
DiscordServices.SetState("Paused");
```

For a fully customized activity, or to clear it during a session:

```csharp
DiscordServices.Current?.SetActivity(new DiscordActivity(
    Details: "Survival",
    State: "Wave 12",
    LargeImage: "foundry",
    LargeImageText: "The Foundry",
    StartedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

DiscordServices.Current?.Clear();
```

Custom player entrypoints can use the same lifecycle:

```csharp
using var discord = DiscordServices.StartSession(startup.Settings, connection.Attached);
```

`DiscordServices.Current` is null when disabled or suppressed. Missing Discord
does not block the editor or game: the background client retries automatically,
retains the latest activity, answers IPC pings, and restores presence after a
reconnect. Identical updates are suppressed; changed activities are coalesced
and sent at most once every 15 seconds. Disposing a connected client sends a
bounded best-effort clear before closing its connection.

Protocol references: Discord's [RPC over IPC documentation](https://discord.com/developers/docs/topics/rpc)
and [Rich Presence IPC guide](https://github.com/discord/discord-rpc/blob/master/documentation/hard-mode.md).

Run `dotnet run --project Games/Tests/BrutalForge.Tests -- --discord-presence-test`
for the local IPC protocol and project-settings checks. A live Discord presence
still requires an actual registered Application ID and the desktop client.
