# ImGui entry points

Brutal.ImGui binds to C entry points such as `Begin`, `BeginChild_0` and `ImDrawList_AddLine`, which BRUTAL's own
imgui library exports. That library ships only for desktop, so `imgui_exports.cpp` recreates the entry points the
engine uses. `Native/BrutalShims` builds them together with Dear ImGui at the tag the bindings were generated from
(`RocketWerkz/imgui`, `v1.92.2-docking-brutal`).

- `exports.txt` lists the entry points. It is the union of the player and runtime native-usage scans.
- `generate_exports.py` writes `imgui_exports.cpp` from the bindings' generated P/Invoke files. Each one documents the
  C++ function it wraps. In the wrappers, references become pointers, member functions take the object first, and
  variadic text functions get `"%s"`.
- The generated file `static_assert`s the sizes of the structs the bindings read directly (`ImGuiIO`, `ImDrawList`, …),
  so a mismatched ImGui version or configuration fails to compile instead of corrupting memory.

To add an entry point, add its name to `exports.txt` and run:

```
python generate_exports.py <BRUTAL checkout>/Brutal.ImGui exports.txt imgui_exports.cpp
```
