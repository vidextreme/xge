// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// A draw list's instances in one GPU buffer (GpuInstance per draw, in draw order). Each frame the draws are compared
// with a CPU mirror of the buffer and only the instances that changed are copied up (contiguous runs share one copy),
// so a static frame uploads nothing. Every render world and every view's material draws own one; instanced scene draws
// read World through the buffer's bindless index (XGBuffers[], surface.common.hlsli), and it is the input of later GPU
// culling and indirect draws. Between frames the buffer stays in BufferState::ShaderRead.
#pragma once
#include <map>
#include <string>
#include <vector>
#include "xgRenderer.h"
#include "rhi/xgRHI.h"

namespace xg {
    struct RenderMesh;
    class RenderResources;
}

namespace xg::rg {

    // One instance: world rows as in DrawConstants.WorldRows (translation in .w), last frame's world rows, world-space bounds, mesh, material.
    struct GpuInstance
    {
        float World[12];
        float PrevWorld[12];
        float BoundsMin[4];
        float BoundsMax[4];
        uint32_t Mesh;
        uint32_t Material;
        uint32_t Flags;
        uint32_t Reserved;
    };
    static_assert(sizeof(GpuInstance) == 144, "GpuInstance is read by shaders");

    class GpuScene
    {
    public:
        // Builds the instances of draws, uploads the changed ones and grows the buffer when needed.
        void Update(RenderResources& resources, const std::vector<SceneDraw>& draws);
        // Destroys the buffer (deferred) and forgets the instances.
        void Release(RenderResources& resources);

        uint32_t Instances() const { return static_cast<uint32_t>(_mirror.size()); }
        uint32_t LastUploads() const { return _lastUploads; }
        rhi::BufferHandle Buffer() const { return _buffer; }
        // The buffer's bindless index, InvalidBindless until the first Update with draws.
        uint32_t BufferIndex() const { return _bufferIndex; }

        // Fills instance from draw (pure; the previous world comes from previous when it is the same slot).
        static void BuildInstance(const SceneDraw& draw, const RenderMesh* mesh, const GpuInstance* previous, GpuInstance& instance);

    private:
        bool Upload(RenderResources& resources, rhi::CommandList& commands, uint32_t first, uint32_t count);

        std::vector<GpuInstance> _mirror;
        std::vector<GpuInstance> _next;
        rhi::BufferHandle _buffer;
        uint32_t _bufferIndex = rhi::InvalidBindless;
        uint32_t _capacity = 0;
        uint32_t _lastUploads = 0;
    };

}
