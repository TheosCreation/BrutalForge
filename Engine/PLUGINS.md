# Plugins and audio backends

Open **Project > Package Manager** to search the available plugin database, filter
installed packages, install/remove packages and enable/disable project plugins.
OpenAL Soft is built in. The bundled catalog also offers the optional FMOD adapter.
The manager runs downloads in the background and reports errors in its window.

Under **Registries**, add an HTTPS catalog URL or a local `catalog.json`. A registry
is a JSON document with `version: 1` and a `plugins` array. Each entry contains the
fields from `Plugins/BrutalForge.Audio.Fmod/plugin.json`, plus `downloadUrl` and a
SHA-256 `sha256` for the package archive. Relative download URLs resolve against
the catalog URL. This is a file-based registry format; no hosted public service
or account is required. The bundled catalog is the initial database, rather than
a claim to list plugins hosted on other services.

Packages are ZIP archives with the `.bfplugin` extension and a root `plugin.json`.
They declare a stable id, version, plugin API version (currently 1), optional
platforms, entry assembly/type and optional separately supplied native runtime.
The installer validates checksums, identity, compatibility and archive paths,
rejects symlinks/traversal, limits download/extracted sizes, and updates the lock
only after extraction succeeds. Local packages can be installed through
**Install from file...**. Only install packages from sources you trust: enabled
plugin assemblies run inside the player on its next launch.

`Packages/packages.lock.json` and `ProjectSettings/plugin-registries.json` belong
in Git. Downloaded files live under `Packages/Installed/<id>/<version>` and are
ignored. Plugin changes apply on the next Play session. Stop Play before changing
packages. Remove the installed version before installing another version; this
first package-manager version does not resolve dependency graphs automatically.

Players load enabled project plugins through `IEnginePlugin.Initialize` and
`PluginContext`. `PluginContext.RegisterAudioBackend` adds an `IAudioBackendFactory`.
The shared engine handles audio cues, asset caches, voice limits, pitch variation,
listener orientation, loops, music, volumes, and switching between backends.

Published players contain only enabled installed plugins under `Plugins`, with
their lock file and required native runtimes. Missing required runtimes fail the
publish. Republishing removes stale plugin output, including disabled plugins.
The default player has OpenAL and no FMOD managed/native dependency.

## Audio settings

In the game, **Options > Audio > Audio Engine** lists ready installed backends and
switches immediately. Music resumes after a successful switch; persistent loops
return on the next update. A failed switch keeps the working backend. OpenAL is
the fallback when a saved optional backend is missing. Existing volume/mute
preferences remain supported. The backend choice is saved with audio preferences.

In the editor, **Project > Preferences > Audio** selects the engine for the next
Play session. The default is **OpenAL Soft (built in)**.

## Optional FMOD adapter

Install **FMOD Audio**, then use **Add runtime DLL...** to select `fmod.dll` from
your compatible Windows x64 FMOD Core SDK. This adapter uses the
`Ahwoo.BRUTAL.Fmod` 2026.10.3 binding / FMOD 2.03 API. FMOD's SDK/runtime licensing
terms apply. The downloadable adapter contains managed bindings and its notice;
it deliberately contains no proprietary `fmod.dll`. That DLL is copied only into
the installed project plugin, and only packaged if the plugin is enabled.
The adapter stays disabled until its runtime is added, so installing it alone
does not stop OpenAL or prevent Play. Adding the runtime enables the adapter.

Source: `Plugins/BrutalForge.Audio.Fmod`. Rebuild the optional registry archive
with `tools/Build-PluginPackages.ps1`. Windows editor builds do this automatically
when the adapter changes. The archive is generated and ignored by Git; the
catalog is copied with the editor. Publishing the core runtime/player does not
reference the adapter project.

## Packaged OpenAL

The current Windows x64 engine packages OpenAL Soft 1.25.2 dynamically as
`OpenAL32.dll`. Its license, notice and full corresponding source archive are
included under `ThirdParty/OpenALSoft`. `tools/Fetch-OpenAL.ps1` restores the pinned
upstream files and verifies their checksums. Other host platforms look for an
installed OpenAL Soft library; this change does not add native packages for them.
NVorbis and NLayer provide managed Ogg Vorbis and MP3 decoding; their MIT notices
are included. WAV decoding supports PCM 8/16/24/32-bit and float 32/64-bit.

Checks: `--audio-test`, `--audio-backend-test`, `--plugin-manager-test` and
`--ui-prefab-test` in `BrutalForge.Tests`.
