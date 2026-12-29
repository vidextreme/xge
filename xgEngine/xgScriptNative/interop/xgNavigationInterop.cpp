// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Navigation* C ABI for scripts, over the engine's NavigationSystem. Without a navigation backend every call is
// harmless: nothing bakes and no path is found.
#include "pch.h"
#include "xgNavigation.h"
#include "xgScriptEngine.h"

namespace
{
    xg::NavigationSystem* NavigationOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<xg::NavigationSystem>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT int32_t XG_NavigationIsAvailable(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->IsAvailable() ? 1 : 0;
}

XG_MODULE_EXPORT const char* XG_NavigationBackendName(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->GetBackendName() : "";
}

XG_MODULE_EXPORT void XG_NavigationSetSettings(xg::ScriptEngine* engine, uint32_t moduleId, const xg::NavigationSettings* settings)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->SetSettings(settings);
}

XG_MODULE_EXPORT void XG_NavigationGetSettings(xg::ScriptEngine* engine, uint32_t moduleId, xg::NavigationSettings* settings)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->GetSettings(settings);
}

XG_MODULE_EXPORT int32_t XG_NavigationGetInfo(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh, xg::NavmeshInfo* info)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->GetInfo(navmesh, info) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_NavigationGetVersion(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->GetNavmeshVersion(navmesh) : 0u;
}

XG_MODULE_EXPORT int32_t XG_NavigationGetTile(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh, int32_t index, xg::NavigationTileMesh* tile)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->GetTile(navmesh, index, tile) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_NavigationGetSurface(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->GetSurfaceNavmesh(actor) : 0u;
}

XG_MODULE_EXPORT int32_t XG_NavigationBakeSurface(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->BakeSurface(actor) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_NavigationCancelBake(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->CancelBake(navmesh);
}

XG_MODULE_EXPORT void XG_NavigationClearSurface(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->ClearSurface(actor);
}

XG_MODULE_EXPORT int32_t XG_NavigationGetSurfaceInputs(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, xg::NavigationInputs* inputs)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->GetSurfaceInputs(actor, inputs) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_NavigationGetBakedInputs(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, xg::NavigationInputs* inputs)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->GetBakedInputs(actor, inputs) ? 1 : 0;
}

XG_MODULE_EXPORT uint64_t XG_NavigationSaveSurface(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, void* bytes, uint64_t capacity)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->SaveSurface(actor, bytes, capacity) : 0u;
}

XG_MODULE_EXPORT uint32_t XG_NavigationFind(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t agentType, const float* point, float maxDistance)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->FindNavmesh(agentType, point, maxDistance) : 0u;
}

XG_MODULE_EXPORT int32_t XG_NavigationSample(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh, const float* point, float maxDistance, uint32_t ignoredAreas, float* nearest)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->Sample(navmesh, point, maxDistance, ignoredAreas, nearest) ? 1 : 0;
}

XG_MODULE_EXPORT uint32_t XG_NavigationFindPath(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, float* points, int32_t capacity, xg::NavigationPathResult* result)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? static_cast<uint32_t>(navigation->FindPath(navmesh, from, to, maxDistance, ignoredAreas, points, capacity, result)) : 0u;
}

XG_MODULE_EXPORT int32_t XG_NavigationRaycast(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t navmesh, const float* from, const float* to, float maxDistance, uint32_t ignoredAreas, xg::NavigationHit* hit)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->Raycast(navmesh, from, to, maxDistance, ignoredAreas, hit) ? 1 : 0;
}

XG_MODULE_EXPORT int32_t XG_NavigationMoveAgent(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, const float* target)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->MoveAgent(actor, target) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_NavigationStopAgent(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->StopAgent(actor);
}

XG_MODULE_EXPORT int32_t XG_NavigationGetAgent(xg::ScriptEngine* engine, uint32_t moduleId, uint64_t actor, xg::NavigationAgentInfo* info)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation && navigation->GetAgent(actor, info) ? 1 : 0;
}

XG_MODULE_EXPORT void XG_NavigationRebuild(xg::ScriptEngine* engine, uint32_t moduleId, const float* min, const float* max)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->Rebuild(min, max);
}

XG_MODULE_EXPORT int32_t XG_NavigationPendingTiles(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::NavigationSystem* navigation = NavigationOf(engine, moduleId);
    return navigation ? navigation->GetPendingTiles() : 0;
}

XG_MODULE_EXPORT void XG_NavigationResetPlay(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (xg::NavigationSystem* navigation = NavigationOf(engine, moduleId))
        navigation->ResetPlay();
}
