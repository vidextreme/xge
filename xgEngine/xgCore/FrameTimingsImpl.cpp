// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "FrameTimingsImpl.h"
#include <algorithm>

namespace xg
{
    uint32_t FrameTimingsImpl::Register(FrameTimeKind kind, const char* name, uint32_t moduleId)
    {
        if (!name)
            return 0;
        uint32_t id = 0;
        for (uint32_t i = 0; i < static_cast<uint32_t>(_entries.size()) && id == 0; ++i)
        {
            const Entry& entry = _entries[i];
            if (entry.Alive && entry.Kind == kind && entry.ModuleId == moduleId && entry.Name == name)
                id = i + 1;
        }
        if (id == 0)
        {
            Entry entry;
            entry.Name = name;
            entry.Kind = kind;
            entry.ModuleId = moduleId;
            entry.Stage = kind == FrameTimeKind::Stage ? 0 : _stage;
            entry.Alive = true;
            _entries.push_back(std::move(entry));
            id = static_cast<uint32_t>(_entries.size());
        }
        if (kind == FrameTimeKind::Stage)
            _stage = id;
        return id;
    }

    void FrameTimingsImpl::Add(uint32_t id, double ms, uint32_t count)
    {
        if (!_on || id == 0 || id > _entries.size())
            return;
        Entry& entry = _entries[id - 1];
        entry.FrameMs += ms;
        entry.FrameCount = (std::max)(entry.FrameCount, count);
        entry.Ran = true;
    }

    void FrameTimingsImpl::EndFrame()
    {
        static constexpr double AverageWeight = 0.05;

        if (_on)
        {
            ++_frames;
            for (Entry& entry : _entries)
            {
                entry.LastMs = entry.FrameMs;
                if (entry.Ran)
                    entry.Count = entry.FrameCount;
                entry.Ran = false;
                entry.AverageMs = entry.Seen ? entry.AverageMs + (entry.FrameMs - entry.AverageMs) * AverageWeight : entry.FrameMs;
                entry.MaxMs = (std::max)(entry.MaxMs, entry.FrameMs);
                entry.TotalMs += entry.FrameMs;
                entry.Seen = true;
                entry.FrameMs = 0.0;
                entry.FrameCount = 0;
            }
        }
        _on = _wanted;
        _stage = 0;
    }

    void FrameTimingsImpl::Reset()
    {
        _frames = 0;
        for (Entry& entry : _entries)
        {
            entry.MaxMs = 0.0;
            entry.TotalMs = 0.0;
            entry.Seen = false;
        }
    }

    void FrameTimingsImpl::RemoveModule(uint32_t moduleId)
    {
        for (Entry& entry : _entries)
            if (moduleId != 0 && entry.ModuleId == moduleId)
                entry = {};
    }

    bool FrameTimingsImpl::Get(uint32_t index, FrameTimeInfo* info) const
    {
        if (!info || index >= _entries.size() || !_entries[index].Alive)
            return false;
        const Entry& entry = _entries[index];
        *info = { entry.Name.c_str(), index + 1, entry.Stage, entry.Kind, entry.ModuleId, entry.Count, 0u, entry.LastMs, entry.AverageMs, entry.MaxMs, entry.TotalMs };
        return true;
    }
}
