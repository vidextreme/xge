# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgUI.vcxproj (static library): the game's UI, with Yoga (layout) and the trimmed FreeType subset. The ftconfig
# folder comes first on the include path so its ftmodule.h overrides FreeType's module list.
set(_freetype ${XGE_ROOT}/3rdparty/freetype)
set(_yoga ${XGE_ROOT}/3rdparty/yoga)
set(_freetypeSources
    ${_freetype}/src/base/ftbase.c
    ${_freetype}/src/base/ftinit.c
    ${_freetype}/src/base/ftsystem.c
    ${_freetype}/src/base/ftdebug.c
    ${_freetype}/src/base/ftbitmap.c
    ${_freetype}/src/base/ftglyph.c
    ${_freetype}/src/base/ftsynth.c
    ${_freetype}/src/base/ftmm.c
    ${_freetype}/src/sfnt/sfnt.c
    ${_freetype}/src/truetype/truetype.c
    ${_freetype}/src/smooth/smooth.c
    ${_freetype}/src/autofit/autofit.c
    ${_freetype}/src/psnames/psnames.c
    ${_freetype}/src/gzip/ftgzip.c)
set_source_files_properties(${_freetypeSources} PROPERTIES COMPILE_DEFINITIONS "FT2_BUILD_LIBRARY;_CRT_SECURE_NO_WARNINGS")
file(GLOB_RECURSE _yogaSources CONFIGURE_DEPENDS ${_yoga}/yoga/*.cpp)
xge_quiet_sources(${_freetypeSources} ${_yogaSources})

xge_target(xgUI STATIC
    SOURCES pch.cpp UIText.cpp UIStyle.cpp UILayout.cpp UIDraw.cpp UIInput.cpp UISystemImpl.cpp
            ${_yogaSources} ${_freetypeSources}
    INCLUDES ftconfig ${XGE_ROOT}/xgCore/public ${_freetype}/include ${_yoga}
    LINKS xgBase)
add_dependencies(xgUI xge_reflect)
