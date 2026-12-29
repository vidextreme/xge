// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "scene/GpuScene.h"
#include "features/RenderResources.h"
#include <algorithm>
#include <cstring>
#include <numeric>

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
        instance.Flags = (static_cast<uint32_t>(draw.Flags) & ~InstanceNoBounds) | (mesh && mesh->HasBounds ? 0u : InstanceNoBounds);
    }

    namespace
    {
        uint32_t HiddenCount(uint32_t flags)
        {
            return flags & static_cast<uint32_t>(SceneDrawFlags::EditorHidden) ? 1u : 0u;
        }

        uint64_t CastOf(const RenderResources& resources, const GpuInstance& instance)
        {
            const RenderMesh* mesh = instance.Mesh != 0 ? resources.FindMesh(instance.Mesh) : nullptr;
            const rhi::PipelineHandle pipeline = mesh ? resources.CasterPipeline(instance.Material) : rhi::PipelineHandle();
            if (!pipeline)
                return 0;
            uint64_t cast = 14695981039346656037ull;
            for (const uint32_t part : { mesh->Vertices.Id, mesh->Indices.Id, mesh->IndexCount, pipeline.Id })
            {
                cast = (cast ^ part) * 0x9E3779B97F4A7C15ull;
                cast ^= cast >> 32;
            }
            return cast | 1;
        }
    }

    void InstanceBins::Add(GpuInstance& instance)
    {
        const auto [entry, added] = _ids.try_emplace(static_cast<uint64_t>(instance.Mesh) << 32 | instance.Material, 0u);
        if (added)
        {
            if (_free.empty())
            {
                _free.push_back(static_cast<uint32_t>(_bins.size()));
                _bins.emplace_back();
            }
            entry->second = _free.back();
            _free.pop_back();
            _bins[entry->second] = { instance.Mesh, instance.Material };
        }
        instance.Bin = entry->second;
        InstanceBin& bin = _bins[instance.Bin];
        ++bin.Count;
        bin.Hidden += HiddenCount(instance.Flags);
        _changed = true;
    }

    void InstanceBins::Remove(const GpuInstance& instance)
    {
        InstanceBin& bin = _bins[instance.Bin];
        --bin.Count;
        bin.Hidden -= HiddenCount(instance.Flags);
        _changed = true;
    }

    void InstanceBins::ChangeFlags(uint32_t bin, uint32_t before, uint32_t after)
    {
        _bins[bin].Hidden += HiddenCount(after) - HiddenCount(before);
    }

    bool InstanceBins::Regroup(const std::vector<GpuInstance>& instances)
    {
        if (!_changed)
            return false;
        _changed = false;
        std::erase_if(_ids, [this](const auto& entry) {
            if (_bins[entry.second].Count != 0)
                return false;
            _bins[entry.second] = {};
            _free.push_back(entry.second);
            return true;
        });
        _next.resize(_bins.size());
        uint32_t first = 0;
        for (size_t b = 0; b < _bins.size(); ++b)
        {
            _bins[b].First = first;
            _next[b] = first;
            first += _bins[b].Count;
        }
        _slots.resize(first);
        for (uint32_t i = 0; i < instances.size(); ++i)
            if (instances[i].Mesh != 0)
                _slots[_next[instances[i].Bin]++] = i;
        return true;
    }

    void InstanceBins::Clear()
    {
        _bins.clear();
        _free.clear();
        _slots.clear();
        _ids.clear();
        _changed = true;
    }

    bool GpuScene::UploadTable(RenderResources& resources, Table& table, const void* data, uint64_t size, const char* name)
    {
        rhi::BufferState state = rhi::BufferState::ShaderRead;
        if (size > table.Capacity)
        {
            const uint64_t capacity = (std::max)((std::max)(size, table.Capacity * 2), static_cast<uint64_t>(1024));
            const rhi::BufferHandle buffer = resources.Device->CreateBuffer({ capacity, rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst,
                rhi::MemoryKind::Device, name });
            if (!buffer)
                return false;
            if (table.Buffer)
                resources.Device->DestroyBuffer(table.Buffer);
            table = { buffer, resources.Device->BufferIndex(buffer), capacity };
            state = rhi::BufferState::Undefined;
        }
        rhi::TransientSlice staging;
        rhi::CommandList* commands = resources.Device->UploadCommands();
        if (!commands)
            return false;
        commands->BufferBarrier(table.Buffer, state, rhi::BufferState::CopyDst);
        const bool copied = resources.Device->AllocateTransient(size, 16, staging);
        if (copied)
        {
            std::memcpy(staging.Cpu, data, static_cast<size_t>(size));
            commands->CopyBuffer(staging.Buffer, staging.Offset, table.Buffer, 0, size);
        }
        commands->BufferBarrier(table.Buffer, rhi::BufferState::CopyDst, rhi::BufferState::ShaderRead);
        return copied;
    }

    bool GpuScene::UploadBins(RenderResources& resources)
    {
        if (_slotsChanged)
        {
            const std::vector<uint32_t>& slots = _bins.Slots();
            if (!UploadTable(resources, _slotTable, slots.data(), slots.size() * sizeof(uint32_t), "GPU Scene Slots"))
                return false;
            _slotsChanged = false;
        }
        const std::vector<InstanceBin>& bins = _bins.Bins();
        _binNext.resize(bins.size());
        for (size_t b = 0; b < bins.size(); ++b)
        {
            const RenderMesh* mesh = resources.FindMesh(bins[b].Mesh);
            _binNext[b] = { bins[b].First, bins[b].Count, mesh ? mesh->IndexCount : 0u, 0u };
        }
        if (_binNext.size() != _binMirror.size() || std::memcmp(_binNext.data(), _binMirror.data(), _binNext.size() * sizeof(GpuBin)) != 0)
        {
            _binMirror.clear();
            if (!UploadTable(resources, _binTable, _binNext.data(), _binNext.size() * sizeof(GpuBin), "GPU Scene Bins"))
                return false;
            _binMirror = _binNext;
        }
        return _slotTable.Index != rhi::InvalidBindless && _binTable.Index != rhi::InvalidBindless;
    }

    uint64_t GpuScene::CountMeshletTriangles(const RenderResources& resources) const
    {
        uint64_t triangles = 0;
        for (const GpuInstance& instance : _mirror)
        {
            const RenderMesh* mesh = instance.Mesh != 0 ? resources.FindMesh(instance.Mesh) : nullptr;
            if (mesh && mesh->MeshletCount != 0)
                triangles += mesh->IndexCount / 3;
        }
        return triangles;
    }

    void GpuScene::PlanMeshlets(RenderResources& resources)
    {
        const std::vector<InstanceBin>& bins = _bins.Bins();
        const uint32_t clusterLimit = resources.Device->GetCapabilities().FullIndexRange ? UINT32_MAX / MeshletBlock : (1u << 24) / MeshletBlock;
        _meshletPlaces.assign(bins.size(), NoMeshlets);
        for (uint32_t b = 0; b < bins.size(); ++b)
        {
            const InstanceBin& bin = bins[b];
            const RenderMesh* mesh = bin.Count != 0 ? resources.FindMesh(bin.Mesh) : nullptr;
            if (!mesh || mesh->MeshletCount == 0)
                continue;
            const uint64_t clusters = static_cast<uint64_t>(bin.Count) * mesh->MeshletCount;
            const uint64_t blocks = (clusters + MeshletBlock - 1) / MeshletBlock;
            if (clusters > clusterLimit || _meshletBlocks + blocks > MaxDispatchGroups || !resources.MeshletMaterial(bin.Material))
                continue;
            _meshletPlaces[b] = static_cast<uint32_t>(_meshletBins.size());
            _meshletBins.push_back({ _meshletBlocks, bin.First, bin.Count, mesh->MeshletCount, b, mesh->MeshletIndex, mesh->MeshletVertexOffset,
                mesh->MeshletTriangleOffset });
            _meshletBlocks += static_cast<uint32_t>(blocks);
            _meshletTriangles += static_cast<uint64_t>(bin.Count) * (mesh->IndexCount / 3);
        }
        bool ready = !_meshletBins.empty() && _meshletTriangles >= resources.MeshletMinTriangles;
        const uint64_t bytes = _meshletBins.size() * sizeof(GpuMeshletBin);
        if (ready && (_meshletBins.size() != _meshletMirror.size() || std::memcmp(_meshletBins.data(), _meshletMirror.data(), bytes) != 0))
        {
            _meshletMirror.clear();
            ready = UploadTable(resources, _meshletTable, _meshletBins.data(), bytes, "GPU Scene Meshlet Bins");
            if (ready)
                _meshletMirror = _meshletBins;
        }
        if (!ready || _meshletTable.Index == rhi::InvalidBindless)
            _meshletBins.clear();
    }

    bool GpuScene::Upload(RenderResources& resources, rhi::CommandList& commands, uint32_t first, uint32_t count)
    {
        const uint64_t size = static_cast<uint64_t>(count) * sizeof(GpuInstance);
        rhi::TransientSlice staging;
        if (!resources.Device->AllocateTransient(size, 16, staging))
            return false;
        std::memcpy(staging.Cpu, &_mirror[first], static_cast<size_t>(size));
        commands.CopyBuffer(staging.Buffer, staging.Offset, _buffer, static_cast<uint64_t>(first) * sizeof(GpuInstance), size);
        return true;
    }

    void GpuScene::Release(RenderResources& resources)
    {
        if (resources.Device)
            for (const rhi::BufferHandle buffer : { _buffer, _slotTable.Buffer, _binTable.Buffer, _meshletTable.Buffer })
                if (buffer)
                    resources.Device->DestroyBuffer(buffer);
        _buffer = {};
        _slotTable = {};
        _binTable = {};
        _meshletTable = {};
        _binMirror.clear();
        _meshletMirror.clear();
        _meshletBins.clear();
        _slotsChanged = false;
        _binned = false;
        _bufferIndex = rhi::InvalidBindless;
        _capacity = 0;
        Forget();
        _lastUploads = 0;
    }

    void GpuScene::Forget()
    {
        _mirror.clear();
        _casts.clear();
        _casterChanges.clear();
        _allCastersChanged = _tracksCasters;
        _compareCasters = _tracksCasters;
        _moved.clear();
        _uploads.clear();
        _bins.Clear();
        _hasBins = false;
        _live = 0;
    }

    void GpuScene::SetBinning(bool on)
    {
        if (on == _hasBins)
            return;
        _hasBins = on;
        _bins.Clear();
        if (!on)
            return;
        for (uint32_t i = 0; i < _mirror.size(); ++i)
        {
            if (_mirror[i].Mesh == 0)
                continue;
            const uint32_t before = _mirror[i].Bin;
            _bins.Add(_mirror[i]);
            if (_mirror[i].Bin != before)
                _uploads.push_back(i);
        }
    }

    void GpuScene::Visit(const RenderResources& resources, const std::vector<SceneDraw>& draws, uint32_t slot, bool added, bool emptied)
    {
        const SceneDraw& draw = draws[slot];
        GpuInstance& instance = _mirror[slot];
        const GpuInstance before = instance;
        GpuInstance next;
        BuildInstance(draw, resources.FindMesh(draw.Mesh), before.Mesh != 0 && !emptied ? &before : nullptr, next);
        next.Bin = before.Bin;
        if (std::memcmp(next.PrevWorld, next.World, sizeof(next.World)) != 0)
            _nextMoved.push_back(slot);
        if (_tracksCasters)
            CompareCaster(resources, slot, before, next);
        if (!added && std::memcmp(&next, &before, sizeof(next)) == 0)
            return;
        _live += (next.Mesh != 0 ? 1u : 0u) - (before.Mesh != 0 ? 1u : 0u);
        if (_hasBins)
        {
            if (before.Mesh != 0 && before.Mesh == next.Mesh && before.Material == next.Material)
                _bins.ChangeFlags(before.Bin, before.Flags, next.Flags);
            else
            {
                if (before.Mesh != 0)
                    _bins.Remove(before);
                if (next.Mesh != 0)
                    _bins.Add(next);
            }
        }
        instance = next;
        _uploads.push_back(slot);
    }

    void GpuScene::TrackCasters(bool on)
    {
        if (on == _tracksCasters)
            return;
        _tracksCasters = on;
        _casts.clear();
        _casterChanges.clear();
        _allCastersChanged = on;
        _compareCasters = on;
    }

    void GpuScene::ForgetCasterChanges()
    {
        _casterChanges.clear();
        _allCastersChanged = _compareCasters;
    }

    void GpuScene::NoteCaster(const GpuInstance& instance, bool onlyHides)
    {
        if (_allCastersChanged)
            return;
        if (_casterChanges.size() >= MaxCasterChanges)
        {
            _casterChanges.clear();
            _allCastersChanged = true;
            return;
        }
        CasterChange& change = _casterChanges.emplace_back();
        std::memcpy(change.Min, instance.BoundsMin, sizeof(change.Min));
        std::memcpy(change.Max, instance.BoundsMax, sizeof(change.Max));
        change.Unbounded = (instance.Flags & InstanceNoBounds) != 0;
        change.Hidden = HiddenCount(instance.Flags) != 0;
        change.OnlyHides = onlyHides;
    }

    void GpuScene::CompareCaster(const RenderResources& resources, uint32_t slot, const GpuInstance& before, const GpuInstance& next)
    {
        const uint64_t was = _casts[slot];
        const uint64_t is = CastOf(resources, next);
        _casts[slot] = is;
        const bool same = was == is && std::memcmp(before.World, next.World, sizeof(next.World)) == 0
            && std::memcmp(before.BoundsMin, next.BoundsMin, sizeof(next.BoundsMin)) == 0 && std::memcmp(before.BoundsMax, next.BoundsMax, sizeof(next.BoundsMax)) == 0;
        if (same)
        {
            if (is != 0 && HiddenCount(before.Flags) != HiddenCount(next.Flags))
                NoteCaster(next, true);
            return;
        }
        if (was != 0)
            NoteCaster(before, false);
        if (is != 0)
            NoteCaster(next, false);
    }

    bool GpuScene::Reserve(RenderResources& resources, uint32_t count, bool& created)
    {
        created = false;
        if (count <= _capacity)
            return true;
        uint32_t capacity = (std::max)(_capacity * 2, 256u);
        while (capacity < count)
            capacity *= 2;
        const rhi::BufferHandle buffer = resources.Device->CreateBuffer({ static_cast<uint64_t>(capacity) * sizeof(GpuInstance),
            rhi::BufferUsage::Storage | rhi::BufferUsage::CopyDst, rhi::MemoryKind::Device, "GPU Scene Instances" });
        if (!buffer)
            return false;
        if (_buffer)
            resources.Device->DestroyBuffer(_buffer);
        _buffer = buffer;
        _bufferIndex = resources.Device->BufferIndex(buffer);
        _capacity = capacity;
        created = true;
        return true;
    }

    bool GpuScene::UploadInstances(RenderResources& resources)
    {
        const uint32_t count = static_cast<uint32_t>(_mirror.size());
        bool created = false;
        if (!Reserve(resources, count, created))
            return false;
        if (created)
        {
            _uploads.resize(count);
            std::iota(_uploads.begin(), _uploads.end(), 0u);
        }
        if (_uploads.empty())
            return true;
        rhi::CommandList* commands = resources.Device->UploadCommands();
        if (!commands)
            return false;
        commands->BufferBarrier(_buffer, created ? rhi::BufferState::Undefined : rhi::BufferState::ShaderRead, rhi::BufferState::CopyDst);
        bool copied = true;
        for (size_t i = 0; copied && i < _uploads.size();)
        {
            size_t end = i + 1;
            while (end < _uploads.size() && _uploads[end] == _uploads[end - 1] + 1)
                ++end;
            copied = Upload(resources, *commands, _uploads[i], static_cast<uint32_t>(end - i));
            i = end;
        }
        commands->BufferBarrier(_buffer, rhi::BufferState::CopyDst, rhi::BufferState::ShaderRead);
        if (copied)
            _lastUploads = static_cast<uint32_t>(_uploads.size());
        return copied;
    }

    void GpuScene::Update(RenderResources& resources, const std::vector<SceneDraw>& draws, const std::vector<uint32_t>* changed,
        bool meshlets, const std::vector<uint32_t>* emptied)
    {
        _lastUploads = 0;
        _lastVisited = 0;
        _binned = false;
        _uploads.clear();
        _nextMoved.clear();
        _meshletBins.clear();
        _meshletBlocks = 0;
        _meshletTriangles = 0;
        const uint32_t count = static_cast<uint32_t>(draws.size());
        const uint32_t kept = (std::min)(count, static_cast<uint32_t>(_mirror.size()));
        const bool shorter = _mirror.size() > kept;
        for (size_t i = kept; i < _mirror.size(); ++i)
        {
            if (_mirror[i].Mesh == 0)
                continue;
            if (_tracksCasters && i < _casts.size() && _casts[i] != 0)
                NoteCaster(_mirror[i], false);
            --_live;
            if (_hasBins)
                _bins.Remove(_mirror[i]);
        }
        _mirror.resize(kept);
        _mirror.resize(count, GpuInstance{});
        if (_tracksCasters)
        {
            _casts.resize(kept);
            _casts.resize(count);
        }

        const bool all = !changed || _meshVersion != resources.MeshVersion || changed->size() >= kept
            || (_tracksCasters && (_compareCasters || _casterVersion != resources.CasterVersion));
        _meshVersion = resources.MeshVersion;
        _casterVersion = resources.CasterVersion;
        _compareCasters = false;
        const auto wasEmptied = [emptied](uint32_t slot) { return emptied && !emptied->empty() && std::binary_search(emptied->begin(), emptied->end(), slot); };
        _visits.clear();
        if (!all)
        {
            _visits.insert(_visits.end(), changed->begin(), changed->end());
            _visits.insert(_visits.end(), _moved.begin(), _moved.end());
            std::sort(_visits.begin(), _visits.end());
            _visits.erase(std::unique(_visits.begin(), _visits.end()), _visits.end());
            _visits.erase(std::lower_bound(_visits.begin(), _visits.end(), kept), _visits.end());
            for (uint32_t slot : _visits)
                Visit(resources, draws, slot, false, wasEmptied(slot));
        }
        for (uint32_t slot = all ? 0 : kept; slot < count; ++slot)
            Visit(resources, draws, slot, slot >= kept, wasEmptied(slot));
        _lastVisited = all ? count : static_cast<uint32_t>(_visits.size()) + count - kept;
        _moved.swap(_nextMoved);

        meshlets = meshlets && resources.MeshletMinTriangles != UINT64_MAX;
        if (meshlets && _live < resources.CullThreshold && (_lastVisited != 0 || shorter))
            _heavyTriangles = CountMeshletTriangles(resources);
        const bool bins = _live > 0 && (_live >= resources.CullThreshold || (meshlets && _heavyTriangles >= resources.MeshletMinTriangles));
        if (bins != _hasBins)
        {
            SetBinning(bins);
            std::sort(_uploads.begin(), _uploads.end());
            _uploads.erase(std::unique(_uploads.begin(), _uploads.end()), _uploads.end());
        }
        if (!UploadInstances(resources))
        {
            Forget();
            return;
        }
        if (!bins)
            return;
        _slotsChanged = _bins.Regroup(_mirror) || _slotsChanged;
        _binned = UploadBins(resources);
        if (_binned && meshlets)
            PlanMeshlets(resources);
    }

}
