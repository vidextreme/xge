# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgRendererDX12.vcxproj (Windows only).
set(_d3d12ma ${XGE_ROOT}/3rdparty/D3D12MemoryAllocator/src/D3D12MemAlloc.cpp)
xge_quiet_sources(${_d3d12ma})
xge_target(xgRendererDX12 SHARED
    SOURCES pch.cpp DX12Device.cpp RendererFactory.cpp ${_d3d12ma}
    INCLUDES ${XGE_ROOT}/xgCore/public ${XGE_ROOT}/xgShaders ${XGE_ROOT}/xgShaders/compiled ${XGE_ROOT}/3rdparty/D3D12MemoryAllocator/include
    LINKS xgRenderGraph xgBase d3d12 dxgi dxguid)
