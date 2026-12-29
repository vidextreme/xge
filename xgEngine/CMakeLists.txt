# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Cross-platform build of the native engine. On Windows the Visual Studio solution (XGE.slnx) stays the main build;
# this file mirrors its projects so the engine also builds on Linux and macOS.
#
#   cmake -S xgEngine -B build -G Ninja -DCMAKE_BUILD_TYPE=Debug
#   cmake --build build
#
# Output goes to gameroot/bin (XGE_OUTPUT_DIR). The managed projects are built with dotnet as part of the build
# (XGE_BUILD_MANAGED), and the reflection generator runs before the native targets that use its output.
cmake_minimum_required(VERSION 3.25)
project(XGE LANGUAGES C CXX)

set(XGE_ROOT ${CMAKE_CURRENT_SOURCE_DIR})
set(XGE_OUTPUT_DIR "${XGE_ROOT}/../gameroot/bin" CACHE PATH "Folder that receives xge, the engine modules and the managed assemblies")
option(XGE_BUILD_MANAGED "Build the managed projects (dotnet) with the native targets" ON)
# The renderer modules this system has, and the one xge uses when a config asks for one that isn't there.
if(WIN32)
    set(XGE_RENDERERS xgRendererDX12 xgRendererVulkan)
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    set(XGE_RENDERERS xgRendererVulkan)
else()
    set(XGE_RENDERERS)
endif()
set(XGE_DEFAULT_RENDERER "")
if(XGE_RENDERERS)
    list(GET XGE_RENDERERS 0 XGE_DEFAULT_RENDERER)
endif()
option(XGE_BUILD_RENDERERS "Build the renderer modules" ON)
option(XGE_BUILD_VERIFY "Build the native verify suites (tools/verify) into <build>/verify" ON)

get_filename_component(XGE_OUTPUT_DIR "${XGE_OUTPUT_DIR}" ABSOLUTE)
list(APPEND CMAKE_MODULE_PATH "${XGE_ROOT}/cmake")

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_POSITION_INDEPENDENT_CODE ON)
# DirectXMath and engine code access the same memory as different types, which MSVC allows. GCC and Clang would drop such
# writes in optimised builds (Vec3 results lost x and y).
if(NOT MSVC)
    add_compile_options(-fno-strict-aliasing)
endif()
set(CMAKE_CXX_VISIBILITY_PRESET hidden)
set(CMAKE_C_VISIBILITY_PRESET hidden)
set(CMAKE_VISIBILITY_INLINES_HIDDEN ON)

set(CMAKE_RUNTIME_OUTPUT_DIRECTORY ${XGE_OUTPUT_DIR})
set(CMAKE_LIBRARY_OUTPUT_DIRECTORY ${XGE_OUTPUT_DIR})
set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/lib)
foreach(config ${CMAKE_CONFIGURATION_TYPES} Debug Release RelWithDebInfo MinSizeRel)
    string(TOUPPER ${config} config)
    set(CMAKE_RUNTIME_OUTPUT_DIRECTORY_${config} ${XGE_OUTPUT_DIR})
    set(CMAKE_LIBRARY_OUTPUT_DIRECTORY_${config} ${XGE_OUTPUT_DIR})
    set(CMAKE_ARCHIVE_OUTPUT_DIRECTORY_${config} ${CMAKE_BINARY_DIR}/lib)
endforeach()

# Modules find each other next to the executable.
if(APPLE)
    set(CMAKE_BUILD_RPATH "@loader_path")
    set(CMAKE_INSTALL_RPATH "@loader_path")
elseif(UNIX)
    set(CMAKE_BUILD_RPATH "$ORIGIN")
    set(CMAKE_INSTALL_RPATH "$ORIGIN")
endif()

include(XGEHelpers)
include(XGEDependencies)
include(XGEReflect)

add_subdirectory(xgBase)
add_subdirectory(xgSharedKit)
add_subdirectory(xgUI)
add_subdirectory(xgCore)
add_subdirectory(xgPlatform)
add_subdirectory(xgImUIKit)
add_subdirectory(xgEditorKit)
add_subdirectory(xgScriptNative)
add_subdirectory(xgScriptCoreCLR)
add_subdirectory(xgGameKernel)
add_subdirectory(xgEditorKernel)
add_subdirectory(xgPhysicsJolt)
add_subdirectory(xgNavigationRecast)
add_subdirectory(xgAudioMiniaudio)
add_subdirectory(xge)
if(WIN32)
    add_subdirectory(xgGameMain)
    add_subdirectory(xgGameLauncher)
endif()

if(XGE_BUILD_RENDERERS)
    if(XGE_RENDERERS)
        add_subdirectory(xgRenderGraph)
        foreach(renderer ${XGE_RENDERERS})
            add_subdirectory(${renderer})
        endforeach()
    else()
        message(STATUS "XGE: there are no renderer modules for this system; set RendererModule to \"\" (UI only)")
    endif()
endif()

if(XGE_BUILD_VERIFY)
    add_subdirectory(tools/verify/xgVerify)
endif()

include(XGEShaderCompiler)
include(XGEManaged)
include(XGEPlayer)
