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

    static const uint32_t* _recipients = nullptr;
    static uint32_t _recipientCount = 0;
    static uint32_t _delivered = 0;

    static bool IsRecipient(ScriptModule* module)
    {
        for (uint32_t i = 0; i < _recipientCount; ++i)
        {
            if (_recipients[i] != module->GetModuleId())
                continue;
            ++_delivered;
            return true;
        }
        return false;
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

// Loads a script module below parent, in the parent's group. Outside module updates only (RunBetweenFrames).
XG_MODULE_EXPORT int XG_MCPAddModule(xg::ScriptEngine* engine, const char* id, const char* path, const char* parentID)
{
    if (!engine || !id || !*id || !path || !*path || !parentID)
        return 0;
    xg::ScriptModule* parent = engine->GetScriptModule(parentID);
    if (!parent)
        return 0;
    return engine->AddScriptModule(id, path, parent, parent->GetGroup()) ? 1 : 0;
}

// Sends a message from sourceID to the modules with the given ids through the Messenger; returns how many got it. The
// payload must be followed by a zero byte that size doesn't count. Main thread only.
XG_MODULE_EXPORT uint32_t XG_MCPSendMessage(xg::ScriptEngine* engine, uint32_t sourceID, const char* type, const void* payload, int size,
    const uint32_t* recipients, uint32_t count)
{
    xg::Messenger* messenger = engine ? engine->GetSubsystem<xg::Messenger>() : nullptr;
    if (!messenger || !type || !payload || size < 0 || !recipients || xg::mcp::_recipients)
        return 0;
    xg::mcp::_recipients = recipients;
    xg::mcp::_recipientCount = count;
    xg::mcp::_delivered = 0;

    xg::ScriptMessage message = {};
    message.TypeName = type;
    message.Payload = payload;
    message.PayloadSize = size;
    message.SourceID = sourceID;
    xg::Route route = {};
    route.Type = xg::RouteType::Filtered;
    route.Predicate = &xg::mcp::IsRecipient;
    messenger->Send(message, route);

    xg::mcp::_recipients = nullptr;
    xg::mcp::_recipientCount = 0;
    return xg::mcp::_delivered;
}

XG_MODULE_EXPORT const char* XG_MCPGetRenderer(xg::ScriptEngine* engine)
{
    const xg::EngineConfig* config = engine ? engine->GetEngineConfig() : nullptr;
    return config ? config->RendererModule : nullptr;
}
