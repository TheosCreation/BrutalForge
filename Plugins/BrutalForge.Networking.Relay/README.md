# Hosted Lobby Relay

Optional short-code lobby and UDP relay provider for BrutalForge. The same client distribution can host or join. A host launches its separate local server process and registers an outbound relay connection; guests join by eight-character code. RakNet datagrams pass through local UDP proxies unchanged. Gameplay and Opus voice use the same relay route, without converting UDP traffic into a TCP stream.

The shared service lives in `Services/BrutalForge.LobbyRelay`. A public service is required for friends on different networks. Lobby HTTP and relay UDP must both be reachable; players do not need inbound port forwarding. Set `Games/WalkingSim/ProjectSettings/multiplayer.json` to the service's public base URL before distributing the game. It is intentionally blank until a service is deployed. Local development can use `http://127.0.0.1:47000` or `--lobby-service`.

Each room has a private host token, guest tokens, heartbeats, capacity limits and idle cleanup. The service assigns peer routes, limits datagram sizes/rates and rejects cross-room targets. The host's game server remains authoritative; the local host player is an ordinary client. Losing the host closes the room; host migration is not implemented.

Build/install just this plugin (not a game client):

```powershell
pwsh -File tools/Build-RelayPackage.ps1 -Configuration AttackValidation -InstallWalkingSim
```
