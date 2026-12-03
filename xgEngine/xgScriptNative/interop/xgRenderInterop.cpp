// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Render* C ABI for scripts: debug lines, frame statistics and the layout checks of the render scene structs
// (managed RenderLayout.Validate). Every call goes through the engine's RenderSceneSystem, so it works whichever
// renderer backend is loaded, and does nothing harmful without one.
#include "pch.h"
#include "xgLights.h"
#include "xgMeshRenderer.h"
#include "xgRenderScene.h"
#include "xgScriptEngine.h"

namespace
{
    // Raised when an XG_Render* export or a mirrored struct changes; managed code checks it once at startup.
    constexpr int32_t RenderApiVersion = 2;

    xg::RenderSceneSystem* RenderSceneOf(xg::ScriptEngine* engine)
    {
        return engine ? engine->GetSubsystem<xg::RenderSceneSystem>() : nullptr;
    }
}

XG_MODULE_EXPORT int32_t XG_RenderGetApiVersion()
{
    return RenderApiVersion;
}

// The native size of a mirrored struct (xg::RenderTypeId), or 0 for an unknown id.
XG_MODULE_EXPORT int32_t XG_RenderSizeOf(int32_t typeId)
{
    switch (static_cast<xg::RenderTypeId>(typeId))
    {
    case xg::RenderTypeId::CameraData:       return sizeof(xg::CameraData);
    case xg::RenderTypeId::LightData:        return sizeof(xg::LightData);
    case xg::RenderTypeId::DebugLine:        return sizeof(xg::DebugLine);
    case xg::RenderTypeId::RenderStats:      return sizeof(xg::RenderStats);
    case xg::RenderTypeId::MeshRendererData: return sizeof(xg::MeshRendererData);
    case xg::RenderTypeId::EnvironmentData:  return sizeof(xg::EnvironmentData);
    default:                                 return 0;
    }
}

// Adds debug lines to this frame (main thread). Returns 0 past the per-frame limit or without an engine.
XG_MODULE_EXPORT uint32_t XG_RenderDrawLines(xg::ScriptEngine* engine, const xg::DebugLine* lines, uint32_t count)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine);
    return scene && scene->AddDebugLines(lines, count) ? 1u : 0u;
}

// Copies the renderer's last frame into stats (stats->Size set by the caller). Returns 0 before the first frame.
XG_MODULE_EXPORT uint32_t XG_RenderGetStats(xg::ScriptEngine* engine, xg::RenderStats* stats)
{
    xg::RenderSceneSystem* scene = RenderSceneOf(engine);
    return scene && scene->GetRenderStats(stats) ? 1u : 0u;
}
