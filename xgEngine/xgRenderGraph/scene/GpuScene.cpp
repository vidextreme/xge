// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/GpuScene.h"
#include "features/RenderResources.h"
#include <algorithm>
#include <cstring>

namespace xg::rg {

    void GpuScene::BuildInstance(const SceneDraw& draw, const RenderMesh* mesh, const GpuInstance* previous, GpuInstance& instance)
    {
        instance = {};
        for (int row = 0; row < 3; ++row)
            for (int k = 0; k < 4; ++k)
                instance.World[row * 4 + k] = k < 3 ? draw.World[row * 4 + k] : draw.World[12 + row];
        if (previous)
            std::memcpy(instance.PrevWorld, previous->World, sizeof(instance.PrevWorld));
        else
            std::memcpy(instance.PrevWorld, instance.World, sizeof(instance.PrevWorld));
        if (mesh && mesh->HasBounds)
        {
            for (int axis = 0; axis < 3; ++axis)
            {
                float low = draw.World[12 + axis];
                float high = low;
                for (int k = 0; k < 3; ++k)
                {
                    const float a = draw.World[k * 4 + axis] * mesh->BoundsMin[k];
                    const float b = draw.World[k * 4 + axis] * mesh->BoundsMax[k];
                    low += (std::min)(a, b);
                    high += (std::max)(a, b);
                }
                instance.BoundsMin[axis] = low;
                instance.BoundsMax[axis] = high;
            }
        }
        instance.Mesh = static_cast<uint32_t>(draw.Mesh);
        instance.Material = static_cast<uint32_t>(draw.Material);
        instance.Flags = static_cast<uint32_t>(draw.Flags);
    }

    bool GpuScene::Upload(RenderResources& resources, rhi::CommandList& commands, uint32_t first, uint32_t count)
    {
        const uint64_t size = static_cast<uint64_t>(count) * sizeof(GpuInstance);
        rhi::TransientSlice staging;
        if (!resources.Device->AllocateTransient(size, 16, staging))
            return false;
        std::memcpy(staging.Cpu, &_next[first], static_cast<size_t>(size));
        commands.CopyBuffer(staging.Buffer, staging.Offset, _buffer, static_cast<uint64_t>(first) * sizeof(GpuInstance), size);
        return true;
    }

    void GpuScene::Release(RenderResources& resources)
    {
        if (_buffer && resources.Device)
            resources.Device->DestroyBuffer(_buffer);
        _buffer = {};
        _bufferIndex = rhi::InvalidBindless;
        _capacity = 0;
        _mirror.clear();
        _next.clear();
        _lastUploads = 0;
    }

    void GpuScene::Update(RenderResources& resources, const std::vector<SceneDraw>& draws)
    {
        _lastUploads = 0;
        const uint32_t count = static_cast<uint32_t>(draws.size());
        _next.resize(count);
        for (uint32_t i = 0; i < count; ++i)
            BuildInstance(draws[i], resources.FindMesh(draws[i].Mesh), i < _mirror.size() ? &_mirror[i] : nullptr, _next[i]);

        bool full = false;
        if (count > _capacity)
        {
            uint32_t capacity = (std::max)(_capacity * 2, 256u);
            while (capacity < count)
                capacity *= 2;
            const rhi::BufferHandle buffer = resources.Device->CreateBuffer({ static_cast<uint64_t>(capacity) * sizeof(GpuInstance),
                rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst, rhi::MemoryKind::Device, "GPU Scene Instances" });
            if (!buffer)
                return;
            if (_buffer)
                resources.Device->DestroyBuffer(_buffer);
            _buffer = buffer;
            _bufferIndex = resources.Device->BufferIndex(buffer);
            _capacity = capacity;
            full = true;
        }

        rhi::CommandList* commands = nullptr;
        uint32_t i = 0;
        while (i < count)
        {
            const bool changed = full || i >= _mirror.size() || std::memcmp(&_next[i], &_mirror[i], sizeof(GpuInstance)) != 0;
            if (!changed)
            {
                ++i;
                continue;
            }
            uint32_t end = i + 1;
            while (end < count && (full || end >= _mirror.size() || std::memcmp(&_next[end], &_mirror[end], sizeof(GpuInstance)) != 0))
                ++end;
            if (!commands)
            {
                commands = resources.Device->UploadCommands();
                if (!commands)
                {
                    _mirror.clear();
                    return;
                }
                commands->BufferBarrier(_buffer, full ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::CopyDst);
            }
            if (!Upload(resources, *commands, i, end - i))
            {
                commands->BufferBarrier(_buffer, rhi::BufferState::CopyDst, rhi::BufferState::ShaderRead);
                _mirror.clear();
                return;
            }
            _lastUploads += end - i;
            i = end;
        }
        if (commands)
            commands->BufferBarrier(_buffer, rhi::BufferState::CopyDst, rhi::BufferState::ShaderRead);
        _mirror.swap(_next);
    }

}
