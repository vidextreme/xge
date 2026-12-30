// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <array>
#include <string>
#include <vector>
#include "xgFrameTimings.h"

namespace xg
{
    class FrameTimingsImpl final : public FrameTimings
    {
    public:
        void SetOn(bool on) override { _wanted = on; }
        bool IsOn() const override { return _on; }
        uint32_t Register(FrameTimeKind kind, const char* name, uint32_t moduleId) override;
        void Add(uint32_t id, double ms, uint32_t count) override;
        void Reset() override;
        uint64_t GetFrames() const override { return _frames; }
        uint32_t GetCount() const override { return static_cast<uint32_t>(_entries.size()); }
        bool Get(uint32_t index, FrameTimeInfo* info) const override;
        void SetSpansOn(bool on) override { _spansWanted = on; }
        bool AreSpansOn() const override { return _spansOn; }
        void AddSpan(uint32_t id, int64_t start, int64_t end) override;
        uint32_t GetSpans(FrameTimeSpan* spans, uint32_t capacity) const override;
        double GetSpanFrameMs() const override { return _spanFrameMs; }

        // Closes the frame's times and applies SetOn.
        void EndFrame();
        // The lane of the calling thread's spans.
        static void SetThreadLane(uint32_t lane);
        void RemoveModule(uint32_t moduleId);

    private:
        static constexpr uint32_t MaxLanes = 256;

        struct RawSpan
        {
            uint32_t Id;
            int64_t Start;
            int64_t End;
        };

        struct Entry
        {
            std::string Name;
            FrameTimeKind Kind = FrameTimeKind::Stage;
            uint32_t ModuleId = 0;
            uint32_t Stage = 0;
            uint32_t Count = 0;
            uint32_t FrameCount = 0;
            bool Alive = false;
            bool Seen = false;
            bool Ran = false;
            double FrameMs = 0.0;
            double LastMs = 0.0;
            double AverageMs = 0.0;
            double MaxMs = 0.0;
            double TotalMs = 0.0;
        };

        std::vector<Entry> _entries;
        // Each written by its own thread only, read between frames.
        std::array<std::vector<RawSpan>, MaxLanes> _lanes;
        std::vector<FrameTimeSpan> _spans;
        int64_t _frameStart = 0;
        double _spanFrameMs = 0.0;
        uint64_t _frames = 0;
        uint32_t _stage = 0;
        bool _on = false;
        bool _wanted = false;
        bool _spansOn = false;
        bool _spansWanted = false;
    };
}
