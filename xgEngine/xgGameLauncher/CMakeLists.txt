# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgGameLauncher.vcxproj (the program of a built Windows game). The CRT is linked in.
xge_target(xgGameLauncher EXECUTABLE
    SOURCES xgGameLauncher.cpp
    LINKS user32
    NO_EXPORTS)
set_target_properties(xgGameLauncher PROPERTIES MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")
