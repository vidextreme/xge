// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The nearest and farthest depths per block of a shadow map's texels, for soft shadows (shadow.blocks.hlsl,
// softshadow.common.hlsli): levels of blocks 4, 8, 16, 32 and 64 texels wide, one after the other in a buffer.
#pragma once
#include <atomic>
#include <cstdint>
#include "rhi/xgRHI.h"

namespace xg::rg {

    inline constexpr uint32_t ShadowBlockLevels = 5;
    // The width of a level's blocks as a power of two.
    constexpr uint32_t ShadowBlockShift(uint32_t level) { return level + 2; }

    // Where a level starts; ShadowBlockLevels gives the size of all.
    constexpr uint64_t ShadowBlockOffset(uint32_t width, uint32_t height, uint32_t level)
    {
        const uint64_t blocks = static_cast<uint64_t>(width >> 2) * (height >> 2) * 4;
        return (blocks - (blocks >> (2 * level))) / 3 * 8;
    }

    // The buffer of one shadow map. It is in ShaderRead between frames.
    struct ShadowBlocks
    {
        rhi::BufferHandle Buffer;
        uint64_t Bytes = 0;
        // Holds the blocks of all the shadow map holds. The pass that makes them sets Recorded (on any thread).
        bool Ready = false;
        bool Planned = false;
        std::atomic<bool> Recorded = false;
        bool Used = false;
        bool Failed = false;
        uint64_t Unused = 0;

        static constexpr uint64_t KeepFrames = 240;

        // For this frame (created: a new buffer, in no state yet). False when it can't be created, which is tried once per size.
        bool Acquire(rhi::Device& device, uint32_t width, uint32_t height, bool& created)
        {
            created = false;
            Used = true;
            Unused = 0;
            const bool recorded = Recorded.exchange(false);
            if (Planned && !recorded)
                Ready = false;
            Planned = false;
            const uint64_t bytes = ShadowBlockOffset(width, height, ShadowBlockLevels);
            if (bytes != Bytes)
            {
                Release(device);
                Bytes = bytes;
                Buffer = device.CreateBuffer({ bytes, rhi::BufferUsage::StorageWrite | rhi::BufferUsage::CopySrc, rhi::MemoryKind::Device, "Shadow Blocks" });
                Failed = !Buffer;
                created = true;
            }
            return !Failed;
        }

        void Release(rhi::Device& device)
        {
            if (Buffer)
                device.DestroyBuffer(Buffer);
            Buffer = {};
            Bytes = 0;
            Ready = false;
            Failed = false;
        }

        void EndFrame(rhi::Device& device)
        {
            if (!Used)
            {
                Ready = false;
                if (Bytes != 0 && ++Unused > KeepFrames)
                    Release(device);
            }
            Used = false;
        }
    };

}
