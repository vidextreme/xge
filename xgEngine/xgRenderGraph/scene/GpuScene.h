// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The scene's instances in one GPU buffer (GpuInstance per scene draw, in draw order). Each frame the scene draws are
// compared with a CPU mirror of the buffer and only the instances that changed are copied up (contiguous runs share one
// copy), so a static frame uploads nothing. Nothing reads the buffer on the GPU yet: it is the input of later GPU
// culling and indirect draws.
#pragma once
#include "features/RenderResources.h"
#include <vector>

namespace xg::rg {

    // One instance: world rows as in SceneLitConstants.WorldRows (translation in .w), last frame's world rows, world-space bounds, mesh, material.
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

        uint32_t Instances() const { return static_cast<uint32_t>(_mirror.size()); }
        uint32_t LastUploads() const { return _lastUploads; }
        rhi::BufferHandle Buffer() const { return _buffer; }

        // Fills instance from draw (pure; the previous world comes from previous when it is the same slot).
        static void BuildInstance(const SceneDraw& draw, const RenderMesh* mesh, const GpuInstance* previous, GpuInstance& instance);

    private:
        bool Upload(RenderResources& resources, uint32_t first, uint32_t count);

        std::vector<GpuInstance> _mirror;
        std::vector<GpuInstance> _next;
        rhi::BufferHandle _buffer;
        uint32_t _capacity = 0;
        uint32_t _lastUploads = 0;
    };

}
