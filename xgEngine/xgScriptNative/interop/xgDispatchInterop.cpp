// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgDispatch.h"
#include "xgScriptEngine.h"

namespace
{
    xg::DispatchGraph* GraphOf(xg::ScriptEngine* engine, uint32_t moduleId)
    {
        return engine ? engine->GetSubsystem<xg::DispatchGraph>(moduleId) : nullptr;
    }
}

XG_MODULE_EXPORT bool XG_DispatchSetGroups(xg::ScriptEngine* engine, uint32_t moduleId, const xg::DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->SetGroups(groups, count, error, errorSize);
}

XG_MODULE_EXPORT uint32_t XG_DispatchGetGroupCount(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph ? graph->GetGroupCount() : 0;
}

XG_MODULE_EXPORT bool XG_DispatchGetGroup(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t index, xg::DispatchGroupInfo* info)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->GetGroup(index, info);
}

XG_MODULE_EXPORT uint32_t XG_DispatchAddStep(xg::ScriptEngine* engine, uint32_t moduleId, const char* name, const char* group, const xg::DispatchStepDesc* desc)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    if (!graph || !desc)
        return 0;
    xg::DispatchStepDesc step = *desc;
    step.Name = name;
    step.Group = group;
    return graph->AddStep(moduleId, &step);
}

XG_MODULE_EXPORT void XG_DispatchRemoveStep(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t id)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->RemoveStep(id);
}

XG_MODULE_EXPORT void XG_DispatchRemoveSteps(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->RemoveSteps(moduleId);
}

XG_MODULE_EXPORT bool XG_DispatchSetModule(xg::ScriptEngine* engine, uint32_t moduleId, const xg::DispatchModuleDesc* desc)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    if (!graph)
        return false;
    graph->SetModule(moduleId, desc);
    return true;
}

XG_MODULE_EXPORT uint32_t XG_DispatchGetStepCount(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph ? graph->GetStepCount() : 0;
}

XG_MODULE_EXPORT bool XG_DispatchGetStep(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t index, xg::DispatchStepInfo* info)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->GetStep(index, info);
}

XG_MODULE_EXPORT const int32_t* XG_DispatchGetInFlight(xg::ScriptEngine* engine, uint32_t moduleId)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph ? graph->GetInFlight() : nullptr;
}

XG_MODULE_EXPORT const uint32_t* XG_DispatchGetRevision(xg::ScriptEngine* engine, uint32_t moduleId)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph ? graph->GetRevision() : nullptr;
}

XG_MODULE_EXPORT void XG_DispatchSync(xg::ScriptEngine* engine, uint32_t moduleId)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->Sync();
}

XG_MODULE_EXPORT void XG_DispatchSyncData(xg::ScriptEngine* engine, uint32_t moduleId, xg::DataTypeID type)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->SyncData(type);
}

XG_MODULE_EXPORT void XG_DispatchSetRaceCheck(xg::ScriptEngine* engine, uint32_t moduleId, bool on)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->SetRaceCheck(on);
}

XG_MODULE_EXPORT bool XG_DispatchIsRaceCheckOn(xg::ScriptEngine* engine, uint32_t moduleId)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->IsRaceCheckOn();
}

XG_MODULE_EXPORT void XG_DispatchAddRace(xg::ScriptEngine* engine, uint32_t moduleId, const char* function, const char* text)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->AddRace(moduleId, function, text);
}

XG_MODULE_EXPORT uint32_t XG_DispatchGetRaceCount(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t* checkedFunctions)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    if (checkedFunctions)
        *checkedFunctions = graph ? graph->GetRaceCheckedCount() : 0;
    return graph ? graph->GetRaceCount() : 0;
}

XG_MODULE_EXPORT bool XG_DispatchGetRace(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t index, const char** function, const char** text)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->GetRace(index, function, text);
}

XG_MODULE_EXPORT void XG_DispatchSetProjectGraph(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->SetProjectGraph(asset);
}

XG_MODULE_EXPORT void XG_DispatchSetSceneGraphs(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t ownerModule, const xg::DispatchSceneGraph* scenes, uint32_t count)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->SetSceneGraphs(ownerModule, scenes, count);
}

XG_MODULE_EXPORT void XG_DispatchAddSceneGraph(xg::ScriptEngine* engine, uint32_t moduleId, const xg::DispatchSceneGraph* scene)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->AddSceneGraph(moduleId, scene);
}

XG_MODULE_EXPORT void XG_DispatchRemoveSceneGraph(xg::ScriptEngine* engine, uint32_t moduleId, uint32_t scene)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->RemoveSceneGraph(moduleId, scene);
}

XG_MODULE_EXPORT bool XG_DispatchSetGraphDraft(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset, const char* name, const xg::DispatchGroupDesc* groups, uint32_t count, char* error, uint32_t errorSize)
{
    xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    return graph && graph->SetGraphDraft(asset, name, groups, count, error, errorSize);
}

XG_MODULE_EXPORT void XG_DispatchDropGraphDraft(xg::ScriptEngine* engine, uint32_t moduleId, const xg::ResourceGUID* asset)
{
    if (xg::DispatchGraph* graph = GraphOf(engine, moduleId))
        graph->DropGraphDraft(asset);
}

XG_MODULE_EXPORT bool XG_DispatchGetGraphInUse(xg::ScriptEngine* engine, uint32_t moduleId, xg::DispatchGraphUse* use)
{
    const xg::DispatchGraph* graph = GraphOf(engine, moduleId);
    if (!graph || !use)
        return false;
    graph->GetGraphInUse(use);
    return true;
}

// sizeof of the structs that cross to C#: group, step, context, module, group info, step info, scene graph, graph in use.
XG_MODULE_EXPORT uint32_t XG_DispatchSizeOf(uint32_t which)
{
    static constexpr uint32_t _sizes[] = { sizeof(xg::DispatchGroupDesc), sizeof(xg::DispatchStepDesc), sizeof(xg::DispatchContext),
        sizeof(xg::DispatchModuleDesc), sizeof(xg::DispatchGroupInfo), sizeof(xg::DispatchStepInfo), sizeof(xg::DispatchSceneGraph),
        sizeof(xg::DispatchGraphUse) };
    return which < sizeof(_sizes) / sizeof(_sizes[0]) ? _sizes[which] : 0;
}
