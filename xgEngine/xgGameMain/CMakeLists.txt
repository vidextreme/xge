# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgGameMain.vcxproj (the engine's entry as a DLL, for built Windows games).
xge_target(xgGameMain SHARED
    SOURCES ${XGE_ROOT}/xge/xge.cpp
    INCLUDES ${XGE_ROOT}/xgCore/public ${XGE_ROOT}/xgCore/Generated
    LINKS xgBase xgPlatform xgCore
    DEFINES XGE_GAME_MAIN XGE_DEFAULT_RENDERER="${XGE_DEFAULT_RENDERER}"
    NO_EXPORTS)
