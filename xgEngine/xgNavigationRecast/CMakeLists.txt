# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgNavigationRecast.vcxproj: the Recast navigation backend module, with Recast, Detour and DetourCrowd compiled in.
set(XGE_RECAST_ROOT ${XGE_ROOT}/3rdparty/recastnavigation)
file(GLOB XGE_RECAST_SOURCES CONFIGURE_DEPENDS ${XGE_RECAST_ROOT}/Recast/Source/*.cpp ${XGE_RECAST_ROOT}/Detour/Source/*.cpp ${XGE_RECAST_ROOT}/DetourCrowd/Source/*.cpp)
xge_quiet_sources(${XGE_RECAST_SOURCES})
xge_target(xgNavigationRecast SHARED
    SOURCES RecastBackend.cpp ${XGE_RECAST_SOURCES}
    INCLUDES ${XGE_RECAST_ROOT}/Recast/Include ${XGE_RECAST_ROOT}/Detour/Include ${XGE_RECAST_ROOT}/DetourCrowd/Include
    DEFINES DT_POLYREF64
    LINKS xgBase)
