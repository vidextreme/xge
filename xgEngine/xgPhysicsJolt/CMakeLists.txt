# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgPhysicsJolt.vcxproj: the Jolt physics backend module, with Jolt's core sources compiled in.
set(XGE_JOLT_ROOT ${XGE_ROOT}/3rdparty/JoltPhysics)
file(GLOB_RECURSE XGE_JOLT_SOURCES CONFIGURE_DEPENDS ${XGE_JOLT_ROOT}/Jolt/*.cpp)
list(FILTER XGE_JOLT_SOURCES EXCLUDE REGEX "/Jolt/(Compute/(CPU|DX12|VK|MTL)/|Shaders/|ObjectStream/ObjectStream|ObjectStream/TypeDeclarations)")
xge_quiet_sources(${XGE_JOLT_SOURCES})
xge_target(xgPhysicsJolt SHARED
    SOURCES JoltBackend.cpp ${XGE_JOLT_SOURCES}
    INCLUDES ${XGE_JOLT_ROOT}
    DEFINES $<$<CONFIG:Debug>:JPH_ENABLE_ASSERTS>
    LINKS xgBase)
if(CMAKE_SYSTEM_PROCESSOR MATCHES "x86_64|AMD64")
    target_compile_definitions(xgPhysicsJolt PRIVATE JPH_USE_SSE4_1 JPH_USE_SSE4_2)
    if(NOT MSVC)
        target_compile_options(xgPhysicsJolt PRIVATE -msse4.1 -msse4.2 -mpopcnt)
    endif()
endif()
