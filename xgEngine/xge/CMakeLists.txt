# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xge.vcxproj (the engine executable).
xge_target(xge EXECUTABLE
    SOURCES xge.cpp
    INCLUDES ${XGE_ROOT}/xgCore/public ${XGE_ROOT}/xgCore/Generated
    LINKS xgBase xgPlatform xgCore
    DEFINES XGE_DEFAULT_RENDERER="${XGE_DEFAULT_RENDERER}"
    NO_EXPORTS)
# A built game has its modules in bin, next to the program.
if(UNIX AND NOT APPLE)
    set_target_properties(xge PROPERTIES BUILD_RPATH "$ORIGIN;$ORIGIN/bin")
elseif(APPLE)
    set_target_properties(xge PROPERTIES BUILD_RPATH "@loader_path;@loader_path/bin")
endif()

# Shortcuts to double-click in the repository root, as xgHub.CoreCLR writes xgHub.lnk on Windows. They hold absolute
# paths, so they're written for each checkout and never committed. The engine build for games has none.
if(UNIX AND NOT APPLE AND XGE_BUILD_MANAGED)
    get_filename_component(_root "${XGE_ROOT}/.." ABSOLUTE)
    set(XGE_SHORTCUT_ICON "${_root}/gameroot/editor/xge-icon.ico")
    function(xge_shortcut name comment arguments)
        set(XGE_SHORTCUT_NAME "${name}")
        set(XGE_SHORTCUT_COMMENT "${comment}")
        set(XGE_SHORTCUT_ARGUMENTS "${arguments}")
        configure_file("${XGE_ROOT}/cmake/XGEShortcut.desktop.in" "${_root}/${name}.desktop" @ONLY
            FILE_PERMISSIONS OWNER_READ OWNER_WRITE OWNER_EXECUTE GROUP_READ GROUP_EXECUTE WORLD_READ WORLD_EXECUTE)
    endfunction()
    xge_shortcut("XGE Editor" "Open the XGE editor" " --config linux.config")
    xge_shortcut("XGE Hub" "Create, open and manage XGE projects" " --config hub.config")
endif()
