// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/GpuCulling.h"
#include <algorithm>
#include <cmath>

namespace xg::rg {

    namespace
    {
        constexpr uint32_t GroupSize = 64;

        uint32_t GroupsFor(uint32_t count)
        {
            return count / GroupSize + (count % GroupSize != 0 ? 1u : 0u);
        }
    }

    void BuildCullPlanes(const float* viewProjection, float planes[6][4])
    {
        for (int k = 0; k < 4; ++k)
        {
            const float* row = viewProjection + k * 4;
            planes[0][k] = row[3] + row[0];
            planes[1][k] = row[3] - row[0];
            planes[2][k] = row[3] + row[1];
            planes[3][k] = row[3] - row[1];
            planes[4][k] = row[2];
            planes[5][k] = row[3] - row[2];
        }
    }

    bool OutsidePlanes(const float planes[6][4], const float* boundsMin, const float* boundsMax)
    {
        for (int i = 0; i < 6; ++i)
        {
            const float* plane = planes[i];
            float distance = plane[3];
            float reach = 0.0f;
            float size = std::fabs(plane[3]);
            for (int axis = 0; axis < 3; ++axis)
            {
                const float center = (boundsMin[axis] + boundsMax[axis]) * 0.5f;
                const float extent = (boundsMax[axis] - boundsMin[axis]) * 0.5f;
                distance += center * plane[axis];
                reach += extent * std::fabs(plane[axis]);
                size += std::fabs(center) * std::fabs(plane[axis]);
            }
            if (distance + reach < -(size + reach) * 1e-5f)
                return true;
        }
        return false;
    }

    uint64_t CullWorkBytes(uint32_t slots)
    {
        const uint64_t blocks = GroupsFor(slots);
        const uint64_t pages = GroupsFor(static_cast<uint32_t>(blocks));
        return static_cast<uint64_t>(slots) * 4 + blocks * 12 + pages * 4;
    }

    CullGroups CullGroupsOf(const shaders::CullConstants& constants)
    {
        CullGroups groups;
        groups.Test = GroupsFor(constants.SlotCount);
        groups.Count = GroupsFor(groups.Test);
        groups.Compact = GroupsFor((std::max)(constants.SlotCount, constants.BinCount));
        return groups;
    }

    CullBufferStore::~CullBufferStore()
    {
        for (Entry& entry : _entries)
            Destroy(entry);
    }

    void CullBufferStore::Destroy(Entry& entry)
    {
        if (entry.Value.Work)
            _device.DestroyBuffer(entry.Value.Work);
        if (entry.Value.Arguments)
            _device.DestroyBuffer(entry.Value.Arguments);
        entry.Value = {};
    }

    bool CullBufferStore::Acquire(uint64_t key, uint64_t workBytes, uint64_t argumentBytes, Buffers& buffers)
    {
        auto entry = std::find_if(_entries.begin(), _entries.end(), [key](const Entry& item) { return item.Key == key; });
        if (entry == _entries.end())
            entry = _entries.insert(_entries.end(), Entry{ key });
        entry->LastUsed = _frame;
        Buffers& value = entry->Value;
        value.Created = false;
        if (value.WorkBytes < workBytes || value.ArgumentBytes < argumentBytes)
        {
            const uint64_t work = value.WorkBytes >= workBytes ? value.WorkBytes : ((std::max)(workBytes, value.WorkBytes * 3 / 2) + 15) & ~15ull;
            const uint64_t arguments = value.ArgumentBytes >= argumentBytes ? value.ArgumentBytes
                : (std::max)(argumentBytes, value.ArgumentBytes * 2 / sizeof(rhi::DrawIndexedArguments) * sizeof(rhi::DrawIndexedArguments));
            Destroy(*entry);
            value.Work = _device.CreateBuffer({ work, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "GPU Cull Instances" });
            value.Arguments = _device.CreateBuffer({ arguments, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::Indirect | rhi::BufferUsage::CopySrc,
                rhi::MemoryKind::Device, "GPU Cull Arguments" });
            if (!value.Work || !value.Arguments)
            {
                Destroy(*entry);
                return false;
            }
            value.WorkBytes = work;
            value.ArgumentBytes = arguments;
            value.Created = true;
        }
        buffers = value;
        return true;
    }

    void CullBufferStore::EndFrame()
    {
        for (size_t i = _entries.size(); i > 0; --i)
        {
            Entry& entry = _entries[i - 1];
            if (_frame - entry.LastUsed < KeepFrames)
                continue;
            Destroy(entry);
            _entries.erase(_entries.begin() + static_cast<std::ptrdiff_t>(i - 1));
        }
        ++_frame;
    }

}
