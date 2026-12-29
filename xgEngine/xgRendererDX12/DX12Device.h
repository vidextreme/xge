// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The D3D12 backend of the RHI: one direct queue, a monotonic fence with 2 frames in flight, D3D12MA allocations, a
// shader-visible bindless SRV table (DXIL reads XGTextures[] at t0 space1 through an unbounded descriptor range) and one
// root signature for every pipeline, laid out like the Vulkan pipeline layout:
//   0: 32 root constants at b0 (push constants)
//   1: root CBV at b1 (per-draw constants from the frame arena, SetConstants)
//   2: descriptor table, unbounded SRVs at t0 space1 (the bindless textures)
//   3: descriptor table, 3 samplers at s0 space1 (0 linear clamp, 1 linear wrap, 2 anisotropic wrap)
//   4: root CBV at b2 (per-pass constants from the frame arena, SetPassConstants)
//   5: descriptor table, MaxStorageTextures UAVs at u0 space2 (the storage images), after the SRVs in the same heap
// Compute pipelines use the same root signature, bound on the compute side when the list first binds one.
#pragma once
#include "rhi/HandlePool.h"
#include "rhi/xgRHI.h"
#include "D3D12MemAlloc.h"
#include <array>
#include "xgPointers.h"
#include <atomic>
#include <mutex>
#include <vector>

namespace xg::rhi {

    using Microsoft::WRL::ComPtr;

    class DX12Device;

    class DX12CommandList final : public CommandList
    {
    public:
        explicit DX12CommandList(DX12Device& device) : _device(device) {}

        void BeginEvent(const char* name) override;
        void EndEvent() override;
        void TextureBarrier(TextureHandle texture, TextureState before, TextureState after, bool discard) override;
        void BufferBarrier(BufferHandle buffer, BufferState before, BufferState after) override;
        void BeginRenderPass(const RenderPassDesc& desc) override;
        void EndRenderPass() override;
        void SetViewport(float x, float y, float width, float height) override;
        void SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height) override;
        void ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth) override;
        void BindPipeline(PipelineHandle pipeline) override;
        void PushConstants(const void* data, uint32_t size, uint32_t offset) override;
        bool SetConstants(const void* data, uint32_t size) override;
        bool SetPassConstants(const void* data, uint32_t size) override;
        void BindVertexBuffer(BufferHandle buffer, uint64_t offset) override;
        void BindIndexBuffer(BufferHandle buffer, uint64_t offset, IndexFormat format) override;
        void Draw(uint32_t vertexCount, uint32_t firstVertex) override;
        void DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset, uint32_t instanceCount) override;
        void CopyBuffer(BufferHandle source, uint64_t sourceOffset, BufferHandle destination, uint64_t destinationOffset, uint64_t size) override;
        void CopyBufferToTexture(BufferHandle source, uint64_t sourceOffset, TextureHandle destination, uint32_t mip,
            int32_t x, int32_t y, uint32_t width, uint32_t height) override;
        void CopyTextureToBuffer(TextureHandle source, BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height) override;
        void Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ) override;
        void AliasTexture(TextureHandle texture, TextureState before, TextureState after) override;
        uint32_t WriteTimestamp() override;
        void CopyTextureRegionToBuffer(TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
            BufferHandle destination, uint64_t offset, uint32_t rowPitch) override;
        void DrawIndexedIndirect(BufferHandle arguments, uint64_t offset) override;

    private:
        friend class DX12Device;
        void Begin(ID3D12GraphicsCommandList* commands);
        void BindGlobals();
        void ApplyVertexBuffer();
        D3D12_RESOURCE_STATES TrackedBufferState(uint32_t id) const;

        // Buffers decay to COMMON after every ExecuteCommandLists, so their states are tracked per list. A list that writes
        // device buffers (_writesBuffers) is executed by itself: the lists around it see decayed states and wait for it.
        struct TrackedBuffer
        {
            uint32_t Id = 0;
            D3D12_RESOURCE_STATES State = D3D12_RESOURCE_STATE_COMMON;
        };

        DX12Device& _device;
        ID3D12GraphicsCommandList* _commands = nullptr;
        bool _globalsBound = false;
        SurfaceHandle _surface;
        // The render pass's depth target (ptr 0: none).
        D3D12_CPU_DESCRIPTOR_HANDLE _dsv = {};
        std::vector<TrackedBuffer> _bufferStates;
        bool _writesBuffers = false;
        uint32_t _stride = 0;
        uint32_t _vertexBuffer = 0;
        uint64_t _vertexOffset = 0;
        bool _vertexDirty = false;
        bool _passSet = false;
        bool _compute = false;
        bool _computeGlobalsBound = false;
        bool _computePassSet = false;
    };

    class DX12Device final : public Device
    {
    public:
        DX12Device() = default;
        ~DX12Device() override;

        bool Initialize(const AdapterChoice& choice) override;
        const Capabilities& GetCapabilities() const override { return _caps; }
        void* GetNativeHandle() const override { return _device.Get(); }

        BufferHandle CreateBuffer(const BufferDesc& desc) override;
        void DestroyBuffer(BufferHandle buffer) override;
        void* MappedPointer(BufferHandle buffer) override;
        TextureHandle CreateTexture(const TextureDesc& desc) override;
        void DestroyTexture(TextureHandle texture) override;
        uint32_t BindlessIndex(TextureHandle texture) const override;
        uint32_t StorageIndex(TextureHandle texture) const override;
        uint32_t BufferIndex(BufferHandle buffer) const override;
        PipelineHandle CreateGraphicsPipeline(const GraphicsPipelineDesc& desc) override;
        PipelineHandle CreateComputePipeline(const ComputePipelineDesc& desc) override;
        void DestroyPipeline(PipelineHandle pipeline) override;
        SurfaceHandle CreateSurface(const Window& window, bool lowLatency) override;
        void DestroySurface(SurfaceHandle surface) override;
        bool AcquireSurface(SurfaceHandle surface, uint32_t& width, uint32_t& height, Format& format, bool& failed) override;
        CommandList* BeginCommands() override;
        bool Submit(CommandList* const* lists, uint32_t count, SurfaceHandle present) override;
        CommandList* UploadCommands() override;
        bool Flush() override;
        bool AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice) override;
        void EndFrame() override;
        double LastFrameWaitMs() const override { return _lastWaitMs; }
        bool GetTextureMemory(const TextureDesc& desc, MemoryRequirements& requirements) override;
        HeapHandle CreateHeap(uint64_t size, uint32_t typeBits, const char* debugName) override;
        void DestroyHeap(HeapHandle heap) override;
        TextureHandle CreatePlacedTexture(const TextureDesc& desc, HeapHandle heap, uint64_t offset) override;
        uint64_t FrameIndex() const override { return _frameIndex; }
        uint32_t ReadTimestamps(uint64_t& frame, const uint64_t*& ticks, double& ticksPerMs) override;
        void LoadPipelineCache(const void* data, size_t size) override;
        bool SavePipelineCache(std::vector<uint8_t>& data) override;
        void PipelineCacheCounts(uint32_t& hits, uint32_t& misses) const override;

    private:
        friend class DX12CommandList;

        // A copy into a readback buffer whose rows needed D3D12's 256-byte pitch: the GPU writes Staging with the aligned
        // pitch, and MappedPointer packs the rows into the destination the first time it is read.
        struct PendingReadback
        {
            uint32_t Staging = 0;
            uint64_t Offset = 0;
            uint64_t DestinationOffset = 0;
            uint32_t RowBytes = 0;
            uint32_t RowPitch = 0;
            uint32_t Rows = 0;
        };

        struct Buffer
        {
            ComPtr<D3D12MA::Allocation> Allocation;
            ComPtr<ID3D12Resource> Resource;
            void* Mapped = nullptr;
            uint64_t Size = 0;
            MemoryKind Memory = MemoryKind::Device;
            uint32_t Bindless = InvalidBindless;
            std::vector<PendingReadback> Pending;
        };

        struct Texture
        {
            ComPtr<D3D12MA::Allocation> Allocation;
            ComPtr<ID3D12Resource> Resource;
            DXGI_FORMAT Format = DXGI_FORMAT_UNKNOWN;
            DXGI_FORMAT TargetFormat = DXGI_FORMAT_UNKNOWN;
            uint32_t Width = 0;
            uint32_t Height = 0;
            uint32_t MipCount = 1;
            bool Depth = false;
            uint32_t Bindless = InvalidBindless;
            uint32_t Rtv = UINT32_MAX;
            uint32_t Dsv = UINT32_MAX;
            uint32_t Storage = InvalidBindless;
        };

        // Memory placed textures are created in (D3D12MA raw memory, its own ID3D12Heap).
        struct Heap
        {
            ComPtr<D3D12MA::Allocation> Allocation;
            uint64_t Size = 0;
        };

        struct Pipeline
        {
            ComPtr<ID3D12PipelineState> State;
            D3D_PRIMITIVE_TOPOLOGY Topology = D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST;
            uint32_t VertexStride = 0;
            bool Compute = false;
        };

        struct Surface
        {
            HWND Hwnd = nullptr;
            bool LowLatency = false;
            ComPtr<IDXGISwapChain3> SwapChain;
            ComPtr<ID3D12Resource> Buffers[FramesInFlight];
            uint32_t Rtv[FramesInFlight] = { UINT32_MAX, UINT32_MAX };
            uint32_t Width = 0;
            uint32_t Height = 0;
            uint32_t Index = 0;
            bool Acquired = false;
        };

        template <typename T>
        using Pool = HandlePool<T>;

        // A CPU descriptor heap (RTV or DSV) with a free list.
        struct DescriptorHeap
        {
            ComPtr<ID3D12DescriptorHeap> Heap;
            uint32_t Increment = 0;
            uint32_t Capacity = 0;
            std::vector<uint32_t> Free;

            D3D12_CPU_DESCRIPTOR_HANDLE Cpu(uint32_t index) const
            {
                D3D12_CPU_DESCRIPTOR_HANDLE handle = Heap->GetCPUDescriptorHandleForHeapStart();
                handle.ptr += static_cast<SIZE_T>(index) * Increment;
                return handle;
            }
        };

        struct FrameContext
        {
            std::vector<ComPtr<ID3D12CommandAllocator>> Allocators;
            std::vector<ComPtr<ID3D12GraphicsCommandList>> Commands;
            std::vector<xgUniquePtr<DX12CommandList>> Lists;
            uint32_t Used = 0;
            uint64_t Value = 0;
            BufferHandle Arena;
            uint64_t ArenaOffset = 0;
            // Arenas replaced while the frame recorded: lists on other threads may still hold slices of them, so they're
            // destroyed at EndFrame.
            std::vector<BufferHandle> OldArenas;
            // Timestamp slots written this frame (queries FrameIndex * MaxTimestamps + slot) and the frame they belong to.
            std::atomic<uint32_t> Timestamps{ 0 };
            uint64_t TimestampFrame = 0;
        };

        struct Retired
        {
            uint64_t Value = 0;
            ComPtr<ID3D12Pageable> Object;
            ComPtr<D3D12MA::Allocation> Allocation;
            uint32_t Bindless = InvalidBindless;
            uint32_t Rtv = UINT32_MAX;
            uint32_t Dsv = UINT32_MAX;
            uint32_t Storage = InvalidBindless;
            uint32_t BufferSlot = InvalidBindless;
        };

        // AllocateTransient with the slice's GPU address; any recording thread.
        bool AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice, D3D12_GPU_VIRTUAL_ADDRESS& gpu);
        bool CreateDevice(const AdapterChoice& choice);
        bool CreateAllocator();
        bool CreateBindingModel();
        bool CreateTimestamps();
        void ResolveTimestamps();
        // Loads the pipeline state named by key from the library, or compiles it and stores it there. Any thread.
        bool CreatePipelineState(const D3D12_GRAPHICS_PIPELINE_STATE_DESC* graphics, const D3D12_COMPUTE_PIPELINE_STATE_DESC* compute, uint64_t key,
            const char* what, ComPtr<ID3D12PipelineState>& state);
        bool CreateHeap(DescriptorHeap& heap, D3D12_DESCRIPTOR_HEAP_TYPE type, uint32_t capacity, const wchar_t* name);
        uint32_t AllocateDescriptor(DescriptorHeap& heap);
        bool Check(HRESULT hr, const char* what) const;

        uint64_t Signal();
        bool WaitForValue(uint64_t value);
        void BeginFrame();
        bool FlushUploads();
        bool Execute(DX12CommandList* list);
        DX12CommandList* AcquireList();
        void ReleaseRetired(bool all);
        void Retire(ComPtr<ID3D12Pageable> object, uint32_t bindless = InvalidBindless, uint32_t rtv = UINT32_MAX, uint32_t dsv = UINT32_MAX,
            ComPtr<D3D12MA::Allocation> allocation = nullptr, uint32_t storage = InvalidBindless, uint32_t bufferSlot = InvalidBindless);
        void RetireTexture(Texture& texture);
        bool DescribeTexture(const TextureDesc& desc, D3D12_RESOURCE_DESC& resource) const;
        TextureHandle FinishTexture(Texture& texture, const TextureDesc& desc);

        bool CreateSurfaceBuffers(Surface& surface);
        void ReleaseSurfaceBuffers(Surface& surface);
        bool ResizeIfNeeded(Surface& surface, bool& skip);

        static constexpr uint64_t StagingArenaLimit = 4ull << 20;
        static constexpr uint32_t MaxBindlessTextures = 16384;
        static constexpr uint32_t BufferSlotBase = MaxBindlessTextures + MaxStorageTextures;
        // The write views of the raw buffers, at the same slots.
        static constexpr uint32_t BufferWriteBase = BufferSlotBase + MaxBindlessBuffers;
        static constexpr uint32_t MaxTargets = 1024;

        Capabilities _caps;
        ComPtr<IDXGIFactory4> _factory;
        ComPtr<ID3D12Device> _device;
        ComPtr<D3D12MA::Allocator> _allocator;
        ComPtr<ID3D12CommandQueue> _queue;
        ComPtr<ID3D12Fence> _fence;
        HANDLE _fenceEvent = nullptr;
        uint64_t _nextValue = 1;

        FrameContext _frames[FramesInFlight];
        // Guards the frame arena, staging buffers and what creating them touches (AllocateTransient).
        std::mutex _transientMutex;
        uint32_t _frame = 0;
        DX12CommandList* _upload = nullptr;
        std::vector<Retired> _retired;
        double _lastWaitMs = 0.0;
        uint64_t _frameIndex = 0;

        ComPtr<ID3D12QueryHeap> _timestampHeap;
        BufferHandle _timestampReadback;
        double _ticksPerMs = 0.0;
        std::vector<uint64_t> _timestampResults;
        uint64_t _timestampResultFrame = 0;

        ComPtr<ID3D12RootSignature> _rootSignature;
        ComPtr<ID3D12CommandSignature> _drawIndexedSignature;
        ComPtr<ID3D12DescriptorHeap> _srvHeap;
        ComPtr<ID3D12DescriptorHeap> _samplerHeap;
        uint32_t _srvIncrement = 0;
        std::vector<uint32_t> _freeBindless;
        std::vector<uint32_t> _freeStorage;
        std::vector<uint32_t> _freeBuffers;
        std::mutex _bufferSlotMutex;
        DescriptorHeap _rtvs;
        DescriptorHeap _dsvs;

        Pool<Buffer> _buffers;
        Pool<Texture> _textures;
        Pool<Heap> _heaps;
        Pool<Pipeline> _pipelines;
        Pool<Surface> _surfaces;

        // _pipelines is shared with the threads that create pipelines; the library (ID3D12PipelineLibrary) serves and
        // stores pipeline states by a hash of their description. _libraryData backs the library, so it is declared first.
        mutable std::mutex _pipelineMutex;
        std::mutex _libraryMutex;
        ComPtr<ID3D12Device1> _device1;
        std::vector<uint8_t> _libraryData;
        ComPtr<ID3D12PipelineLibrary> _library;
        uint64_t _layoutHash = 0;
        std::atomic<uint32_t> _cacheHits = 0;
        std::atomic<uint32_t> _cacheMisses = 0;
    };

}
