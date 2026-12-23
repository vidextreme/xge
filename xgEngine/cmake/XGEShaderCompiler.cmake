# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
#
# Puts the installed shader compiler into the SDK (gameroot/sdk/dxc), where the asset pipeline looks first. Windows has
# its own in 3rdparty/dxc, which xgSharedKit.Managed copies there. A link, so dxc still finds its libraries, and programs
# that don't see this shell's PATH (double-clicked shortcuts) find it too.
if(WIN32 OR NOT XGE_BUILD_MANAGED)
    return()
endif()

find_program(XGE_DXC dxc HINTS "$ENV{XG_DXC}/.." "$ENV{HOME}/.local/opt/dxc/bin" "$ENV{VULKAN_SDK}/bin"
    DOC "Shader compiler (dxc) with SPIR-V support")
if(XGE_DXC)
    get_filename_component(_sdkDxc "${XGE_ROOT}/../gameroot/sdk/dxc" ABSOLUTE)
    file(MAKE_DIRECTORY "${_sdkDxc}")
    file(CREATE_LINK "${XGE_DXC}" "${_sdkDxc}/dxc" SYMBOLIC)
    message(STATUS "XGE: shader compiler ${XGE_DXC}")
else()
    message(STATUS "XGE: no shader compiler (dxc); shaders are stored without compiled code (docs/xge-build-linux.md)")
endif()
