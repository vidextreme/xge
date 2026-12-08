// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgLog.h"
#include "xgModules.h"
#include "xgScriptEngine.h"
#include "xgScriptModule.h"

XG_MODULE_EXPORT void XG_AddLogCallbackForEngine(
    xg::ScriptEngine* engine,
    xg::LogCallback callback)
{
    if (!engine || !callback)
        return;

    engine->AddLogCallback(callback);
}

XG_MODULE_EXPORT void XG_RemoveLogCallbackForEngine(
    xg::ScriptEngine* engine,
    xg::LogCallback callback)
{
    if (!engine || !callback)
        return;

    engine->RemoveLogCallback(callback);
}

XG_MODULE_EXPORT void XG_LogForEngine(
    xg::ScriptEngine* engine,
    int32_t type,
    const char* message)
{
    if (!engine || !message)
        return;

    if (xg::Logger* logger = engine->GetLogger())
        logger->Write(type, message);
}

// Like XG_LogForEngine, attributed to the module with that numeric id.
XG_MODULE_EXPORT void XG_LogForEngineModule(
    xg::ScriptEngine* engine,
    uint32_t moduleId,
    int32_t type,
    const char* message)
{
    if (!engine || !message)
        return;

    xg::ScriptModule* module = engine->GetScriptModule(moduleId);
    if (xg::Logger* logger = engine->GetLogger())
        logger->WriteFrom(type, module ? module->GetId() : nullptr, message);
}

XG_MODULE_EXPORT void XG_AddModuleLogCallbackForEngine(xg::ScriptEngine* engine, xg::ModuleLogCallback callback)
{
    if (engine && callback)
        engine->AddModuleLogCallback(callback);
}

XG_MODULE_EXPORT void XG_RemoveModuleLogCallbackForEngine(xg::ScriptEngine* engine, xg::ModuleLogCallback callback)
{
    if (engine && callback)
        engine->RemoveModuleLogCallback(callback);
}
