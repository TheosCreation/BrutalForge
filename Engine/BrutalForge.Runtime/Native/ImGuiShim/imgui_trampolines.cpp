// Platform callbacks that return an ImVec2 go through native forwarders in BRUTAL's imgui library
// (Brutal.ImGui/Manual/Interop.cs, CreateTrampoline): the binding stores its managed function pointer in
// Platform_<Name>_ManagedFunctionPointer and gives ImGui the forwarder from Get_<Name>_InteropPointer.
#include "imgui.h"

#if defined(_WIN32)
#define BF_IMGUI_EXPORT extern "C" __declspec(dllexport)
#else
#define BF_IMGUI_EXPORT extern "C" __attribute__((visibility("default")))
#endif

typedef ImVec2 (*BfViewportVec2)(ImGuiViewport*);

#define BF_IMGUI_TRAMPOLINE(Name)                                                                                     \
    BF_IMGUI_EXPORT BfViewportVec2 Platform_##Name##_ManagedFunctionPointer = nullptr;                                \
    static ImVec2 Name##_Interop(ImGuiViewport* viewport) { return Platform_##Name##_ManagedFunctionPointer(viewport); } \
    BF_IMGUI_EXPORT void* Get_##Name##_InteropPointer() { return reinterpret_cast<void*>(&Name##_Interop); }

BF_IMGUI_TRAMPOLINE(GetWindowPos)
BF_IMGUI_TRAMPOLINE(GetWindowSize)
BF_IMGUI_TRAMPOLINE(GetWindowFramebufferScale)
