// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "xgScriptEngine.h"
#include "xgFrameTimings.h"

namespace
{
    xg::FrameTimings* TimingsOf(xg::ScriptEngine* engine)
    {
        return engine ? engine->GetFrameTimings() : nullptr;
    }
}

XG_MODULE_EXPORT void XG_FrameTimingsSetOn(xg::ScriptEngine* engine, bool on)
{
    if (xg::FrameTimings* timings = TimingsOf(engine))
        timings->SetOn(on);
}

XG_MODULE_EXPORT bool XG_FrameTimingsIsOn(xg::ScriptEngine* engine)
{
    const xg::FrameTimings* timings = TimingsOf(engine);
    return timings && timings->IsOn();
}

XG_MODULE_EXPORT uint32_t XG_FrameTimingsRegister(xg::ScriptEngine* engine, uint32_t kind, const char* name, uint32_t moduleId)
{
    xg::FrameTimings* timings = TimingsOf(engine);
    return timings ? timings->Register(static_cast<xg::FrameTimeKind>(kind), name, moduleId) : 0;
}

XG_MODULE_EXPORT void XG_FrameTimingsAdd(xg::ScriptEngine* engine, uint32_t id, double ms, uint32_t count)
{
    xg::FrameTimings* timings = TimingsOf(engine);
    if (!timings)
        return;
    timings->Add(id, ms, count);
    if (timings->AreSpansOn())
    {
        const int64_t end = xg::FrameTimeNow();
        timings->AddSpan(id, end - static_cast<int64_t>(ms * 1e6), end);
    }
}

XG_MODULE_EXPORT void XG_FrameTimingsReset(xg::ScriptEngine* engine)
{
    if (xg::FrameTimings* timings = TimingsOf(engine))
        timings->Reset();
}

XG_MODULE_EXPORT uint64_t XG_FrameTimingsGetFrames(xg::ScriptEngine* engine)
{
    const xg::FrameTimings* timings = TimingsOf(engine);
    return timings ? timings->GetFrames() : 0;
}

XG_MODULE_EXPORT uint32_t XG_FrameTimingsGetCount(xg::ScriptEngine* engine)
{
    const xg::FrameTimings* timings = TimingsOf(engine);
    return timings ? timings->GetCount() : 0;
}

XG_MODULE_EXPORT bool XG_FrameTimingsGet(xg::ScriptEngine* engine, uint32_t index, xg::FrameTimeInfo* info)
{
    const xg::FrameTimings* timings = TimingsOf(engine);
    return timings && timings->Get(index, info);
}

XG_MODULE_EXPORT void XG_FrameTimingsSetSpansOn(xg::ScriptEngine* engine, bool on)
{
    if (xg::FrameTimings* timings = TimingsOf(engine))
        timings->SetSpansOn(on);
}

XG_MODULE_EXPORT uint32_t XG_FrameTimingsGetSpans(xg::ScriptEngine* engine, xg::FrameTimeSpan* spans, uint32_t capacity, double* frameMs)
{
    const xg::FrameTimings* timings = TimingsOf(engine);
    if (frameMs)
        *frameMs = timings ? timings->GetSpanFrameMs() : 0.0;
    return timings ? timings->GetSpans(spans, capacity) : 0;
}
