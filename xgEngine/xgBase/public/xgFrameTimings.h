// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <chrono>
#include <cstdint>
#include "xgBase.h"

namespace xg
{
    XG_ENUM(inherit = uint)
    enum class FrameTimeKind : uint32_t
    {
        // A whole part of the frame. Everything registered until the next stage starts belongs to it.
        Stage,
        // An engine system.
        System,
        // A component type's OnUpdate.
        Update,
        // A component type's OnFixedUpdate, summed over the frame's fixed steps.
        FixedUpdate,
        // A data update, with its command buffers.
        DataUpdate,
    };

    // One timed step. Name is valid until the entry's module unloads.
    struct FrameTimeInfo
    {
        const char* Name;
        uint32_t Id;
        uint32_t Stage;       // Id of its stage; 0 for a stage
        FrameTimeKind Kind;
        uint32_t ModuleId;    // 0 = the engine
        uint32_t Count;       // components or elements the last time it ran, 0 when it has none
        uint32_t Reserved;
        double LastMs;
        double AverageMs;     // moving average
        double MaxMs;         // since the last Reset
        double TotalMs;       // since the last Reset
    };

    // One run of a step, or of a batch of it, on one thread. Times count from the start of its frame.
    struct FrameTimeSpan
    {
        uint32_t Id;          // the step's FrameTimeInfo::Id
        uint32_t Lane;        // 0 = the main thread, then the workers from 1
        double StartMs;
        double EndMs;
    };

    // How long each step of the main thread's frame takes. Off by default: nothing is measured until SetOn(true), which
    // counts from the next frame on. Main thread only.
    class FrameTimings
    {
    public:
        virtual ~FrameTimings() = default;

        virtual void SetOn(bool on) = 0;
        virtual bool IsOn() const = 0;

        // The step's id; the same kind, name and module always give the same one.
        virtual uint32_t Register(FrameTimeKind kind, const char* name, uint32_t moduleId) = 0;
        // Adds to the step's time in this frame.
        virtual void Add(uint32_t id, double ms, uint32_t count) = 0;

        // Starts the totals and maximums again.
        virtual void Reset() = 0;
        // Frames measured since the last Reset.
        virtual uint64_t GetFrames() const = 0;
        // The steps in the order they first ran.
        virtual uint32_t GetCount() const = 0;
        // False for an index out of range or a step whose module is gone.
        virtual bool Get(uint32_t index, FrameTimeInfo* info) const = 0;

        // Also keep when and on which thread each step ran. Needs SetOn, applies from the next frame on.
        virtual void SetSpansOn(bool on) = 0;
        virtual bool AreSpansOn() const = 0;
        // start and end: nanoseconds of std::chrono::steady_clock. From any thread, for work the frame waits for.
        virtual void AddSpan(uint32_t id, int64_t start, int64_t end) = 0;
        // Copies up to capacity spans of the last whole frame, by thread and start. Returns how many there are.
        virtual uint32_t GetSpans(FrameTimeSpan* spans, uint32_t capacity) const = 0;
        // The length of the frame GetSpans returns.
        virtual double GetSpanFrameMs() const = 0;
    };

    inline int64_t FrameTimeNow()
    {
        return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch()).count();
    }

    // Times its own lifetime as one step while the timings are on.
    class FrameTimeScope
    {
    public:
        FrameTimeScope(FrameTimings* timings, FrameTimeKind kind, const char* name)
            : _timings(timings && timings->IsOn() ? timings : nullptr)
        {
            if (!_timings)
                return;
            _id = _timings->Register(kind, name, 0);
            _start = FrameTimeNow();
        }

        ~FrameTimeScope()
        {
            if (!_timings)
                return;
            const int64_t end = FrameTimeNow();
            _timings->Add(_id, static_cast<double>(end - _start) * 1e-6, 0);
            if (_timings->AreSpansOn())
                _timings->AddSpan(_id, _start, end);
        }

        FrameTimeScope(const FrameTimeScope&) = delete;
        FrameTimeScope& operator=(const FrameTimeScope&) = delete;

    private:
        FrameTimings* _timings;
        uint32_t _id = 0;
        int64_t _start = 0;
    };
}
