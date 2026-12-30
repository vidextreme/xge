# Copyright (c) 2026 John David Uy
# Licensed under the MIT License. See LICENSE for details.
# Mirrors xgRenderGraph.vcxproj (static library linked into the renderer modules).
xge_target(xgRenderGraph STATIC
    SOURCES RendererCore.cpp graph/RenderGraph.cpp graph/GraphExecutor.cpp graph/ReadbackStore.cpp graph/CommandStream.cpp graph/TransientAliasing.cpp graph/HistoryStore.cpp graph/RenderPipeline.cpp graph/DrawSource.cpp
        scene/GpuScene.cpp scene/GpuCulling.cpp scene/ShadowAtlas.cpp scene/SunShadows.cpp features/ForwardFeatures.cpp features/ExternalFeatures.cpp features/AmbientOcclusion.cpp features/ColorGrading.cpp features/EyeAdaptation.cpp features/AntiAliasing.cpp features/TemporalAntiAliasing.cpp features/Velocity.cpp features/MoodZones.cpp features/ViewFingerprint.cpp
    INCLUDES ${XGE_ROOT}/xgCore/public ${XGE_ROOT}/xgShaders ${XGE_ROOT}/xgShaders/compiled
    LINKS xgBase)
target_include_directories(xgRenderGraph PUBLIC ${CMAKE_CURRENT_SOURCE_DIR})
