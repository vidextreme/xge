// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Culling of a GpuScene's instances on the GPU: cull.test, cull.count and cull.compact turn its bins into one indirect
// draw each, whose instances (in list order) are the visible ones. This file has what the CPU does for that: the
// constants, the buffer sizes and the buffers themselves, one pair per culled draw list and camera.
#pragma once
#include <cstdint>
#include <vector>
#include "rhi/xgRHI.h"
#include "xgShaderTypes.h"

namespace xg::rg {

    class GpuScene;

    // The six clip planes of viewProjection (row vectors, depth 0..1): a point is inside when dot(plane, point) >= 0.
    void BuildCullPlanes(const float* viewProjection, float planes[6][4]);
    // What cull.test decides for world bounds: true when they lie behind one plane by more than the rounding allowance.
    bool OutsidePlanes(const float planes[6][4], const float* boundsMin, const float* boundsMax);

    // The bytes of the work buffer (cull.common.hlsli) for a number of slots; the visible instance list comes first.
    uint64_t CullWorkBytes(uint32_t slots);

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

        explicit CullBufferStore(rhi::Device& device) : _device(device) {}
        ~CullBufferStore();
        CullBufferStore(const CullBufferStore&) = delete;
        CullBufferStore& operator=(const CullBufferStore&) = delete;

        // The buffers of key, grown to hold at least the bytes asked for (Created: new ones, in no state yet). False when
        // they can't be created.
        bool Acquire(uint64_t key, uint64_t workBytes, uint64_t argumentBytes, Buffers& buffers);
        // Frees the buffers unused for KeepFrames frames.
        void EndFrame();
        uint32_t Count() const { return static_cast<uint32_t>(_entries.size()); }

        static constexpr uint64_t KeepFrames = 240;

    private:
        struct Entry
        {
            uint64_t Key = 0;
            uint64_t LastUsed = 0;
            Buffers Value;
        };

        void Destroy(Entry& entry);

        rhi::Device& _device;
        std::vector<Entry> _entries;
        uint64_t _frame = 1;
    };

}
