// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Vulkan backend of the RHI: Vulkan 1.3 (dynamic rendering, synchronization2), timeline semaphore frames, VMA
// memory, a bindless texture array (descriptor indexing, update-after-bind; binding 2 holds the storage images) and one
// pipeline layout for every pipeline, graphics and compute (set 1 is bound on both bind points).
#pragma once
#include "rhi/HandlePool.h"
#include "rhi/xgRHI.h"
#include "VulkanMemory.h"
#include <array>
#include "xgPointers.h"
#include <atomic>
#include <mutex>
#include <vector>

namespace xg::rhi {

    class VulkanDevice;
    struct SurfaceSource;

    class VulkanCommandList final : public CommandList
    {
    public:
        explicit VulkanCommandList(VulkanDevice& device) : _device(device) {}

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
        friend class VulkanDevice;
        void Begin(VkCommandBuffer commands);
        bool WriteConstants(bool constants, bool pass);

        VulkanDevice& _device;
        VkCommandBuffer _commands = VK_NULL_HANDLE;
        bool _globalsBound = false;
        bool _computeGlobalsBound = false;
        bool _compute = false;
        SurfaceHandle _surface;
        // Copies of the last draw and pass constants: set 1 binds both with one descriptor set per arena buffer, so when
        // the arena grows the block written earlier is written again into the new buffer.
        std::array<uint8_t, MaxConstantsBytes> _constants = {};
        std::array<uint8_t, MaxPassConstantsBytes> _pass = {};
        VkDescriptorSet _constantsSet = VK_NULL_HANDLE;
        VkDescriptorSet _passSet = VK_NULL_HANDLE;
        uint64_t _constantsOffset = 0;
        uint64_t _passOffset = 0;
    };

    class VulkanDevice final : public Device
    {
    public:
        // window picks the instance extensions and the GPU; only used during Initialize.
        explicit VulkanDevice(const Window& window) : _window(window) {}
        ~VulkanDevice() override;

        bool Initialize(const AdapterChoice& choice) override;
        const Capabilities& GetCapabilities() const override { return _caps; }
        void* GetNativeHandle() const override { return _device; }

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
        friend class VulkanCommandList;

        struct Buffer
        {
            VkBuffer Handle = VK_NULL_HANDLE;
            VmaAllocation Allocation = VK_NULL_HANDLE;
            void* Mapped = nullptr;
            uint64_t Size = 0;
            uint32_t Bindless = InvalidBindless;
        };

        struct Texture
        {
            VkImage Handle = VK_NULL_HANDLE;
            VmaAllocation Allocation = VK_NULL_HANDLE;
            VkImageView View = VK_NULL_HANDLE;
            // The colour or depth attachment view (TargetFormat); View when it would be the same.
            VkImageView TargetView = VK_NULL_HANDLE;
            VkImageAspectFlags Aspect = VK_IMAGE_ASPECT_COLOR_BIT;
            uint32_t Width = 0;
            uint32_t Height = 0;
            uint32_t MipCount = 1;
            uint32_t Bindless = InvalidBindless;
            uint32_t Storage = InvalidBindless;
            rhi::Format ImageFormat = rhi::Format::Unknown;
        };

        // Device memory placed textures are bound into (one VMA dedicated allocation).
        struct Heap
        {
            VmaAllocation Allocation = VK_NULL_HANDLE;
            uint64_t Size = 0;
        };

        struct Pipeline
        {
            VkPipeline Handle = VK_NULL_HANDLE;
            bool Compute = false;
        };

        static constexpr uint32_t AcquireSlots = FramesInFlight + 1;

        // An acquire semaphore and the timeline value of the submit that waited on it; reused only after that value.
        struct AcquireSlot
        {
            VkSemaphore Semaphore = VK_NULL_HANDLE;
            uint64_t Value = 0;
        };

        struct Surface
        {
            const Window* Target = nullptr;
            bool LowLatency = false;
            VkSurfaceKHR Handle = VK_NULL_HANDLE;
            VkSwapchainKHR Swapchain = VK_NULL_HANDLE;
            VkFormat Format = VK_FORMAT_UNDEFINED;
            VkPresentModeKHR PresentMode = VK_PRESENT_MODE_FIFO_KHR;
            uint32_t Width = 0;
            uint32_t Height = 0;
            std::vector<VkImage> Images;
            std::vector<VkImageView> Views;
            std::vector<VkSemaphore> RenderFinished;
            AcquireSlot Acquire[AcquireSlots];
            uint32_t AcquireIndex = 0;
            uint32_t AcquiredSlot = UINT32_MAX;
            uint32_t ImageIndex = 0;
            bool Stale = false;
        };

        template <typename T>
        using Pool = HandlePool<T>;

        // Everything submitted between two frame ends uses one context: its command pool and arena are reset only after
        // its timeline value has passed. ArenaSet is the per-draw constants set over the current arena buffer.
        struct FrameContext
        {
            // One pool per list, so lists record on different threads.
            std::vector<VkCommandPool> Pools;
            std::vector<VkCommandBuffer> Commands;
            std::vector<xgUniquePtr<VulkanCommandList>> Lists;
            uint32_t Used = 0;
            uint64_t Value = 0;
            BufferHandle Arena;
            VkDescriptorSet ArenaSet = VK_NULL_HANDLE;
            uint64_t ArenaOffset = 0;
            // Arenas (and their sets) replaced while the frame recorded: lists on other threads may still use them, so
            // they're retired at EndFrame.
            std::vector<std::pair<BufferHandle, VkDescriptorSet>> OldArenas;
            // Timestamp slots written this frame (queries FrameIndex * MaxTimestamps + slot) and the frame they belong to.
            std::atomic<uint32_t> Timestamps{ 0 };
            uint64_t TimestampFrame = 0;
        };

        struct Retired
        {
            uint64_t Value = 0;
            Buffer RetiredBuffer;
            Texture RetiredTexture;
            VkPipeline RetiredPipeline = VK_NULL_HANDLE;
            VkDescriptorSet ConstantsSet = VK_NULL_HANDLE;
            VmaAllocation RetiredHeap = VK_NULL_HANDLE;
        };

        bool CreateInstance();
        bool PickPhysicalDevice(const AdapterChoice& choice);
        // The best GPU that can present to surface.
        bool PickPhysicalDevice(const AdapterChoice& choice, VkSurfaceKHR surface);
        bool CreateLogicalDevice();
        bool CreateAllocator();
        bool CreateFrames();
        bool CreateTimestamps();
        // Counts a created pipeline as a cache hit or miss from its creation feedback.
        void CountPipeline(const VkPipelineCreationFeedback& feedback);
        bool CreateBindingModel();
        bool Check(VkResult result, const char* what) const;
        void SetObjectName(VkObjectType type, uint64_t handle, const char* name);

        uint64_t SubmitCommands(const VkCommandBuffer* commands, uint32_t count, VkSemaphore wait, VkSemaphore signal);
        // AllocateTransient with the constants set over the slice's arena, and the current arena's set; any recording
        // thread.
        bool AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice, VkDescriptorSet& set);
        VkDescriptorSet CurrentArenaSet();
        uint64_t Signal();
        bool WaitForValue(uint64_t value);
        void BeginFrame();
        bool FlushUploads();
        VulkanCommandList* AcquireList();
        void ReleaseRetired(bool all);
        void DestroyRetired(Retired& object);
        void FreeBuffer(Buffer& buffer);
        void FreeTexture(Texture& texture);
        bool DescribeImage(const TextureDesc& desc, VkImageCreateInfo& info) const;
        TextureHandle FinishTexture(Texture& texture, const TextureDesc& desc);
        void RetireConstantsSet(VkDescriptorSet set);
        VkDescriptorSet CreateConstantsSet(VkBuffer buffer);

        bool CreateSwapchain(Surface& surface);
        void DestroySwapchainViews(Surface& surface);
        void DestroySurfaceObjects(Surface& surface);
        bool ResizeIfNeeded(Surface& surface, bool& skip);

        static constexpr uint64_t StagingArenaLimit = 4ull << 20;
        static constexpr uint32_t MaxBindlessTextures = 16384;
        static constexpr uint32_t ConstantsSets = 64;

        Capabilities _caps;
        bool _depthClamp = false;
        bool _wireframe = false;
        float _maxAnisotropy = 1.0f;
        const Window& _window;
        const SurfaceSource* _surfaceSource = nullptr;
        VkInstance _instance = VK_NULL_HANDLE;
        VkDebugUtilsMessengerEXT _debugMessenger = VK_NULL_HANDLE;
        bool _debugUtils = false;
        VkPhysicalDevice _physicalDevice = VK_NULL_HANDLE;
        uint32_t _queueFamily = 0;
        VkDevice _device = VK_NULL_HANDLE;
        VkQueue _queue = VK_NULL_HANDLE;
        VmaAllocator _allocator = VK_NULL_HANDLE;
        VkDeviceSize _uniformAlignment = 256;

        VkSemaphore _timeline = VK_NULL_HANDLE;
        uint64_t _nextValue = 1;
        FrameContext _frames[FramesInFlight];
        uint32_t _frame = 0;
        VulkanCommandList* _upload = nullptr;
        std::vector<Retired> _retired;
        double _lastWaitMs = 0.0;
        uint64_t _frameIndex = 0;

        VkQueryPool _timestampPool = VK_NULL_HANDLE;
        uint64_t _timestampMask = ~0ull;
        bool _hostQueryReset = false;
        double _ticksPerMs = 0.0;
        std::vector<uint64_t> _timestampResults;
        uint64_t _timestampResultFrame = 0;

        VkSampler _samplers[SamplerCount] = {};
        VkDescriptorSetLayout _bindlessLayout = VK_NULL_HANDLE;
        VkDescriptorSetLayout _constantsLayout = VK_NULL_HANDLE;
        VkPipelineLayout _pipelineLayout = VK_NULL_HANDLE;
        VkDescriptorPool _bindlessPool = VK_NULL_HANDLE;
        VkDescriptorPool _constantsPool = VK_NULL_HANDLE;
        VkDescriptorSet _bindlessSet = VK_NULL_HANDLE;
        std::vector<uint32_t> _freeBindless;
        std::vector<uint32_t> _freeStorage;
        std::vector<uint32_t> _freeBuffers;
        std::mutex _bufferSlotMutex;
        uint32_t _bindlessCount = 0;

        // Guards the frame arena, staging buffers and what creating them touches (AllocateTransient).
        std::mutex _transientMutex;
        Pool<Buffer> _buffers;
        Pool<Texture> _textures;
        Pool<Heap> _heaps;
        Pool<Pipeline> _pipelines;
        Pool<Surface> _surfaces;

        // _pipelines is shared with the threads that create pipelines. The pipeline cache is internally synchronized;
        // LoadPipelineCache replaces it before any pipeline thread starts.
        mutable std::mutex _pipelineMutex;
        VkPipelineCache _pipelineCache = VK_NULL_HANDLE;
        uint32_t _vendorId = 0;
        uint32_t _deviceId = 0;
        uint8_t _cacheUUID[VK_UUID_SIZE] = {};
        std::atomic<uint32_t> _cacheHits = 0;
        std::atomic<uint32_t> _cacheMisses = 0;
    };

}
