// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Culling of a GpuScene's instances on the GPU: cull.test (or cull.occlusion), cull.count and cull.compact turn its bins into one indirect
// draw each, whose instances (in list order) are the visible ones. This file has what the CPU does for that: the
// constants, the buffer sizes and the buffers themselves, one pair per culled draw list and camera.
//
// With occlusion culling a list is culled twice a frame: what was visible last frame is drawn first, its depth is reduced
// to a pyramid of farthest depths (cull.pyramid), and the instances in view that aren't behind that are drawn after it.
//
// The bins of a scene list whose meshes have meshlets can also be drawn by meshlet (meshlet.common.hlsli): the same two steps,
// cluster by cluster, and one indirect draw per bin from an index list that holds the triangles of its visible meshlets.
#pragma once
#include <cstdint>
#include <map>
#include <string>
#include <vector>
#include "xgRenderer.h"
#include "rhi/xgRHI.h"
#include "xgShaderTypes.h"

namespace xg::rg {

    class GpuScene;

    // A bin drawn by meshlet, as the meshlet steps read it. Its clusters (Count * MeshletCount, one per meshlet of every slot)
    // start at block FirstBlock; Bin is its place among the list's bins. Meshlets is the bindless index of RenderMesh::Meshlets.
    struct GpuMeshletBin
    {
        uint32_t FirstBlock;
        uint32_t FirstSlot;
        uint32_t SlotCount;
        uint32_t MeshletCount;
        uint32_t Bin;
        uint32_t Meshlets;
        uint32_t VertexOffset;
        uint32_t TriangleOffset;
    };
    static_assert(sizeof(GpuMeshletBin) == 32, "GpuMeshletBin is read by shaders");

    inline constexpr uint32_t MeshletBlock = 64;
    // What the steps count, in triangles, at the end of the meshlet arguments.
    struct MeshletCounts
    {
        uint32_t InView;
        // In the bins drawn by meshlet: those in view, and those drawn in this step.
        uint32_t Taken;
        uint32_t Drawn;
    };

    // Whether viewProjection is a curved light shadow tile's matrix (shadow.common.hlsli, BuildCurvedShadow).
    bool IsCurvedShadow(const float* viewProjection);
    // The six clip planes of viewProjection (row vectors, depth 0..1): a point is inside when dot(plane, point) >= 0. A curved
    // tile's are the box around its half sphere.
    void BuildCullPlanes(const float* viewProjection, float planes[6][4]);
    // What cull.test decides for world bounds: true when they lie behind one plane by more than the rounding allowance.
    bool OutsidePlanes(const float planes[6][4], const float* boundsMin, const float* boundsMax);

    // The bytes of the work buffer (cull.common.hlsli) for a number of slots; the visible instance list comes first.
    uint64_t CullWorkBytes(uint32_t slots);

    // The bytes of the arguments buffer for a number of bins: one DrawIndexedArguments each, then the list's hidden slots.
    inline uint64_t CullArgumentBytes(uint32_t bins)
    {
        return static_cast<uint64_t>(bins) * sizeof(rhi::DrawIndexedArguments) + sizeof(uint32_t);
    }

    // The depth pyramid of a view as a float buffer: level 0 is half the view's size (rounded up), each next one half of
    // that, down to one texel. Offsets are in bytes.
    struct PyramidLevel
    {
        uint32_t Width = 0;
        uint32_t Height = 0;
        uint32_t Offset = 0;
    };
    std::vector<PyramidLevel> PyramidLevels(uint32_t width, uint32_t height);
    uint64_t PyramidBytes(const std::vector<PyramidLevel>& levels);
    // Fills what the constants say about the view and its pyramid.
    void SetPyramid(shaders::OcclusionConstants& constants, const float* viewProjection, uint32_t width, uint32_t height,
        const std::vector<PyramidLevel>& levels);
    // What cull.occlusion decides for world bounds against a pyramid: true when nothing in them can pass the depth test.
    bool BehindPyramid(const shaders::OcclusionConstants& constants, const float* pyramid, const float* boundsMin, const float* boundsMax);

    // A mesh's meshlets as the shaders read them: the MeshletDesc records, then their vertices (uints), then their triangles
    // (three bytes in a uint), at the byte offsets given. False when they don't describe exactly the triangles of the mesh.
    bool PackMeshlets(const MeshDesc& mesh, const MeshletsDesc& meshlets, std::vector<uint8_t>& data, uint32_t& vertexOffset, uint32_t& triangleOffset);

    // The bytes of the meshlet work buffer for blocks of clusters and bins, and of the arguments: two DrawIndexedArguments per
    // bin (by meshlet, then as whole meshes), then the MeshletCounts.
    uint64_t MeshletWorkBytes(uint32_t blocks, uint32_t bins);
    inline uint64_t MeshletCountsOffset(uint32_t bins) { return static_cast<uint64_t>(bins) * 2 * sizeof(rhi::DrawIndexedArguments); }
    inline uint64_t MeshletArgumentBytes(uint32_t bins) { return MeshletCountsOffset(bins) + sizeof(MeshletCounts); }

    // The compute groups of the three steps for constants (all have 64 threads).
    struct CullGroups
    {
        uint32_t Test = 0;
        uint32_t Count = 0;
        uint32_t Compact = 0;
    };
    CullGroups CullGroupsOf(const shaders::CullConstants& constants);
    // The most groups one dispatch may have on every device; a list that needs more is culled on the CPU.
    inline constexpr uint32_t MaxDispatchGroups = 65535;

    // The buffers of one draw list and camera: written by compute, then read by draws. They keep their state between
    // frames: Work in ShaderRead, Arguments in Indirect (Undefined until used once).
    class CullBufferStore
    {
    public:
        struct Buffers
        {
            rhi::BufferHandle Work;
            rhi::BufferHandle Arguments;
            uint64_t WorkBytes = 0;
            uint64_t ArgumentBytes = 0;
            bool Created = false;
        };

        // Occlusion culling of one view, both in ShaderRead between frames: the depth pyramid, and one uint per instance
        // that is 1 when it was visible last frame. HistoryCreated: nothing is remembered yet.
        struct OcclusionBuffers
        {
            rhi::BufferHandle Pyramid;
            rhi::BufferHandle History;
            uint64_t PyramidBytes = 0;
            uint64_t HistoryBytes = 0;
            bool PyramidCreated = false;
            bool HistoryCreated = false;
        };

        // Drawing one view's scene by meshlet. Arguments ([1] of the late step) stay in Indirect between frames, Indices in Index,
        // the others in ShaderRead. History has one uint per cluster. Created: in no state yet.
        struct MeshletBuffer
        {
            rhi::BufferHandle Buffer;
            uint64_t Bytes = 0;
            bool Created = false;
        };
        struct MeshletBuffers
        {
            MeshletBuffer Work;
            MeshletBuffer History;
            MeshletBuffer Arguments[2];
            MeshletBuffer Indices;
        };

        explicit CullBufferStore(rhi::Device& device) : _device(device) {}
        ~CullBufferStore();
        CullBufferStore(const CullBufferStore&) = delete;
        CullBufferStore& operator=(const CullBufferStore&) = delete;

        // The buffers of key, grown to hold at least the bytes asked for (Created: new ones, in no state yet). False when
        // they can't be created.
        bool Acquire(uint64_t key, uint64_t workBytes, uint64_t argumentBytes, Buffers& buffers);
        bool AcquireOcclusion(uint64_t key, uint64_t pyramidBytes, uint64_t historyBytes, OcclusionBuffers& buffers);
        bool AcquireMeshlets(uint64_t key, uint32_t blocks, uint32_t bins, uint64_t indexBytes, MeshletBuffers& buffers);
        // Frees the buffers unused for KeepFrames frames.
        void EndFrame();
        uint32_t Count() const { return static_cast<uint32_t>(_entries.size() + _occlusion.size() + _meshlets.size()); }

        static constexpr uint64_t KeepFrames = 240;

    private:
        struct Entry
        {
            uint64_t Key = 0;
            uint64_t LastUsed = 0;
            Buffers Value;
        };

        struct OcclusionEntry
        {
            uint64_t Key = 0;
            uint64_t LastUsed = 0;
            OcclusionBuffers Value;
        };

        struct MeshletEntry
        {
            uint64_t Key = 0;
            uint64_t LastUsed = 0;
            MeshletBuffers Value;
        };

        void Destroy(Entry& entry);
        void Destroy(MeshletEntry& entry);
        void Destroy(OcclusionEntry& entry);
        template <typename T>
        void Expire(std::vector<T>& entries);

        rhi::Device& _device;
        std::vector<Entry> _entries;
        std::vector<OcclusionEntry> _occlusion;
        std::vector<MeshletEntry> _meshlets;
        uint64_t _frame = 1;
    };

}
