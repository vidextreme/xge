// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#include "pch.h"
#include "DX12Device.h"
#include "xgLog.h"
#include <chrono>
#include <cstdio>
#include <cstring>

namespace xg::rhi {

    namespace
    {
        double MillisecondsSince(std::chrono::steady_clock::time_point start)
        {
            return std::chrono::duration<double, std::milli>(std::chrono::steady_clock::now() - start).count();
        }

        uint64_t AlignUp(uint64_t value, uint64_t alignment)
        {
            return (value + alignment - 1) / alignment * alignment;
        }

        // Bump when the translation from the RHI pipeline descriptions to D3D12 ones changes, so old library entries miss.
        constexpr uint64_t PipelineStateVersion = 2;

        uint64_t Hash(uint64_t hash, const void* data, size_t size)
        {
            const uint8_t* bytes = static_cast<const uint8_t*>(data);
            for (size_t i = 0; i < size; ++i)
                hash = (hash ^ bytes[i]) * 0x100000001B3ull;
            return hash;
        }

        template <typename T>
        uint64_t HashValue(uint64_t hash, const T& value)
        {
            return Hash(hash, &value, sizeof(value));
        }

        uint64_t HashText(uint64_t hash, const char* text)
        {
            return text ? Hash(hash, text, std::strlen(text) + 1) : HashValue(hash, uint8_t(0));
        }

        void Widen(const char* text, wchar_t* wide, size_t capacity)
        {
            if (!text || capacity == 0 || MultiByteToWideChar(CP_UTF8, 0, text, -1, wide, static_cast<int>(capacity)) == 0)
                wide[0] = 0;
        }

        void SetName(ID3D12Object* object, const char* name)
        {
            if (!object || !name)
                return;
            wchar_t wide[128];
            Widen(name, wide, 128);
            object->SetName(wide);
        }

        void __stdcall OnDebugMessage(D3D12_MESSAGE_CATEGORY, D3D12_MESSAGE_SEVERITY severity, D3D12_MESSAGE_ID id, LPCSTR description, void*)
        {
            if (severity > D3D12_MESSAGE_SEVERITY_WARNING || id == D3D12_MESSAGE_ID_CLEARRENDERTARGETVIEW_MISMATCHINGCLEARVALUE
                || id == D3D12_MESSAGE_ID_CLEARDEPTHSTENCILVIEW_MISMATCHINGCLEARVALUE || id == D3D12_MESSAGE_ID_LOADPIPELINE_NAMENOTFOUND)
                return;
            xg::Log(severity == D3D12_MESSAGE_SEVERITY_WARNING ? xg::MessageType::Warning : xg::MessageType::Error,
                "[D3D12] %s (id %d)", description ? description : "", static_cast<int>(id));
        }

        DXGI_FORMAT ToDxgi(Format format)
        {
            switch (format)
            {
            case Format::RGBA8Unorm: return DXGI_FORMAT_R8G8B8A8_UNORM;
            case Format::RGBA8Srgb: return DXGI_FORMAT_R8G8B8A8_UNORM_SRGB;
            case Format::BGRA8Unorm: return DXGI_FORMAT_B8G8R8A8_UNORM;
            case Format::BGRA8Srgb: return DXGI_FORMAT_B8G8R8A8_UNORM_SRGB;
            case Format::BC1Unorm: return DXGI_FORMAT_BC1_UNORM;
            case Format::BC1Srgb: return DXGI_FORMAT_BC1_UNORM_SRGB;
            case Format::BC3Unorm: return DXGI_FORMAT_BC3_UNORM;
            case Format::BC3Srgb: return DXGI_FORMAT_BC3_UNORM_SRGB;
            case Format::BC4Unorm: return DXGI_FORMAT_BC4_UNORM;
            case Format::BC5Unorm: return DXGI_FORMAT_BC5_UNORM;
            case Format::D32Float: return DXGI_FORMAT_D32_FLOAT;
            case Format::R32G32Float: return DXGI_FORMAT_R32G32_FLOAT;
            case Format::R32G32B32Float: return DXGI_FORMAT_R32G32B32_FLOAT;
            case Format::R32G32B32A32Float: return DXGI_FORMAT_R32G32B32A32_FLOAT;
            case Format::RGBA16Float: return DXGI_FORMAT_R16G16B16A16_FLOAT;
            case Format::RG8Unorm: return DXGI_FORMAT_R8G8_UNORM;
            case Format::RG16Float: return DXGI_FORMAT_R16G16_FLOAT;
            default: return DXGI_FORMAT_UNKNOWN;
            }
        }

        DXGI_FORMAT Typeless(DXGI_FORMAT format)
        {
            switch (format)
            {
            case DXGI_FORMAT_R8G8B8A8_UNORM:
            case DXGI_FORMAT_R8G8B8A8_UNORM_SRGB: return DXGI_FORMAT_R8G8B8A8_TYPELESS;
            case DXGI_FORMAT_B8G8R8A8_UNORM:
            case DXGI_FORMAT_B8G8R8A8_UNORM_SRGB: return DXGI_FORMAT_B8G8R8A8_TYPELESS;
            case DXGI_FORMAT_D32_FLOAT: return DXGI_FORMAT_R32_TYPELESS;
            default: return format;
            }
        }

        bool IsBlockCompressed(DXGI_FORMAT format)
        {
            return format == DXGI_FORMAT_BC1_UNORM || format == DXGI_FORMAT_BC1_UNORM_SRGB || format == DXGI_FORMAT_BC3_UNORM
                || format == DXGI_FORMAT_BC3_UNORM_SRGB || format == DXGI_FORMAT_BC4_UNORM || format == DXGI_FORMAT_BC5_UNORM;
        }

        uint32_t BlockBytes(DXGI_FORMAT format)
        {
            return format == DXGI_FORMAT_BC1_UNORM || format == DXGI_FORMAT_BC1_UNORM_SRGB || format == DXGI_FORMAT_BC4_UNORM ? 8u : 16u;
        }

        // Tightly packed row size and row count of a width x height region, in blocks for BC formats.
        void RowLayout(DXGI_FORMAT format, uint32_t width, uint32_t height, uint32_t& rowBytes, uint32_t& rows)
        {
            if (IsBlockCompressed(format))
            {
                rowBytes = (width + 3) / 4 * BlockBytes(format);
                rows = (height + 3) / 4;
                return;
            }
            const uint32_t texel = format == DXGI_FORMAT_R32G32_FLOAT ? 8u : format == DXGI_FORMAT_R32G32B32_FLOAT ? 12u
                : format == DXGI_FORMAT_R32G32B32A32_FLOAT ? 16u : format == DXGI_FORMAT_R8G8_UNORM ? 2u : 4u;
            rowBytes = width * texel;
            rows = height;
        }

        D3D12_RESOURCE_STATES ToState(TextureState state)
        {
            switch (state)
            {
            case TextureState::ShaderRead: return D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE | D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            case TextureState::ColorTarget: return D3D12_RESOURCE_STATE_RENDER_TARGET;
            case TextureState::DepthTarget: return D3D12_RESOURCE_STATE_DEPTH_WRITE;
            case TextureState::CopySrc: return D3D12_RESOURCE_STATE_COPY_SOURCE;
            case TextureState::CopyDst: return D3D12_RESOURCE_STATE_COPY_DEST;
            case TextureState::Storage: return D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
            default: return D3D12_RESOURCE_STATE_COMMON;
            }
        }

        D3D12_RESOURCE_STATES ToState(BufferState state)
        {
            switch (state)
            {
            case BufferState::Vertex:
            case BufferState::Uniform: return D3D12_RESOURCE_STATE_VERTEX_AND_CONSTANT_BUFFER;
            case BufferState::Index: return D3D12_RESOURCE_STATE_INDEX_BUFFER;
            case BufferState::CopySrc: return D3D12_RESOURCE_STATE_COPY_SOURCE;
            case BufferState::CopyDst: return D3D12_RESOURCE_STATE_COPY_DEST;
            case BufferState::Indirect: return D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT;
            case BufferState::Storage: return D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
            case BufferState::VertexShaderRead: return D3D12_RESOURCE_STATE_VERTEX_AND_CONSTANT_BUFFER | D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            case BufferState::ShaderRead: return D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE | D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
            default: return D3D12_RESOURCE_STATE_COMMON;
            }
        }

        D3D12_RESOURCE_BARRIER Transition(ID3D12Resource* resource, D3D12_RESOURCE_STATES before, D3D12_RESOURCE_STATES after)
        {
            D3D12_RESOURCE_BARRIER barrier = {};
            barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_TRANSITION;
            barrier.Transition.pResource = resource;
            barrier.Transition.Subresource = D3D12_RESOURCE_BARRIER_ALL_SUBRESOURCES;
            barrier.Transition.StateBefore = before;
            barrier.Transition.StateAfter = after;
            return barrier;
        }

        void SplitSemantic(const char* semantic, uint32_t location, char* name, size_t capacity, UINT& index)
        {
            if (!semantic || !semantic[0])
            {
                std::snprintf(name, capacity, "TEXCOORD");
                index = location;
                return;
            }
            size_t length = std::strlen(semantic);
            size_t digits = length;
            while (digits > 0 && semantic[digits - 1] >= '0' && semantic[digits - 1] <= '9')
                --digits;
            std::snprintf(name, capacity, "%.*s", static_cast<int>(digits), semantic);
            index = digits < length ? static_cast<UINT>(std::strtoul(semantic + digits, nullptr, 10)) : 0;
        }
    }

    // ---- Command list ----

    void DX12CommandList::Begin(ID3D12GraphicsCommandList* commands)
    {
        _commands = commands;
        _globalsBound = false;
        _surface = {};
        _bufferStates.clear();
        _writesBuffers = false;
        _stride = 0;
        _vertexBuffer = 0;
        _vertexOffset = 0;
        _vertexDirty = false;
        _passSet = false;
        _compute = false;
        _computeGlobalsBound = false;
        _computePassSet = false;
        BindGlobals();
    }

    void DX12CommandList::BindGlobals()
    {
        ID3D12DescriptorHeap* heaps[] = { _device._srvHeap.Get(), _device._samplerHeap.Get() };
        _commands->SetDescriptorHeaps(2, heaps);
        _commands->SetGraphicsRootSignature(_device._rootSignature.Get());
        _commands->SetGraphicsRootDescriptorTable(2, _device._srvHeap->GetGPUDescriptorHandleForHeapStart());
        _commands->SetGraphicsRootDescriptorTable(3, _device._samplerHeap->GetGPUDescriptorHandleForHeapStart());
        D3D12_GPU_DESCRIPTOR_HANDLE storage = _device._srvHeap->GetGPUDescriptorHandleForHeapStart();
        storage.ptr += static_cast<UINT64>(DX12Device::MaxBindlessTextures) * _device._srvIncrement;
        _commands->SetGraphicsRootDescriptorTable(5, storage);
        D3D12_GPU_DESCRIPTOR_HANDLE buffers = _device._srvHeap->GetGPUDescriptorHandleForHeapStart();
        buffers.ptr += static_cast<UINT64>(DX12Device::BufferSlotBase) * _device._srvIncrement;
        _commands->SetGraphicsRootDescriptorTable(6, buffers);
        _globalsBound = true;
    }

    void DX12CommandList::BeginEvent(const char* name)
    {
        wchar_t wide[128];
        Widen(name, wide, 128);
        _commands->BeginEvent(0, wide, static_cast<UINT>((std::wcslen(wide) + 1) * sizeof(wchar_t)));
    }

    void DX12CommandList::EndEvent()
    {
        _commands->EndEvent();
    }

    uint32_t DX12CommandList::WriteTimestamp()
    {
        DX12Device::FrameContext& frame = _device._frames[_device._frame];
        if (!_device._timestampHeap)
            return UINT32_MAX;
        uint32_t slot = frame.Timestamps.load(std::memory_order_relaxed);
        do
        {
            if (slot >= MaxTimestamps)
                return UINT32_MAX;
        } while (!frame.Timestamps.compare_exchange_weak(slot, slot + 1, std::memory_order_relaxed));
        _commands->EndQuery(_device._timestampHeap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, _device._frame * MaxTimestamps + slot);
        return slot;
    }

    void DX12CommandList::TextureBarrier(TextureHandle texture, TextureState before, TextureState after, bool)
    {
        const DX12Device::Texture* target = _device._textures.Get(texture.Id);
        const D3D12_RESOURCE_STATES from = ToState(before);
        const D3D12_RESOURCE_STATES to = ToState(after);
        if (target && before == TextureState::Storage && after == TextureState::Storage)
        {
            D3D12_RESOURCE_BARRIER uav = {};
            uav.Type = D3D12_RESOURCE_BARRIER_TYPE_UAV;
            uav.UAV.pResource = target->Resource.Get();
            _commands->ResourceBarrier(1, &uav);
            return;
        }
        if (!target || from == to)
            return;
        const D3D12_RESOURCE_BARRIER barrier = Transition(target->Resource.Get(), from, to);
        _commands->ResourceBarrier(1, &barrier);
    }

    void DX12CommandList::AliasTexture(TextureHandle texture, TextureState before, TextureState after)
    {
        const DX12Device::Texture* target = _device._textures.Get(texture.Id);
        if (!target)
            return;
        ID3D12Resource* resource = target->Resource.Get();
        const bool attachment = target->Rtv != UINT32_MAX || target->Dsv != UINT32_MAX;
        const D3D12_RESOURCE_STATES wanted = ToState(after);
        const D3D12_RESOURCE_STATES first = target->Dsv != UINT32_MAX ? D3D12_RESOURCE_STATE_DEPTH_WRITE
            : target->Rtv != UINT32_MAX ? D3D12_RESOURCE_STATE_RENDER_TARGET : wanted;
        D3D12_RESOURCE_STATES current = ToState(before);
        D3D12_RESOURCE_BARRIER barriers[2] = {};
        barriers[0].Type = D3D12_RESOURCE_BARRIER_TYPE_ALIASING;
        barriers[0].Aliasing.pResourceAfter = resource;
        UINT count = 1;
        if (current != first)
        {
            barriers[count++] = Transition(resource, current, first);
            current = first;
        }
        _commands->ResourceBarrier(count, barriers);
        if (attachment)
            _commands->DiscardResource(resource, nullptr);
        if (current != wanted)
        {
            const D3D12_RESOURCE_BARRIER barrier = Transition(resource, current, wanted);
            _commands->ResourceBarrier(1, &barrier);
        }
    }

    D3D12_RESOURCE_STATES DX12CommandList::TrackedBufferState(uint32_t id) const
    {
        for (const TrackedBuffer& state : _bufferStates)
            if (state.Id == id)
                return state.State;
        return D3D12_RESOURCE_STATE_COMMON;
    }

    void DX12CommandList::BufferBarrier(BufferHandle buffer, rhi::BufferState, rhi::BufferState after)
    {
        const DX12Device::Buffer* target = _device._buffers.Get(buffer.Id);
        if (!target || target->Memory != MemoryKind::Device)
            return;
        const D3D12_RESOURCE_STATES current = TrackedBufferState(buffer.Id);
        const D3D12_RESOURCE_STATES wanted = ToState(after);
        if (wanted == D3D12_RESOURCE_STATE_UNORDERED_ACCESS || wanted == D3D12_RESOURCE_STATE_COPY_DEST)
            _writesBuffers = true;
        if (current == wanted)
        {
            if (wanted == D3D12_RESOURCE_STATE_UNORDERED_ACCESS)
            {
                D3D12_RESOURCE_BARRIER barrier = {};
                barrier.Type = D3D12_RESOURCE_BARRIER_TYPE_UAV;
                barrier.UAV.pResource = target->Resource.Get();
                _commands->ResourceBarrier(1, &barrier);
            }
            return;
        }
        if (current != D3D12_RESOURCE_STATE_COMMON)
        {
            const D3D12_RESOURCE_BARRIER barrier = Transition(target->Resource.Get(), current, wanted);
            _commands->ResourceBarrier(1, &barrier);
        }
        for (TrackedBuffer& state : _bufferStates)
        {
            if (state.Id == buffer.Id)
            {
                state.State = wanted;
                return;
            }
        }
        _bufferStates.push_back({ buffer.Id, wanted });
    }

    void DX12CommandList::BeginRenderPass(const RenderPassDesc& desc)
    {
        D3D12_CPU_DESCRIPTOR_HANDLE rtv = {};
        bool hasColor = false;
        _compute = false;
        _surface = desc.Color.Surface;
        if (DX12Device::Surface* surface = _surface ? _device._surfaces.Get(_surface.Id) : nullptr)
        {
            const D3D12_RESOURCE_BARRIER barrier = Transition(surface->Buffers[surface->Index].Get(), D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_RENDER_TARGET);
            _commands->ResourceBarrier(1, &barrier);
            rtv = _device._rtvs.Cpu(surface->Rtv[surface->Index]);
            hasColor = true;
        }
        else if (const DX12Device::Texture* texture = _device._textures.Get(desc.Color.Texture.Id))
        {
            if (texture->Rtv != UINT32_MAX)
            {
                rtv = _device._rtvs.Cpu(texture->Rtv);
                hasColor = true;
            }
        }

        D3D12_CPU_DESCRIPTOR_HANDLE dsv = {};
        const DX12Device::Texture* depth = _device._textures.Get(desc.Depth.Texture.Id);
        const bool hasDepth = depth && depth->Dsv != UINT32_MAX;
        if (hasDepth)
            dsv = _device._dsvs.Cpu(depth->Dsv);
        _dsv = dsv;

        D3D12_CPU_DESCRIPTOR_HANDLE rtvs[MaxColorTargets] = { rtv };
        uint32_t rtvCount = hasColor ? 1u : 0u;
        for (uint32_t i = 0; hasColor && i < desc.ExtraCount && i < MaxColorTargets - 1; ++i)
        {
            const DX12Device::Texture* texture = _device._textures.Get(desc.Extra[i].Texture.Id);
            if (!texture || texture->Rtv == UINT32_MAX)
                break;
            rtvs[rtvCount++] = _device._rtvs.Cpu(texture->Rtv);
        }
        _commands->OMSetRenderTargets(rtvCount, rtvCount ? rtvs : nullptr, FALSE, hasDepth ? &dsv : nullptr);
        if (hasColor && desc.Color.Load == LoadOp::Clear)
            _commands->ClearRenderTargetView(rtv, desc.Color.Clear, 0, nullptr);
        for (uint32_t i = 1; i < rtvCount; ++i)
            if (desc.Extra[i - 1].Load == LoadOp::Clear)
                _commands->ClearRenderTargetView(rtvs[i], desc.Extra[i - 1].Clear, 0, nullptr);
        if (hasDepth && desc.Depth.Load == LoadOp::Clear)
            _commands->ClearDepthStencilView(dsv, D3D12_CLEAR_FLAG_DEPTH, desc.Depth.Clear, 0, 0, nullptr);
    }

    void DX12CommandList::EndRenderPass()
    {
        if (DX12Device::Surface* surface = _surface ? _device._surfaces.Get(_surface.Id) : nullptr)
        {
            const D3D12_RESOURCE_BARRIER barrier = Transition(surface->Buffers[surface->Index].Get(), D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATE_PRESENT);
            _commands->ResourceBarrier(1, &barrier);
        }
        _surface = {};
        _dsv = {};
    }

    void DX12CommandList::SetViewport(float x, float y, float width, float height)
    {
        const D3D12_VIEWPORT viewport = { x, y, width, height, 0.0f, 1.0f };
        _commands->RSSetViewports(1, &viewport);
    }

    void DX12CommandList::SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height)
    {
        const D3D12_RECT rect = { x, y, x + static_cast<LONG>(width), y + static_cast<LONG>(height) };
        _commands->RSSetScissorRects(1, &rect);
    }

    void DX12CommandList::ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth)
    {
        if (_dsv.ptr == 0)
            return;
        const D3D12_RECT rect = { x, y, x + static_cast<LONG>(width), y + static_cast<LONG>(height) };
        _commands->ClearDepthStencilView(_dsv, D3D12_CLEAR_FLAG_DEPTH, depth, 0, 1, &rect);
    }

    void DX12CommandList::BindPipeline(PipelineHandle pipeline)
    {
        ID3D12PipelineState* state = nullptr;
        D3D_PRIMITIVE_TOPOLOGY topology = D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
        uint32_t stride = 0;
        bool compute = false;
        {
            std::lock_guard<std::mutex> lock(_device._pipelineMutex);
            const DX12Device::Pipeline* target = _device._pipelines.Get(pipeline.Id);
            if (!target)
                return;
            state = target->State.Get();
            topology = target->Topology;
            stride = target->VertexStride;
            compute = target->Compute;
        }
        if (!_globalsBound)
            BindGlobals();
        _compute = compute;
        if (_compute)
        {
            if (!_computeGlobalsBound)
            {
                _commands->SetComputeRootSignature(_device._rootSignature.Get());
                _commands->SetComputeRootDescriptorTable(2, _device._srvHeap->GetGPUDescriptorHandleForHeapStart());
                _commands->SetComputeRootDescriptorTable(3, _device._samplerHeap->GetGPUDescriptorHandleForHeapStart());
                D3D12_GPU_DESCRIPTOR_HANDLE storage = _device._srvHeap->GetGPUDescriptorHandleForHeapStart();
                storage.ptr += static_cast<UINT64>(DX12Device::MaxBindlessTextures) * _device._srvIncrement;
                _commands->SetComputeRootDescriptorTable(5, storage);
                D3D12_GPU_DESCRIPTOR_HANDLE buffers = _device._srvHeap->GetGPUDescriptorHandleForHeapStart();
                buffers.ptr += static_cast<UINT64>(DX12Device::BufferSlotBase) * _device._srvIncrement;
                _commands->SetComputeRootDescriptorTable(6, buffers);
                buffers.ptr += static_cast<UINT64>(MaxBindlessBuffers) * _device._srvIncrement;
                _commands->SetComputeRootDescriptorTable(7, buffers);
                _computeGlobalsBound = true;
            }
            _commands->SetPipelineState(state);
            return;
        }
        _commands->SetPipelineState(state);
        _commands->IASetPrimitiveTopology(topology);
        _stride = stride;
        _vertexDirty = _vertexBuffer != 0;
    }

    void DX12CommandList::PushConstants(const void* data, uint32_t size, uint32_t offset)
    {
        if (_compute)
            _commands->SetComputeRoot32BitConstants(0, size / 4, data, offset / 4);
        else
            _commands->SetGraphicsRoot32BitConstants(0, size / 4, data, offset / 4);
    }

    bool DX12CommandList::SetConstants(const void* data, uint32_t size)
    {
        if (size > MaxConstantsBytes)
            return false;
        if (!(_compute ? _computePassSet : _passSet) && !SetPassConstants(nullptr, 0))
            return false;
        TransientSlice slice;
        D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
        if (!_device.AllocateTransient(MaxConstantsBytes, D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT, slice, gpu))
            return false;
        std::memcpy(slice.Cpu, data, size);
        if (_compute)
            _commands->SetComputeRootConstantBufferView(1, gpu);
        else
            _commands->SetGraphicsRootConstantBufferView(1, gpu);
        return true;
    }

    bool DX12CommandList::SetPassConstants(const void* data, uint32_t size)
    {
        if (size > MaxPassConstantsBytes)
            return false;
        TransientSlice slice;
        D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
        if (!_device.AllocateTransient(MaxPassConstantsBytes, D3D12_CONSTANT_BUFFER_DATA_PLACEMENT_ALIGNMENT, slice, gpu))
            return false;
        std::memset(slice.Cpu, 0, MaxPassConstantsBytes);
        if (data && size)
            std::memcpy(slice.Cpu, data, size);
        if (_compute)
        {
            _commands->SetComputeRootConstantBufferView(4, gpu);
            _computePassSet = true;
            return true;
        }
        _commands->SetGraphicsRootConstantBufferView(4, gpu);
        _passSet = true;
        return true;
    }

    void DX12CommandList::BindVertexBuffer(BufferHandle buffer, uint64_t offset)
    {
        _vertexBuffer = buffer.Id;
        _vertexOffset = offset;
        _vertexDirty = true;
    }

    void DX12CommandList::ApplyVertexBuffer()
    {
        if (!_vertexDirty)
            return;
        _vertexDirty = false;
        const DX12Device::Buffer* target = _device._buffers.Get(_vertexBuffer);
        if (!target || _vertexOffset >= target->Size)
            return;
        D3D12_VERTEX_BUFFER_VIEW view = {};
        view.BufferLocation = target->Resource->GetGPUVirtualAddress() + _vertexOffset;
        view.SizeInBytes = static_cast<UINT>(target->Size - _vertexOffset);
        view.StrideInBytes = _stride;
        _commands->IASetVertexBuffers(0, 1, &view);
    }

    void DX12CommandList::BindIndexBuffer(BufferHandle buffer, uint64_t offset, IndexFormat format)
    {
        const DX12Device::Buffer* target = _device._buffers.Get(buffer.Id);
        if (!target || offset >= target->Size)
            return;
        D3D12_INDEX_BUFFER_VIEW view = {};
        view.BufferLocation = target->Resource->GetGPUVirtualAddress() + offset;
        view.SizeInBytes = static_cast<UINT>(target->Size - offset);
        view.Format = format == IndexFormat::UInt32 ? DXGI_FORMAT_R32_UINT : DXGI_FORMAT_R16_UINT;
        _commands->IASetIndexBuffer(&view);
    }

    void DX12CommandList::Draw(uint32_t vertexCount, uint32_t firstVertex)
    {
        ApplyVertexBuffer();
        _commands->DrawInstanced(vertexCount, 1, firstVertex, 0);
    }

    void DX12CommandList::DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset, uint32_t instanceCount)
    {
        ApplyVertexBuffer();
        _commands->DrawIndexedInstanced(indexCount, instanceCount, firstIndex, vertexOffset, 0);
    }

    void DX12CommandList::DrawIndexedIndirect(BufferHandle arguments, uint64_t offset)
    {
        const DX12Device::Buffer* target = _device._buffers.Get(arguments.Id);
        if (!target || !_device._drawIndexedSignature)
            return;
        ApplyVertexBuffer();
        _commands->ExecuteIndirect(_device._drawIndexedSignature.Get(), 1, target->Resource.Get(), offset, nullptr, 0);
    }

    void DX12CommandList::Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ)
    {
        if (_compute && groupsX > 0 && groupsY > 0 && groupsZ > 0)
            _commands->Dispatch(groupsX, groupsY, groupsZ);
    }

    void DX12CommandList::CopyBuffer(BufferHandle source, uint64_t sourceOffset, BufferHandle destination, uint64_t destinationOffset, uint64_t size)
    {
        const DX12Device::Buffer* from = _device._buffers.Get(source.Id);
        const DX12Device::Buffer* to = _device._buffers.Get(destination.Id);
        if (!from || !to)
            return;
        BufferBarrier(source, rhi::BufferState::Undefined, rhi::BufferState::CopySrc);
        BufferBarrier(destination, rhi::BufferState::Undefined, rhi::BufferState::CopyDst);
        _commands->CopyBufferRegion(to->Resource.Get(), destinationOffset, from->Resource.Get(), sourceOffset, size);
    }

    void DX12CommandList::CopyBufferToTexture(BufferHandle source, uint64_t sourceOffset, TextureHandle destination, uint32_t mip,
        int32_t x, int32_t y, uint32_t width, uint32_t height)
    {
        const DX12Device::Buffer* from = _device._buffers.Get(source.Id);
        const DX12Device::Texture* to = _device._textures.Get(destination.Id);
        if (!from || !to || width == 0 || height == 0)
            return;

        uint32_t rowBytes = 0;
        uint32_t rows = 0;
        RowLayout(to->Format, width, height, rowBytes, rows);
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint = {};
        footprint.Footprint.Format = to->Format;
        footprint.Footprint.Width = IsBlockCompressed(to->Format) ? (std::max)(4u, (width + 3) / 4 * 4) : width;
        footprint.Footprint.Height = IsBlockCompressed(to->Format) ? (std::max)(4u, (height + 3) / 4 * 4) : height;
        footprint.Footprint.Depth = 1;
        footprint.Footprint.RowPitch = static_cast<UINT>(AlignUp(rowBytes, D3D12_TEXTURE_DATA_PITCH_ALIGNMENT));

        ID3D12Resource* sourceResource = from->Resource.Get();
        footprint.Offset = sourceOffset;
        if (footprint.Footprint.RowPitch != rowBytes || sourceOffset % D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT != 0)
        {
            if (!from->Mapped)
                return;
            const uint8_t* packed = static_cast<const uint8_t*>(from->Mapped) + sourceOffset;
            TransientSlice slice;
            if (!_device.AllocateTransient(static_cast<uint64_t>(footprint.Footprint.RowPitch) * rows, D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT, slice))
                return;
            for (uint32_t row = 0; row < rows; ++row)
                std::memcpy(slice.Cpu + static_cast<size_t>(row) * footprint.Footprint.RowPitch, packed + static_cast<size_t>(row) * rowBytes, rowBytes);
            const DX12Device::Buffer* staging = _device._buffers.Get(slice.Buffer.Id);
            if (!staging)
                return;
            sourceResource = staging->Resource.Get();
            footprint.Offset = slice.Offset;
        }

        D3D12_TEXTURE_COPY_LOCATION target = {};
        target.pResource = to->Resource.Get();
        target.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        target.SubresourceIndex = mip;
        D3D12_TEXTURE_COPY_LOCATION from_ = {};
        from_.pResource = sourceResource;
        from_.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        from_.PlacedFootprint = footprint;
        const uint32_t mipWidth = (std::max)(1u, to->Width >> mip);
        const uint32_t mipHeight = (std::max)(1u, to->Height >> mip);
        D3D12_BOX box = { 0, 0, 0, (std::min)(footprint.Footprint.Width, mipWidth - static_cast<uint32_t>(x)), (std::min)(footprint.Footprint.Height, mipHeight - static_cast<uint32_t>(y)), 1 };
        if (IsBlockCompressed(to->Format))
        {
            box.right = footprint.Footprint.Width;
            box.bottom = footprint.Footprint.Height;
            if (mipWidth % 4 == 0 && mipHeight % 4 == 0)
            {
                box.right = (std::min)(box.right, mipWidth - static_cast<uint32_t>(x));
                box.bottom = (std::min)(box.bottom, mipHeight - static_cast<uint32_t>(y));
            }
        }
        _commands->CopyTextureRegion(&target, static_cast<UINT>(x), static_cast<UINT>(y), 0, &from_, &box);
    }

    void DX12CommandList::CopyTextureToBuffer(TextureHandle source, BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height)
    {
        const DX12Device::Texture* from = _device._textures.Get(source.Id);
        DX12Device::Buffer* to = _device._buffers.Get(destination.Id);
        if (!from || !to || width == 0 || height == 0)
            return;
        uint32_t rowBytes = 0;
        uint32_t rows = 0;
        RowLayout(from->Format, width, height, rowBytes, rows);
        const uint32_t pitch = static_cast<uint32_t>(AlignUp(rowBytes, D3D12_TEXTURE_DATA_PITCH_ALIGNMENT));

        ID3D12Resource* targetResource = to->Resource.Get();
        uint64_t targetOffset = destinationOffset;
        if (pitch != rowBytes || destinationOffset % D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT != 0)
        {
            const BufferHandle staging = _device.CreateBuffer({ static_cast<uint64_t>(pitch) * rows, BufferUsage::CopyDst, MemoryKind::Readback, "Readback Staging" });
            const DX12Device::Buffer* created = _device._buffers.Get(staging.Id);
            to = _device._buffers.Get(destination.Id);
            if (!created || !to)
                return;
            to->Pending.push_back({ staging.Id, 0, destinationOffset, rowBytes, pitch, rows });
            targetResource = created->Resource.Get();
            targetOffset = 0;
        }
        else if (to->Memory == MemoryKind::Device)
        {
            BufferBarrier(destination, rhi::BufferState::Undefined, rhi::BufferState::CopyDst);
        }

        D3D12_TEXTURE_COPY_LOCATION target = {};
        target.pResource = targetResource;
        target.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        target.PlacedFootprint.Offset = targetOffset;
        target.PlacedFootprint.Footprint = { from->Format, width, height, 1, pitch };
        if (from->TargetFormat != from->Format && !from->Depth)
            target.PlacedFootprint.Footprint.Format = from->Format;
        D3D12_TEXTURE_COPY_LOCATION sourceLocation = {};
        sourceLocation.pResource = from->Resource.Get();
        sourceLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        sourceLocation.SubresourceIndex = 0;
        const D3D12_BOX box = { 0, 0, 0, width, height, 1 };
        _commands->CopyTextureRegion(&target, 0, 0, 0, &sourceLocation, &box);
    }

    void DX12CommandList::CopyTextureRegionToBuffer(TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
        BufferHandle destination, uint64_t offset, uint32_t rowPitch)
    {
        const DX12Device::Texture* from = _device._textures.Get(source.Id);
        const DX12Device::Buffer* to = _device._buffers.Get(destination.Id);
        if (!from || !to || width == 0 || height == 0 || x < 0 || y < 0 || rowPitch % D3D12_TEXTURE_DATA_PITCH_ALIGNMENT != 0
            || offset % D3D12_TEXTURE_DATA_PLACEMENT_ALIGNMENT != 0)
            return;
        D3D12_TEXTURE_COPY_LOCATION target = {};
        target.pResource = to->Resource.Get();
        target.Type = D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT;
        target.PlacedFootprint.Offset = offset;
        target.PlacedFootprint.Footprint = { from->Format, width, height, 1, rowPitch };
        D3D12_TEXTURE_COPY_LOCATION sourceLocation = {};
        sourceLocation.pResource = from->Resource.Get();
        sourceLocation.Type = D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX;
        sourceLocation.SubresourceIndex = 0;
        const D3D12_BOX box = { static_cast<UINT>(x), static_cast<UINT>(y), 0, static_cast<UINT>(x) + width, static_cast<UINT>(y) + height, 1 };
        _commands->CopyTextureRegion(&target, 0, 0, 0, &sourceLocation, &box);
    }

    // ---- Device ----

    DX12Device::~DX12Device()
    {
        if (_device && _queue && _fence)
        {
            if (_upload)
                _upload->_commands->Close();
            _upload = nullptr;
            WaitForValue(Signal());
            ReleaseRetired(true);
            _surfaces.ForEachAlive([&](Surface& surface) { ReleaseSurfaceBuffers(surface); });
        }
        if (_fenceEvent)
            CloseHandle(_fenceEvent);
        _fenceEvent = nullptr;
    }

    bool DX12Device::Check(HRESULT hr, const char* what) const
    {
        if (SUCCEEDED(hr))
            return true;
        xg::Log(xg::MessageType::Error, "RendererDX12: %s failed (hr=0x%08X)", what, static_cast<unsigned>(hr));
        return false;
    }

    bool DX12Device::Initialize(const AdapterChoice& choice)
    {
        if (!CreateDevice(choice) || !CreateAllocator() || !CreateBindingModel())
            return false;
        CreateTimestamps();
        D3D12_FEATURE_DATA_SHADER_CACHE shaderCache = {};
        if (SUCCEEDED(_device.As(&_device1)) && SUCCEEDED(_device->CheckFeatureSupport(D3D12_FEATURE_SHADER_CACHE, &shaderCache, sizeof(shaderCache)))
            && (shaderCache.SupportFlags & D3D12_SHADER_CACHE_SUPPORT_LIBRARY) != 0)
            _caps.PipelineCache = SUCCEEDED(_device1->CreatePipelineLibrary(nullptr, 0, IID_PPV_ARGS(&_library)));
        BeginFrame();
        return true;
    }

    bool DX12Device::CreateTimestamps()
    {
        UINT64 frequency = 0;
        if (FAILED(_queue->GetTimestampFrequency(&frequency)) || frequency == 0)
            return false;
        D3D12_QUERY_HEAP_DESC desc = {};
        desc.Type = D3D12_QUERY_HEAP_TYPE_TIMESTAMP;
        desc.Count = MaxTimestamps * FramesInFlight;
        if (!Check(_device->CreateQueryHeap(&desc, IID_PPV_ARGS(&_timestampHeap)), "CreateQueryHeap (timestamps)"))
            return false;
        _timestampHeap->SetName(L"Timestamps");
        BufferDesc readback;
        readback.Size = static_cast<uint64_t>(desc.Count) * sizeof(uint64_t);
        readback.Memory = MemoryKind::Readback;
        readback.DebugName = "Timestamp Readback";
        _timestampReadback = CreateBuffer(readback);
        if (!_timestampReadback)
        {
            _timestampHeap.Reset();
            return false;
        }
        _ticksPerMs = static_cast<double>(frequency) / 1000.0;
        _caps.Timestamps = true;
        return true;
    }

    void DX12Device::ResolveTimestamps()
    {
        FrameContext& frame = _frames[_frame];
        frame.TimestampFrame = _frameIndex;
        const Buffer* readback = _buffers.Get(_timestampReadback.Id);
        if (frame.Timestamps == 0 || !readback)
            return;
        DX12CommandList* list = AcquireList();
        if (!list)
        {
            frame.Timestamps = 0;
            return;
        }
        const uint32_t first = _frame * MaxTimestamps;
        list->_commands->ResolveQueryData(_timestampHeap.Get(), D3D12_QUERY_TYPE_TIMESTAMP, first, frame.Timestamps, readback->Resource.Get(),
            static_cast<UINT64>(first) * sizeof(uint64_t));
        if (!Execute(list))
            frame.Timestamps = 0;
    }

    uint32_t DX12Device::ReadTimestamps(uint64_t& frame, const uint64_t*& ticks, double& ticksPerMs)
    {
        frame = _timestampResultFrame;
        ticks = _timestampResults.data();
        ticksPerMs = _ticksPerMs;
        return static_cast<uint32_t>(_timestampResults.size());
    }

    bool DX12Device::CreateAllocator()
    {
        ComPtr<IDXGIAdapter> adapter;
        if (!Check(_factory->EnumAdapterByLuid(_device->GetAdapterLuid(), IID_PPV_ARGS(&adapter)), "EnumAdapterByLuid"))
            return false;
        D3D12MA::ALLOCATOR_DESC desc = {};
        desc.Flags = D3D12MA::ALLOCATOR_FLAG_SINGLETHREADED | D3D12MA::ALLOCATOR_FLAG_DEFAULT_POOLS_NOT_ZEROED;
        desc.pDevice = _device.Get();
        desc.pAdapter = adapter.Get();
        return Check(D3D12MA::CreateAllocator(&desc, &_allocator), "D3D12MA::CreateAllocator");
    }

    bool DX12Device::CreateDevice(const AdapterChoice& choice)
    {
        UINT dxgiFlags = 0;
#ifdef _DEBUG
        ComPtr<ID3D12Debug> debug;
        if (SUCCEEDED(D3D12GetDebugInterface(IID_PPV_ARGS(&debug))))
        {
            debug->EnableDebugLayer();
            dxgiFlags |= DXGI_CREATE_FACTORY_DEBUG;
        }
#endif
        if (!Check(CreateDXGIFactory2(dxgiFlags, IID_PPV_ARGS(&_factory)), "CreateDXGIFactory2"))
            return false;

        ComPtr<IDXGIAdapter1> adapter;
        const auto open = [&]() {
            if (FAILED(D3D12CreateDevice(adapter.Get(), D3D_FEATURE_LEVEL_11_0, IID_PPV_ARGS(&_device))))
                return false;
            DXGI_ADAPTER_DESC1 desc = {};
            adapter->GetDesc1(&desc);
            WideCharToMultiByte(CP_UTF8, 0, desc.Description, -1, _caps.AdapterName, static_cast<int>(sizeof(_caps.AdapterName)), nullptr, nullptr);
            std::snprintf(_caps.PipelineCacheName, sizeof(_caps.PipelineCacheName), "dx12-%04x-%04x", desc.VendorId, desc.DeviceId);
            _caps.Software = (desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) != 0;
            return true;
        };
        for (UINT i = 0; choice.GraphicsCards && !_device && _factory->EnumAdapters1(i, &adapter) != DXGI_ERROR_NOT_FOUND; ++i)
        {
            DXGI_ADAPTER_DESC1 desc = {};
            adapter->GetDesc1(&desc);
            if ((desc.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                open();
        }
        if (!_device && !choice.Software)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: no graphics card with DirectX 12, and drawing without one is off (SoftwareRendering)");
            return false;
        }
        if (!_device && (!Check(_factory->EnumWarpAdapter(IID_PPV_ARGS(&adapter)), "EnumWarpAdapter") || !open()))
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: no graphics card with DirectX 12, and Windows' software renderer didn't start");
            return false;
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS options = {};
        _device->CheckFeatureSupport(D3D12_FEATURE_D3D12_OPTIONS, &options, sizeof(options));
        if (options.ResourceBindingTier < D3D12_RESOURCE_BINDING_TIER_2)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: %s does not support resource binding tier 2 (bindless textures)", _caps.AdapterName);
            return false;
        }

        D3D12_COMMAND_QUEUE_DESC queueDesc = {};
        queueDesc.Type = D3D12_COMMAND_LIST_TYPE_DIRECT;
        if (!Check(_device->CreateCommandQueue(&queueDesc, IID_PPV_ARGS(&_queue)), "CreateCommandQueue"))
            return false;
        _queue->SetName(L"Direct Queue");
        if (!Check(_device->CreateFence(0, D3D12_FENCE_FLAG_NONE, IID_PPV_ARGS(&_fence)), "CreateFence"))
            return false;
        _fence->SetName(L"Frame Fence");
        _fenceEvent = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!_fenceEvent)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: CreateEvent failed");
            return false;
        }
#ifdef _DEBUG
        ComPtr<ID3D12InfoQueue1> infoQueue;
        if (SUCCEEDED(_device.As(&infoQueue)))
        {
            DWORD cookie = 0;
            infoQueue->RegisterMessageCallback(&OnDebugMessage, D3D12_MESSAGE_CALLBACK_FLAG_NONE, nullptr, &cookie);
        }
#endif
        _caps.Shaders = ShaderFormat::DXIL;
        _caps.Bindless = true;
        _caps.TextureCompressionBC = true;
        _caps.MaxBindlessTextures = MaxBindlessTextures;
        _caps.PlacedTextures = options.ResourceHeapTier >= D3D12_RESOURCE_HEAP_TIER_2;
        return true;
    }

    bool DX12Device::CreateHeap(DescriptorHeap& heap, D3D12_DESCRIPTOR_HEAP_TYPE type, uint32_t capacity, const wchar_t* name)
    {
        D3D12_DESCRIPTOR_HEAP_DESC desc = {};
        desc.Type = type;
        desc.NumDescriptors = capacity;
        if (!Check(_device->CreateDescriptorHeap(&desc, IID_PPV_ARGS(&heap.Heap)), "CreateDescriptorHeap"))
            return false;
        heap.Heap->SetName(name);
        heap.Increment = _device->GetDescriptorHandleIncrementSize(type);
        heap.Capacity = capacity;
        heap.Free.clear();
        for (uint32_t i = capacity; i > 0; --i)
            heap.Free.push_back(i - 1);
        return true;
    }

    uint32_t DX12Device::AllocateDescriptor(DescriptorHeap& heap)
    {
        if (heap.Free.empty())
            ReleaseRetired(false);
        if (heap.Free.empty())
            return UINT32_MAX;
        const uint32_t index = heap.Free.back();
        heap.Free.pop_back();
        return index;
    }

    bool DX12Device::CreateBindingModel()
    {
        D3D12_DESCRIPTOR_RANGE1 textures = {};
        textures.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
        textures.NumDescriptors = UINT_MAX;
        textures.BaseShaderRegister = 0;
        textures.RegisterSpace = 1;
        textures.Flags = D3D12_DESCRIPTOR_RANGE_FLAG_DESCRIPTORS_VOLATILE;
        D3D12_DESCRIPTOR_RANGE1 samplers = {};
        samplers.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SAMPLER;
        samplers.NumDescriptors = SamplerCount;
        samplers.BaseShaderRegister = 0;
        samplers.RegisterSpace = 1;
        D3D12_DESCRIPTOR_RANGE1 storage = {};
        storage.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_UAV;
        storage.NumDescriptors = MaxStorageTextures;
        storage.BaseShaderRegister = 0;
        storage.RegisterSpace = 2;
        storage.Flags = D3D12_DESCRIPTOR_RANGE_FLAG_DESCRIPTORS_VOLATILE | D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE;
        D3D12_DESCRIPTOR_RANGE1 buffers = {};
        buffers.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_SRV;
        buffers.NumDescriptors = MaxBindlessBuffers;
        buffers.BaseShaderRegister = 0;
        buffers.RegisterSpace = 3;
        buffers.Flags = D3D12_DESCRIPTOR_RANGE_FLAG_DESCRIPTORS_VOLATILE | D3D12_DESCRIPTOR_RANGE_FLAG_DATA_VOLATILE;

        D3D12_DESCRIPTOR_RANGE1 writableBuffers = buffers;
        writableBuffers.RangeType = D3D12_DESCRIPTOR_RANGE_TYPE_UAV;

        D3D12_ROOT_PARAMETER1 params[8] = {};
        params[0].ParameterType = D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS;
        params[0].Constants.ShaderRegister = 0;
        params[0].Constants.Num32BitValues = PushConstantBytes / 4;
        params[0].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[1].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
        params[1].Descriptor.ShaderRegister = 1;
        params[1].Descriptor.Flags = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
        params[1].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[2].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[2].DescriptorTable.NumDescriptorRanges = 1;
        params[2].DescriptorTable.pDescriptorRanges = &textures;
        params[2].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[3].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[3].DescriptorTable.NumDescriptorRanges = 1;
        params[3].DescriptorTable.pDescriptorRanges = &samplers;
        params[3].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[4].ParameterType = D3D12_ROOT_PARAMETER_TYPE_CBV;
        params[4].Descriptor.ShaderRegister = 2;
        params[4].Descriptor.Flags = D3D12_ROOT_DESCRIPTOR_FLAG_DATA_STATIC_WHILE_SET_AT_EXECUTE;
        params[4].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[5].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[5].DescriptorTable.NumDescriptorRanges = 1;
        params[5].DescriptorTable.pDescriptorRanges = &storage;
        params[5].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[6].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[6].DescriptorTable.NumDescriptorRanges = 1;
        params[6].DescriptorTable.pDescriptorRanges = &buffers;
        params[6].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;
        params[7].ParameterType = D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE;
        params[7].DescriptorTable.NumDescriptorRanges = 1;
        params[7].DescriptorTable.pDescriptorRanges = &writableBuffers;
        params[7].ShaderVisibility = D3D12_SHADER_VISIBILITY_ALL;

        D3D12_VERSIONED_ROOT_SIGNATURE_DESC desc = {};
        desc.Version = D3D_ROOT_SIGNATURE_VERSION_1_1;
        desc.Desc_1_1.NumParameters = 8;
        desc.Desc_1_1.pParameters = params;
        desc.Desc_1_1.Flags = D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT;
        ComPtr<ID3DBlob> blob;
        ComPtr<ID3DBlob> error;
        if (FAILED(D3D12SerializeVersionedRootSignature(&desc, &blob, &error)))
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: root signature: %s", error ? static_cast<const char*>(error->GetBufferPointer()) : "unknown error");
            return false;
        }
        if (!Check(_device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), IID_PPV_ARGS(&_rootSignature)), "CreateRootSignature"))
            return false;
        _layoutHash = Hash(HashValue(0xCBF29CE484222325ull, PipelineStateVersion), blob->GetBufferPointer(), blob->GetBufferSize());
        _rootSignature->SetName(L"Global Root Signature");

        D3D12_INDIRECT_ARGUMENT_DESC argument = {};
        argument.Type = D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED;
        D3D12_COMMAND_SIGNATURE_DESC signature = {};
        signature.ByteStride = sizeof(DrawIndexedArguments);
        signature.NumArgumentDescs = 1;
        signature.pArgumentDescs = &argument;
        _caps.FullIndexRange = true;
        _caps.IndirectDraw = Check(_device->CreateCommandSignature(&signature, nullptr, IID_PPV_ARGS(&_drawIndexedSignature)), "CreateCommandSignature (indexed draw)");

        D3D12_DESCRIPTOR_HEAP_DESC srvDesc = {};
        srvDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV;
        srvDesc.NumDescriptors = BufferWriteBase + MaxBindlessBuffers;
        srvDesc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        if (!Check(_device->CreateDescriptorHeap(&srvDesc, IID_PPV_ARGS(&_srvHeap)), "CreateDescriptorHeap (bindless)"))
            return false;
        _srvHeap->SetName(L"Bindless Textures");
        _srvIncrement = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        D3D12_SHADER_RESOURCE_VIEW_DESC nullSrv = {};
        nullSrv.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        nullSrv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
        nullSrv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        nullSrv.Texture2D.MipLevels = 1;
        D3D12_CPU_DESCRIPTOR_HANDLE cpu = _srvHeap->GetCPUDescriptorHandleForHeapStart();
        for (uint32_t i = 0; i < MaxBindlessTextures; ++i)
        {
            _device->CreateShaderResourceView(nullptr, &nullSrv, cpu);
            cpu.ptr += _srvIncrement;
        }
        _freeBindless.reserve(MaxBindlessTextures);
        for (uint32_t i = MaxBindlessTextures; i > 0; --i)
            _freeBindless.push_back(i - 1);
        D3D12_UNORDERED_ACCESS_VIEW_DESC nullUav = {};
        nullUav.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        nullUav.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D;
        for (uint32_t i = 0; i < MaxStorageTextures; ++i)
        {
            _device->CreateUnorderedAccessView(nullptr, nullptr, &nullUav, cpu);
            cpu.ptr += _srvIncrement;
        }
        _freeStorage.reserve(MaxStorageTextures);
        for (uint32_t i = MaxStorageTextures; i > 0; --i)
            _freeStorage.push_back(i - 1);
        D3D12_SHADER_RESOURCE_VIEW_DESC nullBuffer = {};
        nullBuffer.Format = DXGI_FORMAT_R32_TYPELESS;
        nullBuffer.ViewDimension = D3D12_SRV_DIMENSION_BUFFER;
        nullBuffer.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
        nullBuffer.Buffer.Flags = D3D12_BUFFER_SRV_FLAG_RAW;
        for (uint32_t i = 0; i < MaxBindlessBuffers; ++i)
        {
            _device->CreateShaderResourceView(nullptr, &nullBuffer, cpu);
            cpu.ptr += _srvIncrement;
        }
        D3D12_UNORDERED_ACCESS_VIEW_DESC nullWrite = {};
        nullWrite.Format = DXGI_FORMAT_R32_TYPELESS;
        nullWrite.ViewDimension = D3D12_UAV_DIMENSION_BUFFER;
        nullWrite.Buffer.Flags = D3D12_BUFFER_UAV_FLAG_RAW;
        for (uint32_t i = 0; i < MaxBindlessBuffers; ++i)
        {
            _device->CreateUnorderedAccessView(nullptr, nullptr, &nullWrite, cpu);
            cpu.ptr += _srvIncrement;
        }
        _freeBuffers.reserve(MaxBindlessBuffers);
        for (uint32_t i = MaxBindlessBuffers; i > 0; --i)
            _freeBuffers.push_back(i - 1);

        D3D12_DESCRIPTOR_HEAP_DESC samplerDesc = {};
        samplerDesc.Type = D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER;
        samplerDesc.NumDescriptors = SamplerCount;
        samplerDesc.Flags = D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE;
        if (!Check(_device->CreateDescriptorHeap(&samplerDesc, IID_PPV_ARGS(&_samplerHeap)), "CreateDescriptorHeap (samplers)"))
            return false;
        _samplerHeap->SetName(L"Samplers");
        const UINT samplerIncrement = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE_SAMPLER);
        D3D12_CPU_DESCRIPTOR_HANDLE samplerCpu = _samplerHeap->GetCPUDescriptorHandleForHeapStart();
        for (uint32_t i = 0; i < SamplerCount; ++i)
        {
            D3D12_SAMPLER_DESC sampler = {};
            sampler.Filter = i == SamplerAnisotropicWrap ? D3D12_FILTER_ANISOTROPIC : D3D12_FILTER_MIN_MAG_MIP_LINEAR;
            sampler.MaxAnisotropy = i == SamplerAnisotropicWrap ? MaxAnisotropy : 0;
            const D3D12_TEXTURE_ADDRESS_MODE mode = i == SamplerLinearClamp ? D3D12_TEXTURE_ADDRESS_MODE_CLAMP : D3D12_TEXTURE_ADDRESS_MODE_WRAP;
            sampler.AddressU = mode;
            sampler.AddressV = mode;
            sampler.AddressW = mode;
            sampler.MaxLOD = D3D12_FLOAT32_MAX;
            sampler.ComparisonFunc = D3D12_COMPARISON_FUNC_NEVER;
            _device->CreateSampler(&sampler, samplerCpu);
            samplerCpu.ptr += samplerIncrement;
        }

        return CreateHeap(_rtvs, D3D12_DESCRIPTOR_HEAP_TYPE_RTV, MaxTargets, L"Render Target Views")
            && CreateHeap(_dsvs, D3D12_DESCRIPTOR_HEAP_TYPE_DSV, MaxTargets / 4, L"Depth Stencil Views");
    }

    uint64_t DX12Device::Signal()
    {
        if (!FlushUploads())
            return 0;
        const uint64_t value = _nextValue;
        if (!Check(_queue->Signal(_fence.Get(), value), "Signal"))
            return 0;
        ++_nextValue;
        return value;
    }

    bool DX12Device::WaitForValue(uint64_t value)
    {
        if (value == 0 || _fence->GetCompletedValue() >= value)
            return true;
        if (!Check(_fence->SetEventOnCompletion(value, _fenceEvent), "SetEventOnCompletion"))
            return false;
        WaitForSingleObject(_fenceEvent, INFINITE);
        return true;
    }

    bool DX12Device::Flush()
    {
        if (!_device)
            return false;
        const uint64_t value = Signal();
        if (value == 0 || !WaitForValue(value))
            return false;
        ReleaseRetired(false);
        return true;
    }

    void DX12Device::BeginFrame()
    {
        FrameContext& frame = _frames[_frame];
        const auto start = std::chrono::steady_clock::now();
        WaitForValue(frame.Value);
        _lastWaitMs = MillisecondsSince(start);
        if (frame.Timestamps > 0)
        {
            const Buffer* readback = _buffers.Get(_timestampReadback.Id);
            if (readback && readback->Mapped)
            {
                const uint64_t* resolved = static_cast<const uint64_t*>(readback->Mapped) + static_cast<size_t>(_frame) * MaxTimestamps;
                _timestampResults.assign(resolved, resolved + frame.Timestamps);
                _timestampResultFrame = frame.TimestampFrame;
            }
            frame.Timestamps = 0;
        }
        for (uint32_t i = 0; i < frame.Used; ++i)
            frame.Allocators[i]->Reset();
        frame.Used = 0;
        frame.ArenaOffset = 0;
        ReleaseRetired(false);
    }

    void DX12Device::EndFrame()
    {
        for (BufferHandle arena : _frames[_frame].OldArenas)
            DestroyBuffer(arena);
        _frames[_frame].OldArenas.clear();
        ResolveTimestamps();
        _frames[_frame].Value = Signal();
        ++_frameIndex;
        _frame = (_frame + 1) % FramesInFlight;
        BeginFrame();
    }

    DX12CommandList* DX12Device::AcquireList()
    {
        FrameContext& frame = _frames[_frame];
        if (frame.Used == frame.Commands.size())
        {
            ComPtr<ID3D12CommandAllocator> allocator;
            ComPtr<ID3D12GraphicsCommandList> commands;
            if (!Check(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT, IID_PPV_ARGS(&allocator)), "CreateCommandAllocator")
                || !Check(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE_DIRECT, allocator.Get(), nullptr, IID_PPV_ARGS(&commands)), "CreateCommandList")
                || !Check(commands->Close(), "CommandList Close"))
                return nullptr;
            wchar_t name[64];
            std::swprintf(name, 64, L"Frame %u Commands %zu", _frame, frame.Commands.size());
            commands->SetName(name);
            frame.Allocators.push_back(allocator);
            frame.Commands.push_back(commands);
            frame.Lists.push_back(xgMakeUnique<DX12CommandList>(*this));
        }
        const uint32_t index = frame.Used++;
        if (!Check(frame.Commands[index]->Reset(frame.Allocators[index].Get(), nullptr), "CommandList Reset"))
            return nullptr;
        DX12CommandList* list = frame.Lists[index].get();
        list->Begin(frame.Commands[index].Get());
        return list;
    }

    CommandList* DX12Device::BeginCommands()
    {
        return AcquireList();
    }

    CommandList* DX12Device::UploadCommands()
    {
        if (!_upload)
        {
            _upload = AcquireList();
            if (_upload)
                _upload->BeginEvent("Uploads");
        }
        return _upload;
    }

    bool DX12Device::Execute(DX12CommandList* list)
    {
        if (!Check(list->_commands->Close(), "CommandList Close"))
            return false;
        ID3D12CommandList* lists[] = { list->_commands };
        _queue->ExecuteCommandLists(1, lists);
        return true;
    }

    bool DX12Device::FlushUploads()
    {
        if (!_upload)
            return true;
        DX12CommandList* list = _upload;
        _upload = nullptr;
        list->EndEvent();
        return Execute(list);
    }

    bool DX12Device::Submit(CommandList* const* lists, uint32_t count, SurfaceHandle present)
    {
        if (!lists || count == 0 || !FlushUploads())
            return false;
        constexpr uint32_t Batch = 64;
        ID3D12CommandList* batch[Batch];
        uint32_t batched = 0;
        for (uint32_t i = 0; i < count; ++i)
        {
            DX12CommandList* list = static_cast<DX12CommandList*>(lists[i]);
            if (!list || !Check(list->_commands->Close(), "CommandList Close"))
                return false;
            if (list->_writesBuffers && batched > 0)
            {
                _queue->ExecuteCommandLists(batched, batch);
                batched = 0;
            }
            batch[batched++] = list->_commands;
            if (batched == Batch || i + 1 == count || list->_writesBuffers)
            {
                _queue->ExecuteCommandLists(batched, batch);
                batched = 0;
            }
        }
        Surface* surface = present ? _surfaces.Get(present.Id) : nullptr;
        if (!surface || !surface->Acquired)
            return true;
        surface->Acquired = false;
        const HRESULT result = surface->SwapChain->Present(surface->LowLatency ? 0 : 1, 0);
        if (result == DXGI_ERROR_DEVICE_REMOVED || result == DXGI_ERROR_DEVICE_RESET)
        {
            Check(_device->GetDeviceRemovedReason(), "Present (device removed)");
            return false;
        }
        return true;
    }

    bool DX12Device::AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice)
    {
        D3D12_GPU_VIRTUAL_ADDRESS gpu = 0;
        return AllocateTransient(size, alignment, slice, gpu);
    }

    bool DX12Device::AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice, D3D12_GPU_VIRTUAL_ADDRESS& gpu)
    {
        std::lock_guard<std::mutex> lock(_transientMutex);
        if (size > StagingArenaLimit)
        {
            const BufferHandle buffer = CreateBuffer({ size, BufferUsage::CopySrc, MemoryKind::Upload, "Staging Buffer" });
            Buffer* staging = _buffers.Get(buffer.Id);
            if (!staging)
                return false;
            slice.Cpu = static_cast<uint8_t*>(staging->Mapped);
            slice.Buffer = buffer;
            slice.Offset = 0;
            gpu = staging->Resource->GetGPUVirtualAddress();
            _frames[_frame].OldArenas.push_back(buffer);
            return true;
        }

        FrameContext& frame = _frames[_frame];
        uint64_t offset = AlignUp(frame.ArenaOffset, alignment);
        Buffer* arena = _buffers.Get(frame.Arena.Id);
        if (!arena || offset + size > arena->Size)
        {
            const uint64_t grown = (std::max)((std::max)(arena ? arena->Size * 2 : 0, AlignUp(size, 65536)), static_cast<uint64_t>(1) << 20);
            const BufferHandle buffer = CreateBuffer({ grown, BufferUsage::Vertex | BufferUsage::Index | BufferUsage::Uniform | BufferUsage::Storage | BufferUsage::CopySrc,
                MemoryKind::Upload, "Frame Upload Arena" });
            if (!_buffers.Get(buffer.Id))
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: frame upload arena of %llu bytes failed", static_cast<unsigned long long>(grown));
                return false;
            }
            if (frame.Arena)
                frame.OldArenas.push_back(frame.Arena);
            frame.Arena = buffer;
            arena = _buffers.Get(buffer.Id);
            offset = 0;
        }
        slice.Cpu = static_cast<uint8_t*>(arena->Mapped) + offset;
        slice.Buffer = frame.Arena;
        slice.Offset = offset;
        gpu = arena->Resource->GetGPUVirtualAddress() + offset;
        frame.ArenaOffset = offset + size;
        return true;
    }

    void DX12Device::Retire(ComPtr<ID3D12Pageable> object, uint32_t bindless, uint32_t rtv, uint32_t dsv, ComPtr<D3D12MA::Allocation> allocation, uint32_t storage,
        uint32_t bufferSlot)
    {
        Retired retired;
        retired.Value = _nextValue;
        retired.Object = std::move(object);
        retired.Allocation = std::move(allocation);
        retired.Bindless = bindless;
        retired.Rtv = rtv;
        retired.Dsv = dsv;
        retired.Storage = storage;
        retired.BufferSlot = bufferSlot;
        _retired.push_back(std::move(retired));
    }

    void DX12Device::ReleaseRetired(bool all)
    {
        const uint64_t completed = all ? UINT64_MAX : _fence->GetCompletedValue();
        size_t kept = 0;
        for (size_t i = 0; i < _retired.size(); ++i)
        {
            Retired& object = _retired[i];
            if (object.Value > completed)
            {
                if (kept != i)
                    _retired[kept] = std::move(object);
                ++kept;
                continue;
            }
            if (object.Bindless != InvalidBindless)
                _freeBindless.push_back(object.Bindless);
            if (object.Rtv != UINT32_MAX)
                _rtvs.Free.push_back(object.Rtv);
            if (object.Dsv != UINT32_MAX)
                _dsvs.Free.push_back(object.Dsv);
            if (object.Storage != InvalidBindless)
                _freeStorage.push_back(object.Storage);
            if (object.BufferSlot != InvalidBindless)
            {
                std::lock_guard<std::mutex> lock(_bufferSlotMutex);
                _freeBuffers.push_back(object.BufferSlot);
            }
            object = {};
        }
        _retired.resize(kept);
    }

    BufferHandle DX12Device::CreateBuffer(const BufferDesc& desc)
    {
        if (!_device || desc.Size == 0)
            return {};
        const bool writable = Any(desc.Usage, BufferUsage::StorageWrite);
        if (writable && desc.Memory != MemoryKind::Device)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: buffer \"%s\" can't be written by shaders outside device memory", desc.DebugName ? desc.DebugName : "");
            return {};
        }
        D3D12_RESOURCE_DESC resource = {};
        resource.Dimension = D3D12_RESOURCE_DIMENSION_BUFFER;
        resource.Width = desc.Size;
        resource.Height = 1;
        resource.DepthOrArraySize = 1;
        resource.MipLevels = 1;
        resource.SampleDesc.Count = 1;
        resource.Layout = D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
        if (writable)
            resource.Flags = D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;

        const D3D12_HEAP_TYPE heapType = desc.Memory == MemoryKind::Upload ? D3D12_HEAP_TYPE_UPLOAD
            : desc.Memory == MemoryKind::Readback ? D3D12_HEAP_TYPE_READBACK : D3D12_HEAP_TYPE_DEFAULT;
        const D3D12_RESOURCE_STATES initial = desc.Memory == MemoryKind::Upload ? D3D12_RESOURCE_STATE_GENERIC_READ
            : desc.Memory == MemoryKind::Readback ? D3D12_RESOURCE_STATE_COPY_DEST : D3D12_RESOURCE_STATE_COMMON;
        D3D12MA::ALLOCATION_DESC allocation = {};
        allocation.HeapType = heapType;
        Buffer buffer;
        if (!Check(_allocator->CreateResource(&allocation, &resource, initial, nullptr, &buffer.Allocation, IID_PPV_ARGS(&buffer.Resource)), "CreateResource (buffer)"))
            return {};
        SetName(buffer.Resource.Get(), desc.DebugName);
        if (desc.Memory != MemoryKind::Device)
        {
            const D3D12_RANGE none = { 0, 0 };
            if (!Check(buffer.Resource->Map(0, desc.Memory == MemoryKind::Readback ? nullptr : &none, &buffer.Mapped), "Map"))
                return {};
        }
        buffer.Size = desc.Size;
        buffer.Memory = desc.Memory;
        if (Any(desc.Usage, BufferUsage::Storage | BufferUsage::StorageWrite) && desc.Memory != MemoryKind::Readback)
        {
            {
                std::lock_guard<std::mutex> lock(_bufferSlotMutex);
                if (!_freeBuffers.empty())
                {
                    buffer.Bindless = _freeBuffers.back();
                    _freeBuffers.pop_back();
                }
            }
            if (buffer.Bindless == InvalidBindless)
                xg::Log(xg::MessageType::Error, "RendererDX12: out of bindless buffer slots (%u)", MaxBindlessBuffers);
            else
            {
                D3D12_SHADER_RESOURCE_VIEW_DESC srv = {};
                srv.Format = DXGI_FORMAT_R32_TYPELESS;
                srv.ViewDimension = D3D12_SRV_DIMENSION_BUFFER;
                srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
                srv.Buffer.NumElements = static_cast<UINT>(desc.Size / 4);
                srv.Buffer.Flags = D3D12_BUFFER_SRV_FLAG_RAW;
                D3D12_CPU_DESCRIPTOR_HANDLE cpu = _srvHeap->GetCPUDescriptorHandleForHeapStart();
                cpu.ptr += static_cast<SIZE_T>(BufferSlotBase + buffer.Bindless) * _srvIncrement;
                _device->CreateShaderResourceView(buffer.Resource.Get(), &srv, cpu);
                D3D12_UNORDERED_ACCESS_VIEW_DESC uav = {};
                uav.Format = DXGI_FORMAT_R32_TYPELESS;
                uav.ViewDimension = D3D12_UAV_DIMENSION_BUFFER;
                uav.Buffer.NumElements = writable ? srv.Buffer.NumElements : 0;
                uav.Buffer.Flags = D3D12_BUFFER_UAV_FLAG_RAW;
                cpu.ptr += static_cast<SIZE_T>(MaxBindlessBuffers) * _srvIncrement;
                _device->CreateUnorderedAccessView(writable ? buffer.Resource.Get() : nullptr, nullptr, &uav, cpu);
            }
        }
        return { _buffers.Add(std::move(buffer)) };
    }

    void DX12Device::DestroyBuffer(BufferHandle buffer)
    {
        Buffer removed;
        if (!_buffers.Remove(buffer.Id, removed))
            return;
        for (const PendingReadback& pending : removed.Pending)
            DestroyBuffer({ pending.Staging });
        Retire(removed.Resource, InvalidBindless, UINT32_MAX, UINT32_MAX, removed.Allocation, InvalidBindless, removed.Bindless);
    }

    uint32_t DX12Device::BufferIndex(BufferHandle buffer) const
    {
        const Buffer* target = _buffers.Get(buffer.Id);
        return target ? target->Bindless : InvalidBindless;
    }

    void* DX12Device::MappedPointer(BufferHandle buffer)
    {
        Buffer* target = _buffers.Get(buffer.Id);
        if (!target || !target->Mapped)
            return nullptr;
        std::vector<PendingReadback> pending = std::move(target->Pending);
        target->Pending.clear();
        for (const PendingReadback& copy : pending)
        {
            const Buffer* staging = _buffers.Get(copy.Staging);
            target = _buffers.Get(buffer.Id);
            if (staging && target && staging->Mapped && copy.DestinationOffset + static_cast<uint64_t>(copy.RowBytes) * copy.Rows <= target->Size)
            {
                const uint8_t* from = static_cast<const uint8_t*>(staging->Mapped) + copy.Offset;
                uint8_t* to = static_cast<uint8_t*>(target->Mapped) + copy.DestinationOffset;
                for (uint32_t row = 0; row < copy.Rows; ++row)
                    std::memcpy(to + static_cast<size_t>(row) * copy.RowBytes, from + static_cast<size_t>(row) * copy.RowPitch, copy.RowBytes);
            }
            DestroyBuffer({ copy.Staging });
        }
        target = _buffers.Get(buffer.Id);
        return target ? target->Mapped : nullptr;
    }

    bool DX12Device::DescribeTexture(const TextureDesc& desc, D3D12_RESOURCE_DESC& resource) const
    {
        const DXGI_FORMAT format = ToDxgi(desc.Format);
        const DXGI_FORMAT targetFormat = desc.TargetFormat == Format::Unknown ? format : ToDxgi(desc.TargetFormat);
        if (!_device || format == DXGI_FORMAT_UNKNOWN || desc.Width == 0 || desc.Height == 0)
            return false;
        const bool depth = desc.Format == Format::D32Float;
        const bool sampled = Any(desc.Usage, TextureUsage::Sampled);
        resource = {};
        resource.Dimension = D3D12_RESOURCE_DIMENSION_TEXTURE2D;
        resource.Width = desc.Width;
        resource.Height = desc.Height;
        resource.DepthOrArraySize = 1;
        resource.MipLevels = static_cast<UINT16>((std::max)(desc.MipCount, 1u));
        resource.Format = targetFormat != format || (depth && sampled) ? Typeless(format) : format;
        resource.SampleDesc.Count = 1;
        if (Any(desc.Usage, TextureUsage::ColorTarget))
            resource.Flags |= D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET;
        if (Any(desc.Usage, TextureUsage::DepthTarget))
            resource.Flags |= D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL;
        if (Any(desc.Usage, TextureUsage::Storage))
            resource.Flags |= D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        if (depth && !sampled)
            resource.Flags |= D3D12_RESOURCE_FLAG_DENY_SHADER_RESOURCE;
        return true;
    }

    TextureHandle DX12Device::CreateTexture(const TextureDesc& desc)
    {
        D3D12_RESOURCE_DESC resource;
        if (!DescribeTexture(desc, resource))
            return {};
        D3D12MA::ALLOCATION_DESC allocation = {};
        allocation.HeapType = D3D12_HEAP_TYPE_DEFAULT;
        if (Any(desc.Usage, TextureUsage::ColorTarget) || Any(desc.Usage, TextureUsage::DepthTarget))
            allocation.Flags = D3D12MA::ALLOCATION_FLAG_COMMITTED;
        Texture texture;
        if (!Check(_allocator->CreateResource(&allocation, &resource, D3D12_RESOURCE_STATE_COMMON, nullptr, &texture.Allocation, IID_PPV_ARGS(&texture.Resource)),
                "CreateResource (texture)"))
            return {};
        return FinishTexture(texture, desc);
    }

    TextureHandle DX12Device::CreatePlacedTexture(const TextureDesc& desc, HeapHandle heap, uint64_t offset)
    {
        const Heap* memory = _heaps.Get(heap.Id);
        D3D12_RESOURCE_DESC resource;
        if (!memory || !DescribeTexture(desc, resource))
            return {};
        Texture texture;
        if (!Check(_allocator->CreateAliasingResource(memory->Allocation.Get(), offset, &resource, D3D12_RESOURCE_STATE_COMMON, nullptr, IID_PPV_ARGS(&texture.Resource)),
                "CreateAliasingResource (texture)"))
            return {};
        return FinishTexture(texture, desc);
    }

    bool DX12Device::GetTextureMemory(const TextureDesc& desc, MemoryRequirements& requirements)
    {
        D3D12_RESOURCE_DESC resource;
        if (!_caps.PlacedTextures || !DescribeTexture(desc, resource))
            return false;
        const D3D12_RESOURCE_ALLOCATION_INFO info = _device->GetResourceAllocationInfo(0, 1, &resource);
        if (info.SizeInBytes == UINT64_MAX)
            return false;
        requirements.Size = info.SizeInBytes;
        requirements.Alignment = info.Alignment;
        requirements.TypeBits = 1;
        return true;
    }

    HeapHandle DX12Device::CreateHeap(uint64_t size, uint32_t typeBits, const char* debugName)
    {
        if (!_caps.PlacedTextures || size == 0 || (typeBits & 1u) == 0)
            return {};
        D3D12MA::ALLOCATION_DESC allocation = {};
        allocation.HeapType = D3D12_HEAP_TYPE_DEFAULT;
        allocation.Flags = D3D12MA::ALLOCATION_FLAG_COMMITTED;
        D3D12_RESOURCE_ALLOCATION_INFO info = {};
        info.SizeInBytes = (size + D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT - 1) / D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT * D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;
        info.Alignment = D3D12_DEFAULT_RESOURCE_PLACEMENT_ALIGNMENT;
        Heap heap;
        if (!Check(_allocator->AllocateMemory(&allocation, &info, &heap.Allocation), "AllocateMemory (heap)"))
            return {};
        heap.Size = info.SizeInBytes;
        if (debugName)
        {
            wchar_t wide[128];
            Widen(debugName, wide, 128);
            heap.Allocation->SetName(wide);
            if (ID3D12Heap* native = heap.Allocation->GetHeap())
                native->SetName(wide);
        }
        return { _heaps.Add(std::move(heap)) };
    }

    void DX12Device::DestroyHeap(HeapHandle heap)
    {
        Heap removed;
        if (_heaps.Remove(heap.Id, removed))
            Retire(nullptr, InvalidBindless, UINT32_MAX, UINT32_MAX, removed.Allocation);
    }

    TextureHandle DX12Device::FinishTexture(Texture& texture, const TextureDesc& desc)
    {
        const DXGI_FORMAT format = ToDxgi(desc.Format);
        const DXGI_FORMAT targetFormat = desc.TargetFormat == Format::Unknown ? format : ToDxgi(desc.TargetFormat);
        const bool depth = desc.Format == Format::D32Float;
        const bool sampled = Any(desc.Usage, TextureUsage::Sampled);
        texture.Format = format;
        texture.TargetFormat = targetFormat;
        texture.Width = desc.Width;
        texture.Height = desc.Height;
        texture.MipCount = static_cast<uint32_t>((std::max)(desc.MipCount, 1u));
        texture.Depth = depth;
        SetName(texture.Resource.Get(), desc.DebugName);

        if (sampled)
        {
            if (_freeBindless.empty())
                ReleaseRetired(false);
            if (_freeBindless.empty())
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: out of bindless texture slots (%u)", MaxBindlessTextures);
                return {};
            }
            texture.Bindless = _freeBindless.back();
            _freeBindless.pop_back();
            D3D12_SHADER_RESOURCE_VIEW_DESC srv = {};
            srv.Format = depth ? DXGI_FORMAT_R32_FLOAT : format;
            srv.ViewDimension = D3D12_SRV_DIMENSION_TEXTURE2D;
            srv.Shader4ComponentMapping = D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING;
            srv.Texture2D.MipLevels = texture.MipCount;
            D3D12_CPU_DESCRIPTOR_HANDLE cpu = _srvHeap->GetCPUDescriptorHandleForHeapStart();
            cpu.ptr += static_cast<SIZE_T>(texture.Bindless) * _srvIncrement;
            _device->CreateShaderResourceView(texture.Resource.Get(), &srv, cpu);
        }
        if (Any(desc.Usage, TextureUsage::ColorTarget))
        {
            texture.Rtv = AllocateDescriptor(_rtvs);
            if (texture.Rtv == UINT32_MAX)
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: out of render target views (%u)", _rtvs.Capacity);
                RetireTexture(texture);
                return {};
            }
            D3D12_RENDER_TARGET_VIEW_DESC rtv = {};
            rtv.Format = targetFormat;
            rtv.ViewDimension = D3D12_RTV_DIMENSION_TEXTURE2D;
            _device->CreateRenderTargetView(texture.Resource.Get(), &rtv, _rtvs.Cpu(texture.Rtv));
        }
        if (Any(desc.Usage, TextureUsage::Storage))
        {
            if (_freeStorage.empty())
                ReleaseRetired(false);
            if (_freeStorage.empty() || depth || format == DXGI_FORMAT_R8G8B8A8_UNORM_SRGB || format == DXGI_FORMAT_B8G8R8A8_UNORM_SRGB)
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: no storage view for \"%s\" (%s)", desc.DebugName ? desc.DebugName : "texture",
                    _freeStorage.empty() ? "out of storage slots" : "the format can't be a storage image");
                RetireTexture(texture);
                return {};
            }
            texture.Storage = _freeStorage.back();
            _freeStorage.pop_back();
            D3D12_UNORDERED_ACCESS_VIEW_DESC uav = {};
            uav.Format = format;
            uav.ViewDimension = D3D12_UAV_DIMENSION_TEXTURE2D;
            D3D12_CPU_DESCRIPTOR_HANDLE cpu = _srvHeap->GetCPUDescriptorHandleForHeapStart();
            cpu.ptr += static_cast<SIZE_T>(MaxBindlessTextures + texture.Storage) * _srvIncrement;
            _device->CreateUnorderedAccessView(texture.Resource.Get(), nullptr, &uav, cpu);
        }
        if (Any(desc.Usage, TextureUsage::DepthTarget))
        {
            texture.Dsv = AllocateDescriptor(_dsvs);
            if (texture.Dsv == UINT32_MAX)
            {
                xg::Log(xg::MessageType::Error, "RendererDX12: out of depth stencil views (%u)", _dsvs.Capacity);
                RetireTexture(texture);
                return {};
            }
            D3D12_DEPTH_STENCIL_VIEW_DESC dsv = {};
            dsv.Format = DXGI_FORMAT_D32_FLOAT;
            dsv.ViewDimension = D3D12_DSV_DIMENSION_TEXTURE2D;
            _device->CreateDepthStencilView(texture.Resource.Get(), &dsv, _dsvs.Cpu(texture.Dsv));
        }
        return { _textures.Add(std::move(texture)) };
    }

    void DX12Device::RetireTexture(Texture& texture)
    {
        Retire(texture.Resource, texture.Bindless, texture.Rtv, texture.Dsv, texture.Allocation, texture.Storage);
        texture = {};
    }

    void DX12Device::DestroyTexture(TextureHandle texture)
    {
        Texture removed;
        if (_textures.Remove(texture.Id, removed))
            RetireTexture(removed);
    }

    uint32_t DX12Device::BindlessIndex(TextureHandle texture) const
    {
        const Texture* target = _textures.Get(texture.Id);
        return target ? target->Bindless : InvalidBindless;
    }

    uint32_t DX12Device::StorageIndex(TextureHandle texture) const
    {
        const Texture* target = _textures.Get(texture.Id);
        return target ? target->Storage : InvalidBindless;
    }

    PipelineHandle DX12Device::CreateComputePipeline(const ComputePipelineDesc& desc)
    {
        if (!_rootSignature || !desc.CS.Code)
            return {};
        D3D12_COMPUTE_PIPELINE_STATE_DESC pso = {};
        pso.pRootSignature = _rootSignature.Get();
        pso.CS = { desc.CS.Code, static_cast<SIZE_T>(desc.CS.Size) };
        const uint64_t key = Hash(HashValue(_layoutHash, uint8_t(1)), desc.CS.Code, static_cast<size_t>(desc.CS.Size));
        Pipeline pipeline;
        if (!CreatePipelineState(nullptr, &pso, key, desc.DebugName ? desc.DebugName : "CreateComputePipelineState", pipeline.State))
            return {};
        SetName(pipeline.State.Get(), desc.DebugName);
        pipeline.Compute = true;
        std::lock_guard<std::mutex> lock(_pipelineMutex);
        return { _pipelines.Add(std::move(pipeline)) };
    }

    PipelineHandle DX12Device::CreateGraphicsPipeline(const GraphicsPipelineDesc& desc)
    {
        if (!_rootSignature || !desc.VS.Code)
            return {};
        std::vector<D3D12_INPUT_ELEMENT_DESC> elements(desc.AttributeCount);
        std::vector<std::array<char, 32>> names(desc.AttributeCount);
        for (uint32_t i = 0; i < desc.AttributeCount; ++i)
        {
            const VertexAttribute& attribute = desc.Attributes[i];
            UINT index = 0;
            SplitSemantic(attribute.Semantic, attribute.Location, names[i].data(), names[i].size(), index);
            elements[i] = { names[i].data(), index, ToDxgi(attribute.Format), 0, attribute.Offset, D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA, 0 };
        }

        D3D12_GRAPHICS_PIPELINE_STATE_DESC pso = {};
        pso.pRootSignature = _rootSignature.Get();
        pso.VS = { desc.VS.Code, static_cast<SIZE_T>(desc.VS.Size) };
        if (desc.PS.Code)
            pso.PS = { desc.PS.Code, static_cast<SIZE_T>(desc.PS.Size) };
        pso.InputLayout = { elements.data(), desc.AttributeCount };
        pso.PrimitiveTopologyType = desc.Topology == Topology::LineList ? D3D12_PRIMITIVE_TOPOLOGY_TYPE_LINE : D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
        pso.SampleMask = UINT_MAX;
        pso.SampleDesc.Count = 1;
        pso.RasterizerState.FillMode = desc.Wireframe ? D3D12_FILL_MODE_WIREFRAME : D3D12_FILL_MODE_SOLID;
        pso.RasterizerState.CullMode = D3D12_CULL_MODE_NONE;
        pso.RasterizerState.DepthClipEnable = desc.DepthClamp ? FALSE : TRUE;
        pso.RasterizerState.DepthBias = desc.DepthBias;
        pso.RasterizerState.SlopeScaledDepthBias = desc.DepthBiasSlope;
        pso.DepthStencilState.DepthEnable = desc.DepthTest ? TRUE : FALSE;
        pso.DepthStencilState.DepthWriteMask = desc.DepthWrite ? D3D12_DEPTH_WRITE_MASK_ALL : D3D12_DEPTH_WRITE_MASK_ZERO;
        pso.DepthStencilState.DepthFunc = D3D12_COMPARISON_FUNC_LESS_EQUAL;
        D3D12_RENDER_TARGET_BLEND_DESC blend = {};
        blend.RenderTargetWriteMask = D3D12_COLOR_WRITE_ENABLE_ALL;
        blend.SrcBlend = D3D12_BLEND_ONE;
        blend.DestBlend = D3D12_BLEND_ZERO;
        blend.BlendOp = D3D12_BLEND_OP_ADD;
        blend.SrcBlendAlpha = D3D12_BLEND_ONE;
        blend.DestBlendAlpha = D3D12_BLEND_ZERO;
        blend.BlendOpAlpha = D3D12_BLEND_OP_ADD;
        blend.LogicOp = D3D12_LOGIC_OP_NOOP;
        if (desc.Blend != BlendMode::Opaque)
        {
            blend.BlendEnable = TRUE;
            blend.SrcBlend = D3D12_BLEND_SRC_ALPHA;
            blend.DestBlend = D3D12_BLEND_INV_SRC_ALPHA;
            blend.SrcBlendAlpha = D3D12_BLEND_ONE;
            blend.DestBlendAlpha = desc.Blend == BlendMode::Alpha ? D3D12_BLEND_INV_SRC_ALPHA : D3D12_BLEND_ZERO;
            if (desc.Blend == BlendMode::Additive)
            {
                blend.SrcBlend = D3D12_BLEND_ONE;
                blend.DestBlend = D3D12_BLEND_ONE;
                blend.DestBlendAlpha = D3D12_BLEND_ONE;
            }
        }
        const DXGI_FORMAT color = ToDxgi(desc.ColorFormat);
        pso.NumRenderTargets = color == DXGI_FORMAT_UNKNOWN ? 0u : 1u;
        pso.RTVFormats[0] = color;
        for (uint32_t i = 0; color != DXGI_FORMAT_UNKNOWN && i < MaxColorTargets - 1 && desc.ExtraColorFormats[i] != Format::Unknown; ++i)
            pso.RTVFormats[pso.NumRenderTargets++] = ToDxgi(desc.ExtraColorFormats[i]);
        for (uint32_t i = 0; i < pso.NumRenderTargets; ++i)
            pso.BlendState.RenderTarget[i] = blend;
        pso.DSVFormat = ToDxgi(desc.DepthFormat);

        uint64_t key = HashValue(_layoutHash, uint8_t(0));
        key = Hash(key, desc.VS.Code, static_cast<size_t>(desc.VS.Size));
        key = desc.PS.Code ? Hash(key, desc.PS.Code, static_cast<size_t>(desc.PS.Size)) : HashValue(key, uint64_t(0));
        key = HashValue(key, desc.VertexStride);
        for (uint32_t i = 0; i < desc.AttributeCount; ++i)
        {
            key = HashValue(HashValue(HashValue(key, desc.Attributes[i].Location), desc.Attributes[i].Format), desc.Attributes[i].Offset);
            key = HashText(key, desc.Attributes[i].Semantic);
        }
        key = HashValue(HashValue(HashValue(key, desc.Topology), desc.ColorFormat), desc.DepthFormat);
        key = HashValue(HashValue(HashValue(key, desc.DepthTest), desc.DepthWrite), desc.Blend);
        key = HashValue(HashValue(key, desc.DepthBias), desc.DepthBiasSlope);
        key = HashValue(key, desc.DepthClamp);
        key = HashValue(key, desc.Wireframe);
        key = Hash(key, desc.ExtraColorFormats, sizeof(desc.ExtraColorFormats));

        Pipeline pipeline;
        if (!CreatePipelineState(&pso, nullptr, key, desc.DebugName ? desc.DebugName : "CreateGraphicsPipelineState", pipeline.State))
            return {};
        SetName(pipeline.State.Get(), desc.DebugName);
        pipeline.Topology = desc.Topology == Topology::LineList ? D3D_PRIMITIVE_TOPOLOGY_LINELIST : D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
        pipeline.VertexStride = desc.VertexStride;
        std::lock_guard<std::mutex> lock(_pipelineMutex);
        return { _pipelines.Add(std::move(pipeline)) };
    }

    bool DX12Device::CreatePipelineState(const D3D12_GRAPHICS_PIPELINE_STATE_DESC* graphics, const D3D12_COMPUTE_PIPELINE_STATE_DESC* compute, uint64_t key,
        const char* what, ComPtr<ID3D12PipelineState>& state)
    {
        wchar_t name[24];
        std::swprintf(name, 24, L"xg-%016llx", static_cast<unsigned long long>(key));
        if (_library)
        {
            std::lock_guard<std::mutex> lock(_libraryMutex);
            const HRESULT loaded = graphics ? _library->LoadGraphicsPipeline(name, graphics, IID_PPV_ARGS(&state))
                                            : _library->LoadComputePipeline(name, compute, IID_PPV_ARGS(&state));
            if (SUCCEEDED(loaded))
            {
                ++_cacheHits;
                return true;
            }
        }
        const HRESULT created = graphics ? _device->CreateGraphicsPipelineState(graphics, IID_PPV_ARGS(&state))
                                         : _device->CreateComputePipelineState(compute, IID_PPV_ARGS(&state));
        if (!Check(created, what))
            return false;
        ++_cacheMisses;
        if (_library)
        {
            std::lock_guard<std::mutex> lock(_libraryMutex);
            _library->StorePipeline(name, state.Get());
        }
        return true;
    }

    void DX12Device::LoadPipelineCache(const void* data, size_t size)
    {
        if (!_caps.PipelineCache || !data || size == 0)
            return;
        std::vector<uint8_t> blob(static_cast<const uint8_t*>(data), static_cast<const uint8_t*>(data) + size);
        ComPtr<ID3D12PipelineLibrary> library;
        const HRESULT hr = _device1->CreatePipelineLibrary(blob.data(), blob.size(), IID_PPV_ARGS(&library));
        if (FAILED(hr))
        {
            xg::Log(xg::MessageType::Info, "RendererDX12: the saved pipeline cache doesn't match this driver (hr=0x%08X); starting an empty one",
                static_cast<unsigned>(hr));
            return;
        }
        std::lock_guard<std::mutex> lock(_libraryMutex);
        _libraryData.swap(blob);
        _library = library;
    }

    bool DX12Device::SavePipelineCache(std::vector<uint8_t>& data)
    {
        if (!_library)
            return false;
        std::lock_guard<std::mutex> lock(_libraryMutex);
        data.resize(_library->GetSerializedSize());
        return !data.empty() && Check(_library->Serialize(data.data(), data.size()), "ID3D12PipelineLibrary::Serialize");
    }

    void DX12Device::PipelineCacheCounts(uint32_t& hits, uint32_t& misses) const
    {
        hits = _cacheHits;
        misses = _cacheMisses;
    }

    void DX12Device::DestroyPipeline(PipelineHandle pipeline)
    {
        Pipeline removed;
        bool found;
        {
            std::lock_guard<std::mutex> lock(_pipelineMutex);
            found = _pipelines.Remove(pipeline.Id, removed);
        }
        if (found)
            Retire(removed.State);
    }

    SurfaceHandle DX12Device::CreateSurface(const Window& window, bool lowLatency)
    {
        Surface surface;
        surface.Hwnd = static_cast<HWND>(window.GetNativeHandle());
        surface.LowLatency = lowLatency;
        if (!surface.Hwnd || !_device)
        {
            xg::Log(xg::MessageType::Error, "RendererDX12: window has no native handle");
            return {};
        }
        RECT rect = {};
        GetClientRect(surface.Hwnd, &rect);
        surface.Width = static_cast<uint32_t>((std::max)(1L, rect.right - rect.left));
        surface.Height = static_cast<uint32_t>((std::max)(1L, rect.bottom - rect.top));

        DXGI_SWAP_CHAIN_DESC1 desc = {};
        desc.BufferCount = FramesInFlight;
        desc.Width = surface.Width;
        desc.Height = surface.Height;
        desc.Format = DXGI_FORMAT_R8G8B8A8_UNORM;
        desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
        desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_DISCARD;
        desc.SampleDesc.Count = 1;
        ComPtr<IDXGISwapChain1> swapChain;
        if (!Check(_factory->CreateSwapChainForHwnd(_queue.Get(), surface.Hwnd, &desc, nullptr, nullptr, &swapChain), "CreateSwapChainForHwnd"))
            return {};
        _factory->MakeWindowAssociation(surface.Hwnd, DXGI_MWA_NO_ALT_ENTER);
        if (!Check(swapChain.As(&surface.SwapChain), "IDXGISwapChain3 query") || !CreateSurfaceBuffers(surface))
        {
            ReleaseSurfaceBuffers(surface);
            return {};
        }
        return { _surfaces.Add(std::move(surface)) };
    }

    bool DX12Device::CreateSurfaceBuffers(Surface& surface)
    {
        for (uint32_t i = 0; i < FramesInFlight; ++i)
        {
            if (!Check(surface.SwapChain->GetBuffer(i, IID_PPV_ARGS(&surface.Buffers[i])), "GetBuffer"))
                return false;
            surface.Buffers[i]->SetName(surface.LowLatency ? L"Viewport Back Buffer" : L"Main Back Buffer");
            if (surface.Rtv[i] == UINT32_MAX)
                surface.Rtv[i] = AllocateDescriptor(_rtvs);
            if (surface.Rtv[i] == UINT32_MAX)
                return false;
            _device->CreateRenderTargetView(surface.Buffers[i].Get(), nullptr, _rtvs.Cpu(surface.Rtv[i]));
        }
        surface.Index = surface.SwapChain->GetCurrentBackBufferIndex();
        return true;
    }

    void DX12Device::ReleaseSurfaceBuffers(Surface& surface)
    {
        for (uint32_t i = 0; i < FramesInFlight; ++i)
            surface.Buffers[i].Reset();
    }

    void DX12Device::DestroySurface(SurfaceHandle surface)
    {
        if (!_surfaces.Get(surface.Id))
            return;
        Flush();
        Surface removed;
        _surfaces.Remove(surface.Id, removed);
        ReleaseSurfaceBuffers(removed);
        for (uint32_t& rtv : removed.Rtv)
            if (rtv != UINT32_MAX)
                _rtvs.Free.push_back(rtv);
    }

    bool DX12Device::ResizeIfNeeded(Surface& surface, bool& skip)
    {
        skip = false;
        RECT rect = {};
        if (IsIconic(surface.Hwnd) || !GetClientRect(surface.Hwnd, &rect) || rect.right <= rect.left || rect.bottom <= rect.top)
        {
            skip = true;
            return true;
        }
        const uint32_t width = static_cast<uint32_t>(rect.right - rect.left);
        const uint32_t height = static_cast<uint32_t>(rect.bottom - rect.top);
        if (width == surface.Width && height == surface.Height)
            return true;
        if (!Flush())
            return false;
        ReleaseSurfaceBuffers(surface);
        if (!Check(surface.SwapChain->ResizeBuffers(FramesInFlight, width, height, DXGI_FORMAT_R8G8B8A8_UNORM, 0), "ResizeBuffers"))
            return false;
        surface.Width = width;
        surface.Height = height;
        return CreateSurfaceBuffers(surface);
    }

    bool DX12Device::AcquireSurface(SurfaceHandle handle, uint32_t& width, uint32_t& height, Format& format, bool& failed)
    {
        failed = false;
        Surface* surface = _surfaces.Get(handle.Id);
        if (!surface)
            return false;
        bool skip = false;
        if (!ResizeIfNeeded(*surface, skip))
        {
            failed = true;
            return false;
        }
        surface = _surfaces.Get(handle.Id);
        if (!surface || skip)
            return false;
        surface->Index = surface->SwapChain->GetCurrentBackBufferIndex();
        surface->Acquired = true;
        width = surface->Width;
        height = surface->Height;
        format = Format::RGBA8Unorm;
        return true;
    }

}
