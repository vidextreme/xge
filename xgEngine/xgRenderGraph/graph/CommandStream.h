// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// A command list that stores what's recorded and replays it into another list later, on any thread. GraphExecutor
// encodes main-thread passes (Pass::MainThread) into one, so the chunks they're in can record on job workers.
// WriteTimestamp isn't stored (it returns UINT32_MAX); SetConstants and SetPassConstants succeed here and the replay
// ignores what they return.
#pragma once
#include "rhi/xgRHI.h"
#include <cstdint>
#include <vector>

namespace xg::rg {

    class CommandStream final : public rhi::CommandList
    {
    public:
        void Clear();
        bool Empty() const { return _count == 0; }
        uint32_t CommandCount() const { return _count; }
        size_t ByteCount() const { return _data.size(); }
        // Records everything stored, in order, into commands.
        void Replay(rhi::CommandList& commands) const;

        void BeginEvent(const char* name) override;
        void EndEvent() override;
        void TextureBarrier(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after, bool discard) override;
        void BufferBarrier(rhi::BufferHandle buffer, rhi::BufferState before, rhi::BufferState after) override;
        void BeginRenderPass(const rhi::RenderPassDesc& desc) override;
        void EndRenderPass() override;
        void SetViewport(float x, float y, float width, float height) override;
        void SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height) override;
        void ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth) override;
        void BindPipeline(rhi::PipelineHandle pipeline) override;
        void PushConstants(const void* data, uint32_t size, uint32_t offset) override;
        bool SetConstants(const void* data, uint32_t size) override;
        bool SetPassConstants(const void* data, uint32_t size) override;
        void BindVertexBuffer(rhi::BufferHandle buffer, uint64_t offset) override;
        void BindIndexBuffer(rhi::BufferHandle buffer, uint64_t offset, IndexFormat format) override;
        void Draw(uint32_t vertexCount, uint32_t firstVertex) override;
        void DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset, uint32_t instanceCount) override;
        void CopyBuffer(rhi::BufferHandle source, uint64_t sourceOffset, rhi::BufferHandle destination, uint64_t destinationOffset, uint64_t size) override;
        void CopyBufferToTexture(rhi::BufferHandle source, uint64_t sourceOffset, rhi::TextureHandle destination, uint32_t mip,
            int32_t x, int32_t y, uint32_t width, uint32_t height) override;
        void CopyTextureToBuffer(rhi::TextureHandle source, rhi::BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height) override;
        void Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ) override;
        void AliasTexture(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after) override;
        uint32_t WriteTimestamp() override { return UINT32_MAX; }
        void CopyTextureRegionToBuffer(rhi::TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
            rhi::BufferHandle destination, uint64_t offset, uint32_t rowPitch) override;
        void DrawIndexedIndirect(rhi::BufferHandle arguments, uint64_t offset) override;

    private:
        enum class Op : uint8_t
        {
            BeginEvent = 0,
            EndEvent,
            TextureBarrier,
            BufferBarrier,
            BeginRenderPass,
            EndRenderPass,
            SetViewport,
            SetScissor,
            BindPipeline,
            PushConstants,
            SetConstants,
            SetPassConstants,
            BindVertexBuffer,
            BindIndexBuffer,
            Draw,
            DrawIndexed,
            CopyBuffer,
            CopyBufferToTexture,
            CopyTextureToBuffer,
            Dispatch,
            AliasTexture,
            CopyTextureRegionToBuffer,
            DrawIndexedIndirect,
            ClearDepth,
        };

        template <typename... Args>
        void Put(Op op, const Args&... args);
        void PutBytes(const void* data, uint32_t size);

        std::vector<uint8_t> _data;
        uint32_t _count = 0;
    };

}
