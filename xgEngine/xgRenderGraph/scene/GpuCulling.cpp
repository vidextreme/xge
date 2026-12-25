// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/GpuCulling.h"
#include <algorithm>
#include <cmath>
#include <cstring>

namespace xg::rg {

    namespace
    {
        constexpr uint32_t GroupSize = 64;

        uint32_t GroupsFor(uint32_t count)
        {
            return count / GroupSize + (count % GroupSize != 0 ? 1u : 0u);
        }
    }

    bool IsCurvedShadow(const float* viewProjection)
    {
        const float* m = viewProjection;
        return m[15] < 0.0f && m[3] * m[3] + m[7] * m[7] + m[11] * m[11] < 0.5f;
    }

    void BuildCullPlanes(const float* viewProjection, float planes[6][4])
    {
        if (IsCurvedShadow(viewProjection))
        {
            for (int k = 0; k < 4; ++k)
            {
                const float* row = viewProjection + k * 4;
                const float one = k == 3 ? 1.0f : 0.0f;
                for (int axis = 0; axis < 3; ++axis)
                {
                    planes[axis * 2][k] = one + row[axis];
                    planes[axis * 2 + 1][k] = one - row[axis];
                }
            }
            planes[4][3] += viewProjection[15];
            return;
        }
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

    bool PackMeshlets(const MeshDesc& mesh, const MeshletsDesc& meshlets, std::vector<uint8_t>& data, uint32_t& vertexOffset, uint32_t& triangleOffset)
    {
        if (meshlets.Size < sizeof(MeshletsDesc) || !meshlets.Meshlets || !meshlets.Vertices || !meshlets.Triangles)
            return false;
        const uint64_t recordBytes = static_cast<uint64_t>(meshlets.MeshletCount) * sizeof(MeshletDesc);
        const uint64_t vertexBytes = static_cast<uint64_t>(meshlets.VertexCount) * sizeof(uint32_t);
        const uint32_t triangles = meshlets.TriangleBytes / 3;
        const uint64_t bytes = recordBytes + vertexBytes + static_cast<uint64_t>(triangles) * sizeof(uint32_t);
        if (bytes > UINT32_MAX)
            return false;
        data.assign(static_cast<size_t>(bytes), 0);
        std::memcpy(data.data(), meshlets.Meshlets, static_cast<size_t>(recordBytes));
        std::memcpy(data.data() + recordBytes, meshlets.Vertices, static_cast<size_t>(vertexBytes));
        const uint32_t* vertices = reinterpret_cast<const uint32_t*>(data.data() + recordBytes);
        uint32_t* packed = reinterpret_cast<uint32_t*>(data.data() + recordBytes + vertexBytes);
        uint64_t total = 0;
        for (uint32_t m = 0; m < meshlets.MeshletCount; ++m)
        {
            MeshletDesc record;
            std::memcpy(&record, data.data() + static_cast<size_t>(m) * sizeof(record), sizeof(record));
            if (record.VertexCount > MeshletBlock || static_cast<uint64_t>(record.VertexOffset) + record.VertexCount > meshlets.VertexCount
                || static_cast<uint64_t>(record.TriangleOffset) + record.TriangleCount > triangles)
                return false;
            total += record.TriangleCount;
            for (uint32_t t = record.TriangleOffset; t < record.TriangleOffset + record.TriangleCount; ++t)
            {
                const uint8_t* corners = meshlets.Triangles + static_cast<size_t>(t) * 3;
                if ((std::max)({ corners[0], corners[1], corners[2] }) >= record.VertexCount)
                    return false;
                packed[t] = corners[0] | static_cast<uint32_t>(corners[1]) << 8 | static_cast<uint32_t>(corners[2]) << 16;
            }
        }
        if (total * 3 != static_cast<uint64_t>(mesh.IndexCount)
            || std::any_of(vertices, vertices + meshlets.VertexCount, [&mesh](uint32_t v) { return v >= static_cast<uint32_t>(mesh.VertexCount); }))
            return false;
        vertexOffset = static_cast<uint32_t>(recordBytes);
        triangleOffset = static_cast<uint32_t>(recordBytes + vertexBytes);
        return true;
    }

    uint64_t MeshletWorkBytes(uint32_t blocks, uint32_t bins)
    {
        constexpr uint64_t PlanStride = 32;
        return static_cast<uint64_t>(blocks) * (MeshletBlock * 4 + 8) + static_cast<uint64_t>(GroupsFor(blocks)) * 8 + bins * PlanStride;
    }

    std::vector<PyramidLevel> PyramidLevels(uint32_t width, uint32_t height)
    {
        std::vector<PyramidLevel> levels;
        uint32_t offset = 0;
        while (width != 0 && height != 0 && levels.size() < shaders::MaxPyramidLevels)
        {
            const bool last = width <= 2 && height <= 2;
            width = (width + 1) / 2;
            height = (height + 1) / 2;
            levels.push_back({ width, height, offset });
            offset += width * height * static_cast<uint32_t>(sizeof(float));
            if (last)
                break;
        }
        return levels;
    }

    uint64_t PyramidBytes(const std::vector<PyramidLevel>& levels)
    {
        return levels.empty() ? 0 : levels.back().Offset + static_cast<uint64_t>(levels.back().Width) * levels.back().Height * sizeof(float);
    }

    void SetPyramid(shaders::OcclusionConstants& constants, const float* viewProjection, uint32_t width, uint32_t height,
        const std::vector<PyramidLevel>& levels)
    {
        std::copy(viewProjection, viewProjection + 16, constants.ViewProjection);
        constants.Width = width;
        constants.Height = height;
        constants.LevelCount = static_cast<uint32_t>(levels.size());
        for (size_t i = 0; i < levels.size(); ++i)
            constants.Levels[i] = levels[i].Offset;
    }

    bool BehindPyramid(const shaders::OcclusionConstants& constants, const float* pyramid, const float* boundsMin, const float* boundsMax)
    {
        const float* m = constants.ViewProjection;
        float from[2] = { 1e30f, 1e30f };
        float to[2] = { -1e30f, -1e30f };
        float nearest = 1e30f;
        for (int corner = 0; corner < 8; ++corner)
        {
            const float p[3] = { corner & 1 ? boundsMax[0] : boundsMin[0], corner & 2 ? boundsMax[1] : boundsMin[1], corner & 4 ? boundsMax[2] : boundsMin[2] };
            float clip[4];
            for (int c = 0; c < 4; ++c)
                clip[c] = p[0] * m[c] + p[1] * m[4 + c] + p[2] * m[8 + c] + m[12 + c];
            if (clip[3] <= 0.0f || clip[2] <= 0.0f)
                return false;
            const float size = std::fabs(p[0] * m[2]) + std::fabs(p[1] * m[6]) + std::fabs(p[2] * m[10]) + std::fabs(m[14]);
            const float place[2] = { clip[0] / clip[3], -clip[1] / clip[3] };
            for (int axis = 0; axis < 2; ++axis)
            {
                from[axis] = (std::min)(from[axis], place[axis]);
                to[axis] = (std::max)(to[axis], place[axis]);
            }
            nearest = (std::min)(nearest, (clip[2] - size * 1e-6f) / clip[3]);
        }
        const uint32_t view[2] = { constants.Width, constants.Height };
        uint32_t first[2];
        uint32_t last[2];
        for (int axis = 0; axis < 2; ++axis)
        {
            const float size = static_cast<float>(view[axis]);
            first[axis] = static_cast<uint32_t>((std::min)((std::max)(std::floor((from[axis] * 0.5f + 0.5f) * size) - 1.0f, 0.0f), size - 1.0f));
            last[axis] = static_cast<uint32_t>((std::min)((std::max)(std::floor((to[axis] * 0.5f + 0.5f) * size) + 1.0f, 0.0f), size - 1.0f));
        }
        const uint32_t span = (std::max)(last[0] - first[0], last[1] - first[1]);
        uint32_t shift = 1;
        while (shift < constants.LevelCount && (span - 1) >> (shift + 1) != 0 && span > 4)
            ++shift;
        const float* level = pyramid + constants.Levels[shift - 1] / sizeof(float);
        const uint32_t rowTexels = (constants.Width + (1u << shift) - 1) >> shift;
        float farthest = 0.0f;
        for (uint32_t y = first[1] >> shift; y <= last[1] >> shift; ++y)
            for (uint32_t x = first[0] >> shift; x <= last[0] >> shift; ++x)
                farthest = (std::max)(farthest, level[y * rowTexels + x]);
        return nearest > farthest;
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
        for (OcclusionEntry& entry : _occlusion)
            Destroy(entry);
        for (MeshletEntry& entry : _meshlets)
            Destroy(entry);
    }

    void CullBufferStore::Destroy(MeshletEntry& entry)
    {
        MeshletBuffers& value = entry.Value;
        for (const MeshletBuffer* buffer : { &value.Work, &value.History, &value.Arguments[0], &value.Arguments[1], &value.Indices })
            if (buffer->Buffer)
                _device.DestroyBuffer(buffer->Buffer);
        value = {};
    }

    void CullBufferStore::Destroy(OcclusionEntry& entry)
    {
        if (entry.Value.Pyramid)
            _device.DestroyBuffer(entry.Value.Pyramid);
        if (entry.Value.History)
            _device.DestroyBuffer(entry.Value.History);
        entry.Value = {};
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

    bool CullBufferStore::AcquireOcclusion(uint64_t key, uint64_t pyramidBytes, uint64_t historyBytes, OcclusionBuffers& buffers)
    {
        auto entry = std::find_if(_occlusion.begin(), _occlusion.end(), [key](const OcclusionEntry& item) { return item.Key == key; });
        if (entry == _occlusion.end())
            entry = _occlusion.insert(_occlusion.end(), OcclusionEntry{ key });
        entry->LastUsed = _frame;
        OcclusionBuffers& value = entry->Value;
        auto grow = [this](rhi::BufferHandle& buffer, uint64_t& size, uint64_t needed, bool& created, const char* name) {
            created = false;
            if (size >= needed && buffer)
                return true;
            const uint64_t bytes = ((std::max)(needed, size * 3 / 2) + 15) & ~15ull;
            if (buffer)
                _device.DestroyBuffer(buffer);
            buffer = _device.CreateBuffer({ bytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, name });
            size = buffer ? bytes : 0;
            created = static_cast<bool>(buffer);
            return created;
        };
        const bool pyramid = grow(value.Pyramid, value.PyramidBytes, pyramidBytes, value.PyramidCreated, "GPU Cull Depth Pyramid");
        const bool history = grow(value.History, value.HistoryBytes, historyBytes, value.HistoryCreated, "GPU Cull Visible Last Frame");
        if (!pyramid || !history)
        {
            Destroy(*entry);
            return false;
        }
        buffers = value;
        return true;
    }

    bool CullBufferStore::AcquireMeshlets(uint64_t key, uint32_t blocks, uint32_t bins, uint64_t indexBytes, MeshletBuffers& buffers)
    {
        auto entry = std::find_if(_meshlets.begin(), _meshlets.end(), [key](const MeshletEntry& item) { return item.Key == key; });
        if (entry == _meshlets.end())
            entry = _meshlets.insert(_meshlets.end(), MeshletEntry{ key });
        entry->LastUsed = _frame;
        MeshletBuffers& value = entry->Value;
        auto grow = [this](MeshletBuffer& buffer, uint64_t needed, rhi::BufferUsage usage, const char* name) {
            buffer.Created = false;
            if (buffer.Buffer && buffer.Bytes >= needed)
                return true;
            if (buffer.Buffer)
                _device.DestroyBuffer(buffer.Buffer);
            const uint64_t bytes = ((std::max)(needed, buffer.Bytes * 5 / 4) + 15) & ~15ull;
            buffer.Buffer = _device.CreateBuffer({ bytes, rhi::BufferUsage::StorageWrite | usage, rhi::MemoryKind::Device, name });
            buffer.Bytes = buffer.Buffer ? bytes : 0;
            buffer.Created = static_cast<bool>(buffer.Buffer);
            return buffer.Created;
        };
        const bool ready = grow(value.Work, MeshletWorkBytes(blocks, bins), rhi::BufferUsage::CopySrc, "Meshlet Cull Work")
            && grow(value.History, static_cast<uint64_t>(blocks) * MeshletBlock * sizeof(uint32_t), rhi::BufferUsage::CopySrc, "Meshlets Visible Last Frame")
            && grow(value.Arguments[0], MeshletArgumentBytes(bins), rhi::BufferUsage::Indirect | rhi::BufferUsage::CopySrc, "Meshlet Arguments")
            && grow(value.Arguments[1], MeshletArgumentBytes(bins), rhi::BufferUsage::Indirect | rhi::BufferUsage::CopySrc, "Meshlet Late Arguments")
            && grow(value.Indices, indexBytes, rhi::BufferUsage::Index | rhi::BufferUsage::CopySrc, "Meshlet Indices");
        if (!ready)
        {
            Destroy(*entry);
            return false;
        }
        buffers = value;
        return true;
    }

    template <typename T>
    void CullBufferStore::Expire(std::vector<T>& entries)
    {
        for (size_t i = entries.size(); i > 0; --i)
        {
            T& entry = entries[i - 1];
            if (_frame - entry.LastUsed < KeepFrames)
                continue;
            Destroy(entry);
            entries.erase(entries.begin() + static_cast<std::ptrdiff_t>(i - 1));
        }
    }

    void CullBufferStore::EndFrame()
    {
        Expire(_entries);
        Expire(_occlusion);
        Expire(_meshlets);
        ++_frame;
    }

}
