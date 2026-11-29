`OpenAL32.dll` is the packaged OpenAL Soft 1.25.2 Windows x64 runtime.
Build and publish copy it beside the executable. Its notices, license and
corresponding source are under `ThirdParty/OpenALSoft`.

FMOD is an optional project plugin. Install it through Project > Package Manager
and add your SDK's `fmod.dll` to that plugin. The engine does not copy a legacy
`fmod.dll` placed in this directory.
