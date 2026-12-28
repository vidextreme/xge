// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The XG_Input* C ABI for scripts, over the engine's InputSystem: this frame's keyboard, mouse and gamepad state.
#include "pch.h"
#include "xgInput.h"
#include "xgScriptEngine.h"

namespace
{
    xg::InputSystem* InputOf(xg::ScriptEngine* engine)
    {
        return engine ? engine->GetSubsystem<xg::InputSystem>() : nullptr;
    }
}

XG_MODULE_EXPORT const xg::InputState* XG_InputGetState(xg::ScriptEngine* engine)
{
    xg::InputSystem* input = InputOf(engine);
    return input ? input->GetState() : nullptr;
}

XG_MODULE_EXPORT const xg::InputState* XG_InputGetTopState(xg::ScriptEngine* engine)
{
    xg::InputSystem* input = InputOf(engine);
    return input ? input->GetTopState() : nullptr;
}

XG_MODULE_EXPORT void XG_InputSetGameBlocked(xg::ScriptEngine* engine, int32_t blocked)
{
    if (xg::InputSystem* input = InputOf(engine))
        input->SetGameBlocked(blocked != 0);
}

XG_MODULE_EXPORT int32_t XG_InputIsGameBlocked(xg::ScriptEngine* engine)
{
    xg::InputSystem* input = InputOf(engine);
    return input && input->IsGameBlocked() ? 1 : 0;
}
