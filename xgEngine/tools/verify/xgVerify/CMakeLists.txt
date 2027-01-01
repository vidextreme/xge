# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgVerify.vcxproj. Built from the root CMakeLists.txt (XGE_BUILD_VERIFY) into <build>/verify, or on its own
# with only the math group, which needs no engine libraries: cmake -S xgEngine/tools/verify/xgVerify -B build-verify
if(NOT DEFINED XGE_ROOT)
    cmake_minimum_required(VERSION 3.25)
    project(xgVerify LANGUAGES CXX)
    set(CMAKE_CXX_STANDARD 20)
    set(CMAKE_CXX_STANDARD_REQUIRED ON)
    set(CMAKE_CXX_EXTENSIONS OFF)
    if(NOT MSVC)
        add_compile_options(-fno-strict-aliasing) # as in the root CMakeLists.txt
    endif()
    get_filename_component(XGE_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ABSOLUTE)
endif()

add_executable(xgVerify main.cpp MathTests.cpp)
target_include_directories(xgVerify PRIVATE ${XGE_ROOT}/xgBase/math ${XGE_ROOT}/xgBase/public)
if(NOT WIN32)
    target_include_directories(xgVerify PRIVATE ${XGE_ROOT}/3rdparty/DirectXMath/Inc ${XGE_ROOT}/3rdparty/DirectXMath/Compat)
endif()
if(TARGET xgCore)
    target_sources(xgVerify PRIVATE ActorTests.cpp ArchetypePhysicsTests.cpp AudioTests.cpp ConfigTests.cpp DispatchTests.cpp DrawTests.cpp FrameStepTests.cpp ${XGE_ROOT}/xgCore/FrameSteps.cpp JobTests.cpp NavigationTests.cpp PhysicsTests.cpp SceneRig.cpp TextTests.cpp UITests.cpp)
    target_include_directories(xgVerify PRIVATE ${XGE_ROOT}/xgCore/public ${XGE_ROOT}/xgCore/Generated)
    target_link_libraries(xgVerify PRIVATE xgUI xgBase xgCore)
    add_dependencies(xgVerify xgScriptNative xgAudioMiniaudio xgPhysicsJolt xgNavigationRecast)
    add_custom_command(TARGET xgVerify POST_BUILD
        COMMAND ${CMAKE_COMMAND} -E copy_if_different $<TARGET_FILE:xgCore> $<TARGET_FILE:xgScriptNative> $<TARGET_FILE:xgAudioMiniaudio> $<TARGET_FILE:xgPhysicsJolt>
                $<TARGET_FILE:xgNavigationRecast>
                $<TARGET_FILE_DIR:xgVerify>)
endif()
set_target_properties(xgVerify PROPERTIES RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/verify)
foreach(config Debug Release RelWithDebInfo MinSizeRel)
    string(TOUPPER ${config} config)
    set_target_properties(xgVerify PROPERTIES RUNTIME_OUTPUT_DIRECTORY_${config} ${CMAKE_BINARY_DIR}/verify)
endforeach()
