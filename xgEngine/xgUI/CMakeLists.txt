# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgUI.vcxproj (static library): the game's UI, with Yoga (layout), the trimmed FreeType subset, HarfBuzz and SheenBidi. The ftconfig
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
set(_harfbuzz ${XGE_ROOT}/3rdparty/harfbuzz)
set(_sheenbidi ${XGE_ROOT}/3rdparty/sheenbidi)
set(_languageSources ${_harfbuzz}/src/harfbuzz.cc ${_sheenbidi}/Source/SheenBidi.c)
set_source_files_properties(${_harfbuzz}/src/harfbuzz.cc PROPERTIES COMPILE_DEFINITIONS "HB_LEAN;HAVE_CONFIG_OVERRIDE_H")
set_source_files_properties(${_sheenbidi}/Source/SheenBidi.c PROPERTIES COMPILE_DEFINITIONS "SB_CONFIG_UNITY")
xge_quiet_sources(${_freetypeSources} ${_yogaSources} ${_languageSources})
if(MSVC)
    set_source_files_properties(${_harfbuzz}/src/harfbuzz.cc PROPERTIES COMPILE_OPTIONS "/W0;/bigobj")
endif()

xge_target(xgUI STATIC
    SOURCES pch.cpp UILanguage.cpp UIText.cpp UIStyle.cpp UILayout.cpp UIDraw.cpp UIInput.cpp UISurfaces.cpp UISystemImpl.cpp
            ${_yogaSources} ${_freetypeSources} ${_languageSources}
    INCLUDES ftconfig hbconfig ${XGE_ROOT}/xgCore/public ${_freetype}/include ${_yoga} ${_harfbuzz}/src ${_sheenbidi}/Headers ${_sheenbidi}/Source
             ${XGE_ROOT}/3rdparty/icu-thai
    LINKS xgBase)
add_dependencies(xgUI xge_reflect)
