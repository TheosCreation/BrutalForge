# BrutalForge Jolt shim: a `jolt` shared library exporting the C entry points that Brutal.Jolt's
# LibraryImports call, limited to the ones the engine reaches (see README.md). It lets platforms that
# Ahwoo.BRUTAL.Jolt.Native does not ship (android-arm64) use the unchanged managed bindings.
#
# Built by tools/Build-Natives.ps1. JOLT_SOURCE_DIR must point at a JoltPhysics checkout of the commit
# the bindings were generated from (JOLT_COMMIT below); the script clones it into .build/external.
cmake_minimum_required(VERSION 3.20)
project(BrutalForgeJoltShim LANGUAGES CXX)

set(JOLT_COMMIT e77f175595e64cb44218cc9d9d56fc365ad0e36a)
set(JOLT_SOURCE_DIR "" CACHE PATH "JoltPhysics checkout at commit ${JOLT_COMMIT}")
if(NOT EXISTS "${JOLT_SOURCE_DIR}/Jolt/Jolt.cmake")
  message(FATAL_ERROR "Set JOLT_SOURCE_DIR to a JoltPhysics checkout (commit ${JOLT_COMMIT}).")
endif()

set(CMAKE_CXX_STANDARD 17)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)

# Release-style Jolt: no asserts, debug renderer or profiler, single precision, 16-bit object layers.
set(USE_ASSERTS OFF CACHE BOOL "" FORCE)
set(DOUBLE_PRECISION OFF CACHE BOOL "" FORCE)
set(OBJECT_LAYER_BITS 16 CACHE STRING "" FORCE)
set(DEBUG_RENDERER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "" FORCE)
set(PROFILER_IN_DEBUG_AND_RELEASE OFF CACHE BOOL "" FORCE)
set(ENABLE_ALL_WARNINGS OFF CACHE BOOL "" FORCE)
set(ENABLE_INSTALL OFF CACHE BOOL "" FORCE)
set(INTERPROCEDURAL_OPTIMIZATION OFF CACHE BOOL "" FORCE)
set(FLOATING_POINT_EXCEPTIONS_ENABLED OFF CACHE BOOL "" FORCE)
set(GENERATE_DEBUG_SYMBOLS OFF CACHE BOOL "" FORCE)
set(USE_STATIC_MSVC_RUNTIME_LIBRARY ON CACHE BOOL "" FORCE)
set(JPH_USE_DX12 OFF CACHE BOOL "" FORCE)
set(JPH_USE_VK OFF CACHE BOOL "" FORCE)
set(JPH_USE_MTL OFF CACHE BOOL "" FORCE)
foreach(target UNIT_TESTS HELLO_WORLD PERFORMANCE_TEST SAMPLES VIEWER)
  set(TARGET_${target} OFF CACHE BOOL "" FORCE)
endforeach()
# Desktop validation builds keep the x64 baseline the shipped package runs on (no AVX requirement).
if(CMAKE_SYSTEM_PROCESSOR MATCHES "AMD64|x86_64")
  foreach(feature AVX AVX2 AVX512 LZCNT TZCNT F16C FMADD)
    set(USE_${feature} OFF CACHE BOOL "" FORCE)
  endforeach()
endif()
set(JPH_BUILD_SHARED_LIBS OFF CACHE BOOL "" FORCE)

add_subdirectory("${JOLT_SOURCE_DIR}/Build" "${CMAKE_BINARY_DIR}/JoltPhysics" EXCLUDE_FROM_ALL)

add_library(jolt SHARED JoltShim.cpp)
target_link_libraries(jolt PRIVATE Jolt)
target_compile_definitions(jolt PRIVATE BRUTALFORGE_JOLT_SHIM_EXPORTS)
if(MSVC)
  set_property(TARGET jolt PROPERTY MSVC_RUNTIME_LIBRARY "MultiThreaded")
else()
  target_compile_options(jolt PRIVATE -fvisibility=hidden -Wno-invalid-offsetof)
  # Export only the shim's entry points, not the statically linked Jolt symbols.
  target_link_options(jolt PRIVATE "-Wl,--exclude-libs,ALL")
endif()
if(ANDROID)
  # 16 KB page alignment, required for Android 15+ devices.
  target_link_options(jolt PRIVATE "-Wl,-z,max-page-size=16384")
endif()
