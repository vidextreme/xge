// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>

namespace xg
{
    class ScriptEngine;

    // XG_AUDIO_TEST=clips|events|all: drives the module's AudioSystem through a recording backend (clip-based, event-based
    // or both) and logs [AudioTest] lines, then puts the configured backend back.
    void RunAudioTest(ScriptEngine* engine, uint32_t moduleId, const char* mode);
}
