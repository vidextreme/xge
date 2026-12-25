// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "graph/CommandStream.h"
#include <cstring>
#include <type_traits>

namespace xg::rg {

    namespace
    {
        class Reader
        {
        public:
            Reader(const uint8_t* data, size_t size) : _data(data), _end(data + size) {}

            bool More() const { return _data < _end; }

            template <typename T>
            T Get()
            {
                static_assert(std::is_trivially_copyable_v<T>, "streamed values are copied as bytes");
                T value;
                std::memcpy(&value, _data, sizeof(T));
                _data += sizeof(T);
                return value;
            }

            const uint8_t* Bytes(uint32_t size)
            {
                const uint8_t* bytes = _data;
                _data += size;
                return bytes;
            }

        private:
            const uint8_t* _data;
            const uint8_t* _end;
        };
    }

    template <typename... Args>
    void CommandStream::Put(Op op, const Args&... args)
    {
        static_assert((std::is_trivially_copyable_v<Args> && ...), "streamed values are copied as bytes");
        const size_t size = (sizeof(Op) + ... + sizeof(Args));
        size_t at = _data.size();
        _data.resize(at + size);
        std::memcpy(_data.data() + at, &op, sizeof(Op));
        at += sizeof(Op);
        ((std::memcpy(_data.data() + at, &args, sizeof(Args)), at += sizeof(Args)), ...);
        ++_count;
    }

    void CommandStream::PutBytes(const void* data, uint32_t size)
    {
        const size_t at = _data.size();
        _data.resize(at + size);
        if (size)
            std::memcpy(_data.data() + at, data, size);
    }

    void CommandStream::Clear()
    {
        _data.clear();
        _count = 0;
    }

    void CommandStream::BeginEvent(const char* name)
    {
        const uint32_t length = name ? static_cast<uint32_t>(std::strlen(name)) : 0u;
        Put(Op::BeginEvent, length);
        PutBytes(name, length);
    }

    void CommandStream::EndEvent() { Put(Op::EndEvent); }

    void CommandStream::TextureBarrier(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after, bool discard)
    {
        Put(Op::TextureBarrier, texture, before, after, discard);
    }

    void CommandStream::BufferBarrier(rhi::BufferHandle buffer, rhi::BufferState before, rhi::BufferState after)
    {
        Put(Op::BufferBarrier, buffer, before, after);
    }

    void CommandStream::BeginRenderPass(const rhi::RenderPassDesc& desc) { Put(Op::BeginRenderPass, desc); }
    void CommandStream::EndRenderPass() { Put(Op::EndRenderPass); }
    void CommandStream::SetViewport(float x, float y, float width, float height) { Put(Op::SetViewport, x, y, width, height); }
    void CommandStream::SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height) { Put(Op::SetScissor, x, y, width, height); }
    void CommandStream::ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth) { Put(Op::ClearDepth, x, y, width, height, depth); }
    void CommandStream::BindPipeline(rhi::PipelineHandle pipeline) { Put(Op::BindPipeline, pipeline); }

    void CommandStream::PushConstants(const void* data, uint32_t size, uint32_t offset)
    {
        Put(Op::PushConstants, size, offset);
        PutBytes(data, size);
    }

    bool CommandStream::SetConstants(const void* data, uint32_t size)
    {
        if (size > rhi::MaxConstantsBytes)
            return false;
        const uint32_t stored = data ? size : 0u;
        Put(Op::SetConstants, stored);
        PutBytes(data, stored);
        return true;
    }

    bool CommandStream::SetPassConstants(const void* data, uint32_t size)
    {
        if (size > rhi::MaxPassConstantsBytes)
            return false;
        const uint32_t stored = data ? size : 0u;
        Put(Op::SetPassConstants, stored);
        PutBytes(data, stored);
        return true;
    }

    void CommandStream::BindVertexBuffer(rhi::BufferHandle buffer, uint64_t offset) { Put(Op::BindVertexBuffer, buffer, offset); }
    void CommandStream::BindIndexBuffer(rhi::BufferHandle buffer, uint64_t offset, IndexFormat format) { Put(Op::BindIndexBuffer, buffer, offset, format); }
    void CommandStream::Draw(uint32_t vertexCount, uint32_t firstVertex) { Put(Op::Draw, vertexCount, firstVertex); }
    void CommandStream::DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset, uint32_t instanceCount) { Put(Op::DrawIndexed, indexCount, firstIndex, vertexOffset, instanceCount); }

    void CommandStream::DrawIndexedIndirect(rhi::BufferHandle arguments, uint64_t offset) { Put(Op::DrawIndexedIndirect, arguments, offset); }

    void CommandStream::CopyBuffer(rhi::BufferHandle source, uint64_t sourceOffset, rhi::BufferHandle destination, uint64_t destinationOffset, uint64_t size)
    {
        Put(Op::CopyBuffer, source, sourceOffset, destination, destinationOffset, size);
    }

    void CommandStream::CopyBufferToTexture(rhi::BufferHandle source, uint64_t sourceOffset, rhi::TextureHandle destination, uint32_t mip,
        int32_t x, int32_t y, uint32_t width, uint32_t height)
    {
        Put(Op::CopyBufferToTexture, source, sourceOffset, destination, mip, x, y, width, height);
    }

    void CommandStream::CopyTextureRegionToBuffer(rhi::TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
        rhi::BufferHandle destination, uint64_t offset, uint32_t rowPitch)
    {
        Put(Op::CopyTextureRegionToBuffer, source, x, y, width, height, destination, offset, rowPitch);
    }

    void CommandStream::CopyTextureToBuffer(rhi::TextureHandle source, rhi::BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height)
    {
        Put(Op::CopyTextureToBuffer, source, destination, destinationOffset, width, height);
    }

    void CommandStream::Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ) { Put(Op::Dispatch, groupsX, groupsY, groupsZ); }

    void CommandStream::AliasTexture(rhi::TextureHandle texture, rhi::TextureState before, rhi::TextureState after)
    {
        Put(Op::AliasTexture, texture, before, after);
    }

    void CommandStream::Replay(rhi::CommandList& commands) const
    {
        Reader in(_data.data(), _data.size());
        char name[256];
        while (in.More())
        {
            switch (in.Get<Op>())
            {
            case Op::BeginEvent:
            {
                const uint32_t length = in.Get<uint32_t>();
                const uint8_t* text = in.Bytes(length);
                const uint32_t kept = length < sizeof(name) - 1 ? length : static_cast<uint32_t>(sizeof(name) - 1);
                std::memcpy(name, text, kept);
                name[kept] = 0;
                commands.BeginEvent(name);
                break;
            }
            case Op::EndEvent:
                commands.EndEvent();
                break;
            case Op::TextureBarrier:
            {
                const auto texture = in.Get<rhi::TextureHandle>();
                const auto before = in.Get<rhi::TextureState>();
                const auto after = in.Get<rhi::TextureState>();
                commands.TextureBarrier(texture, before, after, in.Get<bool>());
                break;
            }
            case Op::BufferBarrier:
            {
                const auto buffer = in.Get<rhi::BufferHandle>();
                const auto before = in.Get<rhi::BufferState>();
                commands.BufferBarrier(buffer, before, in.Get<rhi::BufferState>());
                break;
            }
            case Op::BeginRenderPass:
                commands.BeginRenderPass(in.Get<rhi::RenderPassDesc>());
                break;
            case Op::EndRenderPass:
                commands.EndRenderPass();
                break;
            case Op::SetViewport:
            {
                const float x = in.Get<float>();
                const float y = in.Get<float>();
                const float width = in.Get<float>();
                commands.SetViewport(x, y, width, in.Get<float>());
                break;
            }
            case Op::SetScissor:
            {
                const int32_t x = in.Get<int32_t>();
                const int32_t y = in.Get<int32_t>();
                const uint32_t width = in.Get<uint32_t>();
                commands.SetScissor(x, y, width, in.Get<uint32_t>());
                break;
            }
            case Op::ClearDepth:
            {
                const int32_t x = in.Get<int32_t>();
                const int32_t y = in.Get<int32_t>();
                const uint32_t width = in.Get<uint32_t>();
                const uint32_t height = in.Get<uint32_t>();
                commands.ClearDepth(x, y, width, height, in.Get<float>());
                break;
            }
            case Op::BindPipeline:
                commands.BindPipeline(in.Get<rhi::PipelineHandle>());
                break;
            case Op::PushConstants:
            {
                const uint32_t size = in.Get<uint32_t>();
                const uint32_t offset = in.Get<uint32_t>();
                commands.PushConstants(in.Bytes(size), size, offset);
                break;
            }
            case Op::SetConstants:
            {
                const uint32_t size = in.Get<uint32_t>();
                commands.SetConstants(in.Bytes(size), size);
                break;
            }
            case Op::SetPassConstants:
            {
                const uint32_t size = in.Get<uint32_t>();
                const uint8_t* data = in.Bytes(size);
                commands.SetPassConstants(size ? data : nullptr, size);
                break;
            }
            case Op::BindVertexBuffer:
            {
                const auto buffer = in.Get<rhi::BufferHandle>();
                commands.BindVertexBuffer(buffer, in.Get<uint64_t>());
                break;
            }
            case Op::BindIndexBuffer:
            {
                const auto buffer = in.Get<rhi::BufferHandle>();
                const uint64_t offset = in.Get<uint64_t>();
                commands.BindIndexBuffer(buffer, offset, in.Get<IndexFormat>());
                break;
            }
            case Op::Draw:
            {
                const uint32_t count = in.Get<uint32_t>();
                commands.Draw(count, in.Get<uint32_t>());
                break;
            }
            case Op::DrawIndexed:
            {
                const uint32_t count = in.Get<uint32_t>();
                const uint32_t first = in.Get<uint32_t>();
                const int32_t offset = in.Get<int32_t>();
                commands.DrawIndexed(count, first, offset, in.Get<uint32_t>());
                break;
            }
            case Op::CopyBuffer:
            {
                const auto source = in.Get<rhi::BufferHandle>();
                const uint64_t sourceOffset = in.Get<uint64_t>();
                const auto destination = in.Get<rhi::BufferHandle>();
                const uint64_t destinationOffset = in.Get<uint64_t>();
                commands.CopyBuffer(source, sourceOffset, destination, destinationOffset, in.Get<uint64_t>());
                break;
            }
            case Op::CopyBufferToTexture:
            {
                const auto source = in.Get<rhi::BufferHandle>();
                const uint64_t sourceOffset = in.Get<uint64_t>();
                const auto destination = in.Get<rhi::TextureHandle>();
                const uint32_t mip = in.Get<uint32_t>();
                const int32_t x = in.Get<int32_t>();
                const int32_t y = in.Get<int32_t>();
                const uint32_t width = in.Get<uint32_t>();
                commands.CopyBufferToTexture(source, sourceOffset, destination, mip, x, y, width, in.Get<uint32_t>());
                break;
            }
            case Op::CopyTextureToBuffer:
            {
                const auto source = in.Get<rhi::TextureHandle>();
                const auto destination = in.Get<rhi::BufferHandle>();
                const uint64_t offset = in.Get<uint64_t>();
                const uint32_t width = in.Get<uint32_t>();
                commands.CopyTextureToBuffer(source, destination, offset, width, in.Get<uint32_t>());
                break;
            }
            case Op::Dispatch:
            {
                const uint32_t x = in.Get<uint32_t>();
                const uint32_t y = in.Get<uint32_t>();
                commands.Dispatch(x, y, in.Get<uint32_t>());
                break;
            }
            case Op::AliasTexture:
            {
                const auto texture = in.Get<rhi::TextureHandle>();
                const auto before = in.Get<rhi::TextureState>();
                commands.AliasTexture(texture, before, in.Get<rhi::TextureState>());
                break;
            }
            case Op::CopyTextureRegionToBuffer:
            {
                const auto source = in.Get<rhi::TextureHandle>();
                const int32_t x = in.Get<int32_t>();
                const int32_t y = in.Get<int32_t>();
                const uint32_t width = in.Get<uint32_t>();
                const uint32_t height = in.Get<uint32_t>();
                const auto destination = in.Get<rhi::BufferHandle>();
                const uint64_t offset = in.Get<uint64_t>();
                commands.CopyTextureRegionToBuffer(source, x, y, width, height, destination, offset, in.Get<uint32_t>());
                break;
            }
            case Op::DrawIndexedIndirect:
            {
                const auto arguments = in.Get<rhi::BufferHandle>();
                commands.DrawIndexedIndirect(arguments, in.Get<uint64_t>());
                break;
            }
            default:
                return;
            }
        }
    }

}
