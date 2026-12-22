# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgAudioMiniaudio.vcxproj: the miniaudio audio backend module, with miniaudio compiled in.
xge_quiet_sources(MiniaudioImpl.c)
xge_target(xgAudioMiniaudio SHARED
    SOURCES MiniaudioBackend.cpp MiniaudioImpl.c
    INCLUDES ${XGE_ROOT}/3rdparty/miniaudio
    LINKS xgBase)
if(NOT WIN32)
    target_link_libraries(xgAudioMiniaudio PRIVATE ${CMAKE_DL_LIBS} m pthread)
endif()
