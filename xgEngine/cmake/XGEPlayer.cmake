# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# The engine files that go into built games: a Release build of the native modules in gameroot/player, next to the
# editor's own build in gameroot/bin. Built on request, because only xge --build-game needs it:
#   cmake --build build --target xge_player_engine
if(NOT XGE_BUILD_MANAGED)
    return()
endif()

get_filename_component(_playerDir "${XGE_ROOT}/../gameroot/player" ABSOLUTE)
add_custom_target(xge_player_engine
    COMMAND ${CMAKE_COMMAND} -S "${XGE_ROOT}" -B "${CMAKE_BINARY_DIR}/player" -G "${CMAKE_GENERATOR}" -DCMAKE_BUILD_TYPE=Release
            -DCMAKE_C_COMPILER=${CMAKE_C_COMPILER} -DCMAKE_CXX_COMPILER=${CMAKE_CXX_COMPILER}
            -DXGE_BUILD_MANAGED=OFF -DXGE_BUILD_VERIFY=OFF -DXGE_BUILD_RENDERERS=${XGE_BUILD_RENDERERS} "-DXGE_OUTPUT_DIR=${_playerDir}"
    COMMAND ${CMAKE_COMMAND} --build "${CMAKE_BINARY_DIR}/player"
    COMMAND ${CMAKE_COMMAND} -E touch "${_playerDir}/engine.stamp"
    COMMENT "Building the engine for games (Release) into gameroot/player" USES_TERMINAL VERBATIM)
