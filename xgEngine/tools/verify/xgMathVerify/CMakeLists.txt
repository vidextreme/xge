# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgMathVerify.vcxproj: header-only math checks, no engine libraries. Built from the root CMakeLists.txt
# (XGE_BUILD_VERIFY), or on its own: cmake -S xgEngine/tools/verify/xgMathVerify -B build-verify
if(NOT DEFINED XGE_ROOT)
    cmake_minimum_required(VERSION 3.25)
    project(xgMathVerify LANGUAGES CXX)
    set(CMAKE_CXX_STANDARD 20)
    set(CMAKE_CXX_STANDARD_REQUIRED ON)
    set(CMAKE_CXX_EXTENSIONS OFF)
    get_filename_component(XGE_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../.." ABSOLUTE)
endif()

add_executable(xgMathVerify main.cpp)
target_include_directories(xgMathVerify PRIVATE ${XGE_ROOT}/xgBase/math ${XGE_ROOT}/xgBase/public)
if(NOT WIN32)
    target_include_directories(xgMathVerify PRIVATE ${XGE_ROOT}/3rdparty/DirectXMath/Inc ${XGE_ROOT}/3rdparty/DirectXMath/Compat)
endif()
set_target_properties(xgMathVerify PROPERTIES RUNTIME_OUTPUT_DIRECTORY ${CMAKE_BINARY_DIR}/verify)
foreach(config Debug Release RelWithDebInfo MinSizeRel)
    string(TOUPPER ${config} config)
    set_target_properties(xgMathVerify PROPERTIES RUNTIME_OUTPUT_DIRECTORY_${config} ${CMAKE_BINARY_DIR}/verify)
endforeach()
