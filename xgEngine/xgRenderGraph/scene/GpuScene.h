// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// A draw list's instances in one GPU buffer (GpuInstance per draw, in draw order; an empty draw keeps its place). Each
// frame the draws that may have changed are compared with a CPU mirror of the buffer and only the instances that did are
// copied up (contiguous runs share one copy), so a static frame uploads nothing. Every render world and every view's material draws own one; instanced scene draws
// read World through the buffer's bindless index (XGBuffers[], draw.common.hlsli). Lists long enough for GPU culling
// (RenderResources::CullThreshold), or with enough triangles to draw by meshlet, also get bins, one per mesh and material, which become one indirect draw each
// (scene/GpuCulling.h). Between frames the buffers stay in BufferState::ShaderRead.
#pragma once
#include <map>
#include <string>
#include <unordered_map>
#include <vector>
#include "xgRenderer.h"
#include "rhi/xgRHI.h"
#include "scene/GpuCulling.h"

namespace xg {
    struct RenderMesh;
    class RenderResources;
}

namespace xg::rg {

    // GpuInstance::Flags holds the draw's SceneDrawFlags, its layer from bit 24 on, and this bit when its mesh has no bounds (never culled).
    inline constexpr uint32_t InstanceNoBounds = 1u << 31;
    inline constexpr uint32_t InstanceLayerShift = 24;
    inline constexpr uint32_t InstanceLayerMask = 31u << InstanceLayerShift;

    inline uint32_t InstanceFlagsOf(const SceneDraw& draw)
    {
        return (static_cast<uint32_t>(draw.Flags) & ~(InstanceNoBounds | InstanceLayerMask)) | (draw.Layer & 31u) << InstanceLayerShift;
    }

    // What a view leaves out of a list: the draws hidden in the editor, and those on some layers (one bit each).
    struct DrawFilter
    {
        bool Hidden = false;
        uint32_t Layers = 0;

        // flags: GpuInstance::Flags.
        bool Skips(uint32_t flags) const
        {
            return (Hidden && (flags & static_cast<uint32_t>(SceneDrawFlags::EditorHidden)) != 0) || (Layers >> ((flags & InstanceLayerMask) >> InstanceLayerShift) & 1u) != 0;
        }
    };

    // One instance: world rows as in DrawConstants.WorldRows (translation in .w), last frame's world rows, world-space bounds, mesh, material,
    // flags and its bin (meaningless for an empty draw, or without bins).
    struct GpuInstance
    {
        float World[12];
        float PrevWorld[12];
        float BoundsMin[4];
        float BoundsMax[4];
        uint32_t Mesh;
        uint32_t Material;
        uint32_t Flags;
        uint32_t Bin;
    };
    static_assert(sizeof(GpuInstance) == 144, "GpuInstance is read by shaders");

    // The instances of one mesh and material: the slots [First, First + Count), Hidden of them editor-hidden. Free when
    // Count is 0.
    struct InstanceBin
    {
        uint32_t Mesh = 0;
        uint32_t Material = 0;
        uint32_t First = 0;
        uint32_t Count = 0;
        uint32_t Hidden = 0;
    };

    // A bin as cull.compact reads it.
    struct GpuBin
    {
        uint32_t First;
        uint32_t Count;
        uint32_t IndexCount;
        uint32_t Reserved;
    };
    static_assert(sizeof(GpuBin) == 16, "GpuBin is read by shaders");

    // Groups instances into bins. A bin keeps its id while it has instances, so a new mesh doesn't change the others.
    class InstanceBins
    {
    public:
        // Add sets the instance's Bin; Remove takes one out as it was added. Instances with Mesh 0 don't belong in bins.
        void Add(GpuInstance& instance);
        void Remove(const GpuInstance& instance);
        // An instance that stays in its bin changed flags.
        void ChangeFlags(uint32_t bin, uint32_t before, uint32_t after);
        // Frees the empty bins and lists the slots again when instances joined or left a bin since the last call. Returns
        // whether it did.
        bool Regroup(const std::vector<GpuInstance>& instances);
        void Clear();

        // By id, free ones included.
        const std::vector<InstanceBin>& Bins() const { return _bins; }
        // Instance indices grouped by bin, in list order inside a bin.
        const std::vector<uint32_t>& Slots() const { return _slots; }

    private:
        std::vector<InstanceBin> _bins;
        std::vector<uint32_t> _free;
        std::vector<uint32_t> _slots;
        std::vector<uint32_t> _next;
        std::unordered_map<uint64_t, uint32_t> _ids;
        bool _changed = false;
    };

    // A shadow caster that appeared, vanished or changed, with the bounds it had before or has now. OnlyHides: nothing but its
    // being hidden in the editor changed.
    struct CasterChange
    {
        float Min[3];
        float Max[3];
        bool Unbounded;
        bool Hidden;
        bool OnlyHides;
    };

    class GpuScene
    {
    public:
        static constexpr size_t MaxCasterChanges = 65536;

        // Whether the next Updates note which shadow casters change (CasterChanges, until ForgetCasterChanges). AllCastersChanged:
        // too many to list, or the noting has just begun.
        void TrackCasters(bool on);
        const std::vector<CasterChange>& CasterChanges() const { return _casterChanges; }
        bool AllCastersChanged() const { return _allCastersChanged; }
        void ForgetCasterChanges();

        // Brings the instances up to date with draws, uploads the changed ones and grows the buffer when needed. changed:
        // the slots that may differ from the last call (any order, duplicates allowed), besides added or dropped ones at the
        // end; null compares every draw. meshlets: bins whose mesh has meshlets may be drawn by meshlet (MeshletBins). emptied: slots (sorted)
        // whose draw went away since the last call, so what is there now didn't move from where that one was.
        void Update(RenderResources& resources, const std::vector<SceneDraw>& draws, const std::vector<uint32_t>* changed = nullptr,
            bool meshlets = false, const std::vector<uint32_t>* emptied = nullptr);
        // Destroys the buffer (deferred) and forgets the instances.
        void Release(RenderResources& resources);

        // One per draw, empty ones included, and those that aren't empty.
        uint32_t Instances() const { return static_cast<uint32_t>(_mirror.size()); }
        uint32_t Live() const { return _live; }
        const std::vector<GpuInstance>& Mirror() const { return _mirror; }
        const InstanceBins& InstanceGroups() const { return _bins; }
        // How many draws the last Update looked at.
        uint32_t LastVisited() const { return _lastVisited; }
        uint32_t LastUploads() const { return _lastUploads; }
        // The slots whose draw isn't where it was at the Update before the last one (PrevWorld differs from World).
        const std::vector<uint32_t>& Moved() const { return _moved; }
        rhi::BufferHandle Buffer() const { return _buffer; }
        // The buffer's bindless index, InvalidBindless until the first Update with draws.
        uint32_t BufferIndex() const { return _bufferIndex; }

        // The bins of this frame's instances, on the GPU too: Binned is false for lists under the threshold, without GPU
        // culling, or when an upload failed.
        bool Binned() const { return _binned; }
        const std::vector<InstanceBin>& Bins() const { return _bins.Bins(); }
        uint32_t SlotBufferIndex() const { return _slotTable.Index; }
        uint32_t BinBufferIndex() const { return _binTable.Index; }

        // The bins that can be drawn by meshlet this frame (empty: none, or too few triangles for it), the place of a bin among
        // them (NoMeshlets: not one), their blocks of clusters and the triangles of all their instances.
        static constexpr uint32_t NoMeshlets = 0xFFFFFFFFu;
        const std::vector<GpuMeshletBin>& MeshletBins() const { return _meshletBins; }
        uint32_t MeshletBinOf(uint32_t bin) const { return bin < _meshletPlaces.size() ? _meshletPlaces[bin] : NoMeshlets; }
        uint32_t MeshletBlocks() const { return _meshletBlocks; }
        uint64_t MeshletTriangles() const { return _meshletTriangles; }
        uint32_t MeshletBufferIndex() const { return _meshletTable.Index; }

        // Fills instance from draw (pure; the previous world comes from previous, the slot's instance last frame).
        static void BuildInstance(const SceneDraw& draw, const RenderMesh* mesh, const GpuInstance* previous, GpuInstance& instance);

    private:
        // A small table uploaded whole when it changes.
        struct Table
        {
            rhi::BufferHandle Buffer;
            uint32_t Index = rhi::InvalidBindless;
            uint64_t Capacity = 0;
        };

        // Compares one slot with its draw and remembers it when it needs an upload.
        void Visit(const RenderResources& resources, const std::vector<SceneDraw>& draws, uint32_t slot, bool added, bool emptied);
        void SetBinning(bool on);
        void NoteCaster(const GpuInstance& instance, bool onlyHides);
        void CompareCaster(const RenderResources& resources, uint32_t slot, const GpuInstance& before, const GpuInstance& next);
        // Forgets the instances, so that the next Update uploads them all.
        void Forget();
        bool Reserve(RenderResources& resources, uint32_t count, bool& created);
        bool UploadInstances(RenderResources& resources);
        bool Upload(RenderResources& resources, rhi::CommandList& commands, uint32_t first, uint32_t count);
        static bool UploadTable(RenderResources& resources, Table& table, const void* data, uint64_t size, const char* name);
        bool UploadBins(RenderResources& resources);
        // The triangles of the instances whose mesh has meshlets.
        uint64_t CountMeshletTriangles(const RenderResources& resources) const;
        void PlanMeshlets(RenderResources& resources);

        std::vector<GpuInstance> _mirror;
        std::vector<uint32_t> _visits;
        // Slots to upload, ascending, and those whose previous world still has to catch up with their world.
        std::vector<uint32_t> _uploads;
        std::vector<uint32_t> _moved;
        std::vector<uint32_t> _nextMoved;
        uint64_t _meshVersion = 0;
        uint64_t _casterVersion = 0;
        // Per slot what it casts: its mesh's buffers and shadow pipeline, 0 for nothing.
        std::vector<uint64_t> _casts;
        std::vector<CasterChange> _casterChanges;
        bool _tracksCasters = false;
        bool _allCastersChanged = false;
        bool _compareCasters = false;
        uint32_t _live = 0;
        uint32_t _lastVisited = 0;
        rhi::BufferHandle _buffer;
        uint32_t _bufferIndex = rhi::InvalidBindless;
        uint32_t _capacity = 0;
        uint32_t _lastUploads = 0;
        InstanceBins _bins;
        std::vector<GpuBin> _binMirror;
        std::vector<GpuBin> _binNext;
        Table _slotTable;
        Table _binTable;
        Table _meshletTable;
        std::vector<GpuMeshletBin> _meshletBins;
        std::vector<GpuMeshletBin> _meshletMirror;
        std::vector<uint32_t> _meshletPlaces;
        uint32_t _meshletBlocks = 0;
        uint64_t _meshletTriangles = 0;
        uint64_t _heavyTriangles = 0;
        bool _slotsChanged = false;
        bool _hasBins = false;
        bool _binned = false;
    };

}
