#define IMGUI_DEFINE_MATH_OPERATORS
#include "imgui.h"
#include "imgui_internal.h"
#undef IMGUI_API
#define IMGUI_API
#include "ImGuizmo.h"
#include "vendor/ImGuizmo/ImGuizmo.cpp"
#include <cstring>

// Link to BRUTAL's existing imgui.dll: no second ImGui runtime/context is created.
extern "C" {
__declspec(dllexport) bool bf_gizmo_initialize(ImGuiContext* context) {
    if (std::strcmp(ImGui::GetVersion(), IMGUI_VERSION) != 0) return false;
    ImGuizmo::SetImGuiContext(context); return true;
}
__declspec(dllexport) void bf_gizmo_begin() {
    // Camera navigation commits the current drag and prevents new handles from activating.
    ImGuizmo::Enable(!ImGui::GetIO().MouseDown[1]);
    ImGuizmo::BeginFrame();
}
__declspec(dllexport) void bf_gizmo_rect(ImDrawList* list,float x,float y,float width,float height) {
    ImGuizmo::SetDrawlist(list); ImGuizmo::SetRect(x,y,width,height); ImGuizmo::SetOrthographic(false);
}
__declspec(dllexport) bool bf_gizmo_manipulate(const float* view,const float* projection,int operation,int mode,float* model,const float* snap) {
    ImGuizmo::SetOrthographic(projection[15]>0.5f);
    static ImVec2 previousMouse;
    static ImVec2 precisionMouse;
    ImGuiIO& io=ImGui::GetIO();
    const ImVec2 actualMouse=io.MousePos;
    const bool wasUsing=ImGuizmo::IsUsing();
    if(wasUsing) {
        const float factor=io.KeyShift ? 0.1f : 1.0f;
        precisionMouse.x+=(actualMouse.x-previousMouse.x)*factor;
        precisionMouse.y+=(actualMouse.y-previousMouse.y)*factor;
        io.MousePos=precisionMouse;
    }
    const bool changed=ImGuizmo::Manipulate(view,projection,(ImGuizmo::OPERATION)operation,(ImGuizmo::MODE)mode,model,nullptr,io.KeyShift ? nullptr : snap);
    io.MousePos=actualMouse;
    if(!wasUsing && ImGuizmo::IsUsing()) precisionMouse=actualMouse;
    previousMouse=actualMouse;
    return changed;
}
__declspec(dllexport) bool bf_gizmo_bounds(const float* view,const float* projection,float* model,const float* bounds,const float* snap) {
    static ImVec2 previousMouse;
    static ImVec2 precisionMouse;
    ImGuiIO& io=ImGui::GetIO();
    const ImVec2 actualMouse=io.MousePos;
    const bool wasUsing=ImGuizmo::IsUsing();
    const float* activeSnap=snap;
    if(wasUsing) {
        const float factor=io.KeyShift ? 0.1f : 1.0f;
        precisionMouse.x+=(actualMouse.x-previousMouse.x)*factor;
        precisionMouse.y+=(actualMouse.y-previousMouse.y)*factor;
        io.MousePos=precisionMouse;
        if(snap && io.KeyShift) {
            activeSnap=nullptr;
        }
    }
    ImGuizmo::SetOrthographic(projection[15]>0.5f);
    const bool changed=ImGuizmo::Manipulate(view,projection,ImGuizmo::BOUNDS,ImGuizmo::LOCAL,model,nullptr,nullptr,bounds,activeSnap);
    io.MousePos=actualMouse;
    const bool usingBounds=ImGuizmo::IsUsing();
    if(!wasUsing && usingBounds) precisionMouse=actualMouse;
    previousMouse=actualMouse;
    return changed;
}
__declspec(dllexport) bool bf_gizmo_using() { return ImGuizmo::IsUsing(); }
__declspec(dllexport) bool bf_gizmo_over() { return ImGuizmo::IsOver() || ImGuizmo::gContext.mbOverGizmoHotspot; }
__declspec(dllexport) void bf_gizmo_bounds_color(unsigned int color) { ImGuizmo::SetBoundsColor(color); }
__declspec(dllexport) void bf_gizmo_view(float* view,const float* projection,float distance,float x,float y,float size) {
    float identity[16]={1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1};
    ImGuizmo::ViewManipulate(view,projection,(ImGuizmo::OPERATION)0,ImGuizmo::WORLD,identity,distance,ImVec2(x,y),ImVec2(size,size),0x40202020);
}
__declspec(dllexport) bool bf_gizmo_view_using() { return ImGuizmo::IsUsingViewManipulate(); }
}

