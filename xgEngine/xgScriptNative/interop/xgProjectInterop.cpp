// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgScriptEngine.h"
#include "xgEngineDef.h"
#include "xgScriptModule.h"
#include "xgVersion.h"
#include "../ScriptModuleFunctions.h"

XG_MODULE_EXPORT const char* XG_GetEngineVersion()
{
    return XGE_VERSION;
}

XG_MODULE_EXPORT const char* XG_GetProjectPath(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->ProjectPath ? config->ProjectPath : "";
}

XG_MODULE_EXPORT const char* XG_GetStartScene(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->StartScene ? config->StartScene : "";
}

XG_MODULE_EXPORT bool XG_GetProjectAutoBuild(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config ? config->ProjectAutoBuild : true;
}

// Startup splash progress (see ScriptEngine::ReportStartup); a no-op once the splash has closed. Main thread only.
XG_MODULE_EXPORT void XG_StartupReport(xg::ScriptEngine* engine, const char* step, const char* detail, float progress)
{
    if (engine)
        engine->ReportStartup(step, detail, progress);
}

XG_MODULE_EXPORT void XG_StartupPump(xg::ScriptEngine* engine)
{
    if (engine)
        engine->PumpStartup();
}

// Loads a script module at runtime (not during a frame update). parentId null = the caller's parent;
// group null = the parent's group. Returns false when the parent is unknown or the module fails to load.
XG_MODULE_EXPORT bool XG_AddScriptModule(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id, const char* path,
    const char* parentId, const char* group)
{
    if (!engine || !id || !*id || !path || !*path)
        return false;
    xg::ScriptModule* parent = nullptr;
    if (parentId && *parentId)
    {
        parent = engine->GetScriptModule(parentId);
        if (!parent)
            return false;
    }
    else if (xg::ScriptModule* caller = engine->GetScriptModule(callerModuleId))
    {
        parent = engine->GetParentScriptModule(caller);
    }
    const char* moduleGroup = (group && *group) ? group : (parent ? parent->GetGroup() : nullptr);
    return engine->AddScriptModule(id, path, parent, moduleGroup) != nullptr;
}

XG_MODULE_EXPORT bool XG_RemoveScriptModule(xg::ScriptEngine* engine, const char* id)
{
    if (!engine || !id || !engine->GetScriptModule(id))
        return false;
    engine->RemoveScriptModule(id);
    return true;
}

// Adds a module whose entry points the caller loaded itself (a collectible managed load context, for example).
// parentId null = the caller's parent; group null = the parent's group. Not during a module update: call it from
// XG_RunBetweenFrames or a module's Init. Returns false when the parent is unknown, the id is taken or Init fails.
XG_MODULE_EXPORT bool XG_AddFunctionModule(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id, const char* parentId,
    const char* group, const XG_ModuleFunctions* functions)
{
    if (!engine || !id || !*id || !functions || functions->Size < sizeof(XG_ModuleFunctions))
        return false;
    xg::ScriptModule* parent = nullptr;
    if (parentId && *parentId)
    {
        parent = engine->GetScriptModule(parentId);
        if (!parent)
            return false;
    }
    else if (xg::ScriptModule* caller = engine->GetScriptModule(callerModuleId))
    {
        parent = engine->GetParentScriptModule(caller);
    }
    const char* moduleGroup = (group && *group) ? group : (parent ? parent->GetGroup() : nullptr);
    auto* module = new xg::ScriptModuleFunctions(id, engine->AllocateModuleId(), moduleGroup ? moduleGroup : "", *functions);
    return engine->AddExternalScriptModule(module, parent);
}

// Runs fn(user) on the main thread after this frame's module and actor updates (see ScriptEngine::RunBetweenFrames).
XG_MODULE_EXPORT void XG_RunBetweenFrames(xg::ScriptEngine* engine, void (*fn)(void* user), void* user)
{
    if (engine)
        engine->RunBetweenFrames(fn, user);
}

// Pauses or resumes a module's subtree and its actors (see ScriptEngine::SetModulePaused).
XG_MODULE_EXPORT bool XG_SetModulePaused(xg::ScriptEngine* engine, const char* id, bool paused)
{
    return engine && engine->SetModulePaused(id, paused);
}

XG_MODULE_EXPORT bool XG_IsModulePaused(xg::ScriptEngine* engine, const char* id)
{
    return engine && engine->IsModulePaused(id);
}

// Runs a paused module's subtree for one frame (see ScriptEngine::StepModule).
XG_MODULE_EXPORT bool XG_StepModule(xg::ScriptEngine* engine, const char* id)
{
    return engine && engine->StepModule(id);
}

// Pauses every module's actor updates (see ScriptEngine::SetActorUpdatesPaused).
XG_MODULE_EXPORT void XG_SetActorUpdatesPaused(xg::ScriptEngine* engine, bool paused)
{
    if (engine)
        engine->SetActorUpdatesPaused(paused);
}

XG_MODULE_EXPORT const xg::TimeState* XG_GetTimeState(xg::ScriptEngine* engine)
{
    return engine ? engine->GetTime() : nullptr;
}

XG_MODULE_EXPORT void XG_SetTimeScale(xg::ScriptEngine* engine, float scale)
{
    if (engine)
        engine->SetTimeScale(scale);
}

XG_MODULE_EXPORT bool XG_AreActorUpdatesPaused(xg::ScriptEngine* engine)
{
    return engine && engine->AreActorUpdatesPaused();
}

XG_MODULE_EXPORT void XG_StepActorUpdates(xg::ScriptEngine* engine)
{
    if (engine)
        engine->StepActorUpdates();
}

XG_MODULE_EXPORT const char* XG_GetNewProjectPath(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->NewProjectPath ? config->NewProjectPath : "";
}

XG_MODULE_EXPORT const char* XG_GetRendererModule(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->RendererModule ? config->RendererModule : "";
}

// Valid while the renderer runs.
XG_MODULE_EXPORT const char* XG_GetRendererLabel(xg::ScriptEngine* engine)
{
    const xg::Renderer* renderer = engine ? engine->GetRenderer() : nullptr;
    return renderer ? renderer->GetLabel() : xg::NoRendererLabel;
}

XG_MODULE_EXPORT const char* XG_GetBuildGamePath(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->BuildGamePath ? config->BuildGamePath : "";
}

XG_MODULE_EXPORT bool XG_GetBuildGame(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->BuildGame;
}

XG_MODULE_EXPORT const char* XG_GetBuildProfile(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->BuildProfile ? config->BuildProfile : "";
}

XG_MODULE_EXPORT void XG_SetExitCode(xg::ScriptEngine* engine, int32_t code)
{
    if (engine)
        engine->SetExitCode(code);
}

// Every script tree node, then the failed loads (see ScriptEngine::VisitScriptModules). Main thread only.
XG_MODULE_EXPORT void XG_VisitScriptModules(xg::ScriptEngine* engine, xg::ScriptModuleVisitor visitor, void* user)
{
    if (engine && visitor)
        engine->VisitScriptModules(visitor, user);
}

// True when id names the caller or one of its ancestors: a module can't stop the branch it runs in.
static bool IsCallerBranch(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id)
{
    xg::ScriptModule* target = engine->GetScriptModule(id);
    if (!target)
        return false;
    for (xg::ScriptModule* m = engine->GetScriptModule(callerModuleId); m; m = engine->GetParentScriptModule(m))
    {
        if (m == target)
            return true;
    }
    return false;
}

// Lifecycle of a node and its subtree (see ScriptEngine::ShutdownScriptModule). Not during a module update: call
// these from XG_RunBetweenFrames. The caller's own branch is refused.
XG_MODULE_EXPORT bool XG_ShutdownScriptModule(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id)
{
    if (!engine || !id || IsCallerBranch(engine, callerModuleId, id))
        return false;
    return engine->ShutdownScriptModule(id);
}

XG_MODULE_EXPORT bool XG_StartScriptModule(xg::ScriptEngine* engine, const char* id)
{
    return engine && id && engine->StartScriptModule(id);
}

XG_MODULE_EXPORT bool XG_RestartScriptModule(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id)
{
    if (!engine || !id || IsCallerBranch(engine, callerModuleId, id))
        return false;
    return engine->RestartScriptModule(id);
}

// Adds a node without code (a grouping node). parentId null = the caller's parent; group null = the parent's group.
// Not during a module update.
XG_MODULE_EXPORT bool XG_AddNullNode(xg::ScriptEngine* engine, uint32_t callerModuleId, const char* id, const char* parentId,
    const char* group)
{
    if (!engine || !id || !*id)
        return false;
    xg::ScriptModule* parent = nullptr;
    if (parentId && *parentId)
    {
        parent = engine->GetScriptModule(parentId);
        if (!parent)
            return false;
    }
    else if (xg::ScriptModule* caller = engine->GetScriptModule(callerModuleId))
    {
        parent = engine->GetParentScriptModule(caller);
    }
    const char* nodeGroup = (group && *group) ? group : (parent ? parent->GetGroup() : nullptr);
    return engine->AddScriptModule(id, nullptr, parent, nodeGroup) != nullptr;
}

// The id of a module by its numeric id, "" when unknown.
XG_MODULE_EXPORT const char* XG_GetScriptModuleName(xg::ScriptEngine* engine, uint32_t moduleId)
{
    xg::ScriptModule* module = engine ? engine->GetScriptModule(moduleId) : nullptr;
    return module && module->GetId() ? module->GetId() : "";
}

XG_MODULE_EXPORT const char* XG_GetFocusPanel(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->FocusPanel ? config->FocusPanel : "";
}

XG_MODULE_EXPORT const char* XG_GetStandalonePanel(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->StandalonePanel ? config->StandalonePanel : "";
}

XG_MODULE_EXPORT const char* XG_GetConfigPath(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config && config->ConfigPath ? config->ConfigPath : "";
}
