// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Readback resources: GPU -> CPU copies that never wait. Request adds a copy pass that writes a region of a graph
// texture (RequestBuffer: a range of a graph buffer) into a readback buffer, one per key and frame in flight, so a request never touches a buffer the GPU may
// still be writing. Harvest runs after Device::EndFrame (which waits for the oldest frame context): every copy whose
// frame the GPU finished is unpacked into tightly packed texels, the key's Latest result. Results arrive
// FramesInFlight frames after their request.
#pragma once
#include "graph/RenderGraph.h"
#include "rhi/xgRHI.h"
#include <vector>

namespace xg::rg {

    class ReadbackStore
    {
    public:
        struct Result
        {
            // The FrameIndex of the frame the copy was recorded in.
            uint64_t Frame = 0;
            uint32_t Width = 0;
            uint32_t Height = 0;
            int32_t X = 0;
            int32_t Y = 0;
            rhi::Format Format = rhi::Format::Unknown;
            // Width * Height texels of TexelBytes(Format), rows tightly packed. For a buffer: its bytes (Format Unknown,
            // Width = the byte count, Height = 1, X = Y = 0).
            std::vector<uint8_t> Data;
        };

        explicit ReadbackStore(rhi::Device& device) : _device(device) {}
        ~ReadbackStore();
        ReadbackStore(const ReadbackStore&) = delete;
        ReadbackStore& operator=(const ReadbackStore&) = delete;

        // Copies width x height texels at (x, y) of texture (its latest version, format given) into this frame's
        // buffer for key, through a copy pass named name. The region is clipped to textureWidth x textureHeight. False
        // for an empty region, a format without TexelBytes or a buffer that can't be created.
        bool Request(RenderGraph& graph, uint64_t key, TextureRef texture, rhi::Format format, uint32_t textureWidth, uint32_t textureHeight,
            int32_t x, int32_t y, uint32_t width, uint32_t height, const char* name);
        // Copies size bytes at offset of buffer (its latest version, created with CopySrc) the same way. A key is for either
        // textures or buffers. False for size 0 or a buffer that can't be created.
        bool RequestBuffer(RenderGraph& graph, uint64_t key, BufferRef buffer, uint64_t offset, uint32_t size, const char* name);
        // Unpacks the copies the GPU finished (call after Device::EndFrame) and frees keys unused for KeepFrames frames.
        void Harvest();
        void Clear();

        // The newest finished copy of key, or null.
        const Result* Latest(uint64_t key) const;
        // Whether key has a copy in flight.
        bool Pending(uint64_t key) const;

        uint32_t Count() const { return static_cast<uint32_t>(_entries.size()); }
        uint64_t Bytes() const;

        static constexpr uint64_t KeepFrames = 240;

    private:
        struct Slot
        {
            rhi::BufferHandle Buffer;
            uint64_t Capacity = 0;
            bool Pending = false;
            uint64_t Frame = 0;
            uint32_t Width = 0;
            uint32_t Height = 0;
            int32_t X = 0;
            int32_t Y = 0;
            uint32_t Pitch = 0;
            uint32_t RowBytes = 0;
            rhi::Format Format = rhi::Format::Unknown;
        };

        struct Entry
        {
            uint64_t Key = 0;
            Slot Slots[rhi::FramesInFlight];
            uint64_t LastUsed = 0;
            bool HasResult = false;
            Result Latest;
        };

        Entry* Find(uint64_t key);
        const Entry* Find(uint64_t key) const;
        // This frame's slot of key with room for bytes (its last copy unpacked), or null.
        Slot* Acquire(uint64_t key, uint64_t bytes);
        void Unpack(Entry& entry, Slot& slot);

        rhi::Device& _device;
        std::vector<Entry> _entries;
    };

}
