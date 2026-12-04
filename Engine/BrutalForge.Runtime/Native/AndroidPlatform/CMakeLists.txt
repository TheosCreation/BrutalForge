# BrutalForge Android platform libraries, built by tools/Build-Natives.ps1:
# - libglfw.so: GLFW 3.4 API on ANativeWindow + EGL + OpenGL ES (glfw_android.c)
# - libglad.so: the glad entry point Brutal.OpenGl checks before loading GL pointers itself (glad_android.c)
# GLFW_INCLUDE_DIR must hold GLFW/glfw3.h from GLFW 3.4 (the script clones it into .build/external/glfw).
cmake_minimum_required(VERSION 3.20)
project(BrutalForgeAndroidPlatform LANGUAGES C)
if(NOT ANDROID)
  message(FATAL_ERROR "The Android platform libraries build only with the Android NDK toolchain.")
endif()
set(GLFW_INCLUDE_DIR "" CACHE PATH "Directory containing GLFW/glfw3.h (GLFW 3.4)")

add_library(glfw SHARED glfw_android.c)
target_include_directories(glfw PRIVATE "${GLFW_INCLUDE_DIR}")
target_link_libraries(glfw PRIVATE EGL GLESv3 android log dl m)

add_library(glad SHARED glad_android.c)

foreach(target glfw glad)
  target_compile_options(${target} PRIVATE -fvisibility=hidden -Wall)
  target_link_options(${target} PRIVATE "-Wl,-z,max-page-size=16384")
endforeach()
