cmake_minimum_required(VERSION 3.22)
project(BrutalForgeShims C CXX)
# Native libraries Brutal.* bindings call that BRUTAL ships only for desktop platforms, rebuilt from their upstream
# sources: imgui (Dear ImGui with the C entry points in ../ImGuiShim), stb and gli. Sources come from
# tools/Build-Natives.ps1.
set(IMGUI_SOURCE_DIR "" CACHE PATH "Dear ImGui checkout (RocketWerkz/imgui, the tag Brutal.ImGui was generated from)")
set(STB_SOURCE_DIR "" CACHE PATH "stb checkout")
set(GLI_SOURCE_DIR "" CACHE PATH "gli checkout")
set(GLM_SOURCE_DIR "" CACHE PATH "glm checkout")
set(CMAKE_CXX_STANDARD 17)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_CXX_VISIBILITY_PRESET hidden)

add_library(imgui SHARED
  "${IMGUI_SOURCE_DIR}/imgui.cpp" "${IMGUI_SOURCE_DIR}/imgui_draw.cpp" "${IMGUI_SOURCE_DIR}/imgui_tables.cpp"
  "${IMGUI_SOURCE_DIR}/imgui_widgets.cpp" "${IMGUI_SOURCE_DIR}/imgui_demo.cpp" ../ImGuiShim/imgui_exports.cpp ../ImGuiShim/imgui_trampolines.cpp)
target_include_directories(imgui PRIVATE "${IMGUI_SOURCE_DIR}")
# The configuration BRUTAL builds imgui with; the struct-size checks in imgui_exports.cpp fail without it.
target_compile_definitions(imgui PRIVATE IMGUI_DISABLE_OBSOLETE_FUNCTIONS IMGUI_USE_WCHAR32)

add_library(stb SHARED stb.c)
target_include_directories(stb PRIVATE "${STB_SOURCE_DIR}")
if(NOT MSVC)
  target_link_libraries(stb PRIVATE m)
endif()

add_library(gli SHARED gli.cpp)
target_include_directories(gli PRIVATE "${GLI_SOURCE_DIR}" "${GLM_SOURCE_DIR}")
target_compile_definitions(gli PRIVATE GLM_FORCE_SILENT_WARNINGS GLM_ENABLE_EXPERIMENTAL)
