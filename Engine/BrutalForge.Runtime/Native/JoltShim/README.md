# Jolt shim

`JoltShim.cpp` builds a `jolt` shared library that exports the C entry points Brutal.Jolt's `LibraryImport`s call. It exists because Ahwoo.BRUTAL.Jolt.Native ships only `win-x64`, `linux-x64` and `osx-arm64`, and the source of its wrapper is not published. With the shim, Android (`android-arm64`) runs the unchanged managed bindings.

Build it with `tools/Build-Natives.ps1 -RuntimeIdentifier android-arm64`. The output is `.build/natives/android-arm64/libjolt.so`.

## Export set

The shim implements only the entry points the engine can reach, not all 3,237 that the package exports. To list them, scan the compiled `BrutalForge.Runtime.dll` and follow calls into `Brutal.Jolt.dll`, including `using` disposal of handle structs. A missing export fails at its first call with `EntryPointNotFoundException`. So a new Jolt call in `Physics/JoltWorld*.cs` needs a matching function here.

## Rules

- Jolt is pinned to the commit the bindings were generated from (`e77f175`, 5.6.0). Structs passed by pointer use Jolt's own memory layout, and `static_assert`s check that layout against the managed declarations.
- Ownership follows the bindings' doc comments: `Create` returns an owned handle, getters of by-value members return owned copies, and getters of references return borrowed handles.
- To check the shim on desktop, build it with `-RuntimeIdentifier win-x64`. Then put the resulting `jolt.dll` over `runtimes/win-x64/native/jolt.dll` in a copy of a test build and run the physics checks.
