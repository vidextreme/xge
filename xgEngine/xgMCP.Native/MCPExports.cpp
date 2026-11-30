// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgEngineDef.h"
#include "xgMessenger.h"
#include "xgScriptEngine.h"
#include "xgScriptMessage.h"
#include "xgScriptModule.h"

namespace xg::mcp
{
    struct ModuleInfo
    {
        const char* Id;
        const char* Group;
        const char* Parent;
        uint32_t ModuleID;
        uint8_t Paused;
        uint8_t Valid;
    };

    using VisitFunc = void (*)(const ModuleInfo* info, void* user);

    static ScriptEngine* _visitEngine = nullptr;
    static VisitFunc _visit = nullptr;
    static void* _visitUser = nullptr;

    static void Report(ScriptModule* module)
    {
        if (!module || !module->GetId())
            return;
        ScriptModule* parent = _visitEngine->GetParentScriptModule(module);
        ModuleInfo info = {};
        info.Id = module->GetId();
        info.Group = module->GetGroup();
        info.Parent = parent ? parent->GetId() : nullptr;
        info.ModuleID = module->GetModuleId();
        info.Paused = _visitEngine->IsModulePaused(info.Id) ? 1 : 0;
        info.Valid = module->IsValid() ? 1 : 0;
        _visit(&info, _visitUser);
    }

    // A Filtered route asks the predicate about every module; answering false delivers nothing.
    static bool Inspect(ScriptModule* module)
    {
        Report(module);
        return false;
    }
}

// Calls visit for every script module, parents before children, then for sourceID's own module (a route never offers a
// message to its sender). Main thread only.
XG_MODULE_EXPORT void XG_MCPVisitModules(xg::ScriptEngine* engine, uint32_t sourceID, xg::mcp::VisitFunc visit, void* user)
{
    if (!engine || !visit)
        return;
    xg::Messenger* messenger = engine->GetSubsystem<xg::Messenger>();
    if (!messenger)
        return;
    xg::mcp::_visitEngine = engine;
    xg::mcp::_visit = visit;
    xg::mcp::_visitUser = user;

    xg::ScriptMessage message = {};
    message.TypeName = "mcp.visit";
    message.SourceID = sourceID;
    xg::Route route = {};
    route.Type = xg::RouteType::Filtered;
    route.Predicate = &xg::mcp::Inspect;
    messenger->Send(message, route);
    xg::mcp::Report(engine->GetScriptModule(sourceID));

    xg::mcp::_visitEngine = nullptr;
    xg::mcp::_visit = nullptr;
    xg::mcp::_visitUser = nullptr;
}

XG_MODULE_EXPORT const char* XG_MCPGetRenderer(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config ? config->RendererModule : nullptr;
}
