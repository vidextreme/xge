// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The Vulkan backend of the RHI: Vulkan 1.3 (dynamic rendering, synchronization2), timeline semaphore frames, VMA
// memory, a bindless texture array (descriptor indexing, update-after-bind; binding 2 holds the storage images) and one
// pipeline layout for every pipeline, graphics and compute (set 1 is bound on both bind points).
#pragma once
#include "rhi/xgRHI.h"
#include "VulkanMemory.h"
#include <array>
#include "xgPointers.h"
#include <vector>

namespace xg::rhi {

    class VulkanDevice;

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
        void BindPipeline(PipelineHandle pipeline) override;
        void PushConstants(const void* data, uint32_t size, uint32_t offset) override;
        bool SetConstants(const void* data, uint32_t size) override;
        bool SetPassConstants(const void* data, uint32_t size) override;
        void BindVertexBuffer(BufferHandle buffer, uint64_t offset) override;
        void BindIndexBuffer(BufferHandle buffer, uint64_t offset, IndexFormat format) override;
        void Draw(uint32_t vertexCount, uint32_t firstVertex) override;
        void DrawIndexed(uint32_t indexCount, uint32_t firstIndex, int32_t vertexOffset) override;
        void CopyBuffer(BufferHandle source, uint64_t sourceOffset, BufferHandle destination, uint64_t destinationOffset, uint64_t size) override;
        void CopyBufferToTexture(BufferHandle source, uint64_t sourceOffset, TextureHandle destination, uint32_t mip,
            int32_t x, int32_t y, uint32_t width, uint32_t height) override;
        void CopyTextureToBuffer(TextureHandle source, BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height) override;
        void Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ) override;
        void AliasTexture(TextureHandle texture, TextureState before, TextureState after) override;
        uint32_t WriteTimestamp() override;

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
        VulkanDevice() = default;
        ~VulkanDevice() override;

        bool Initialize() override;
        const Capabilities& GetCapabilities() const override { return _caps; }
        void* GetNativeHandle() const override { return _device; }

        BufferHandle CreateBuffer(const BufferDesc& desc) override;
        void DestroyBuffer(BufferHandle buffer) override;
        void* MappedPointer(BufferHandle buffer) override;
        TextureHandle CreateTexture(const TextureDesc& desc) override;
        void DestroyTexture(TextureHandle texture) override;
        uint32_t BindlessIndex(TextureHandle texture) const override;
        uint32_t StorageIndex(TextureHandle texture) const override;
        PipelineHandle CreateGraphicsPipeline(const GraphicsPipelineDesc& desc) override;
        PipelineHandle CreateComputePipeline(const ComputePipelineDesc& desc) override;
        void DestroyPipeline(PipelineHandle pipeline) override;
        SurfaceHandle CreateSurface(void* nativeWindow, bool lowLatency) override;
        void DestroySurface(SurfaceHandle surface) override;
        bool AcquireSurface(SurfaceHandle surface, uint32_t& width, uint32_t& height, Format& format, bool& failed) override;
        CommandList* BeginCommands() override;
        bool Submit(CommandList* commands, SurfaceHandle present) override;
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

    private:
        friend class VulkanCommandList;

        struct Buffer
        {
            VkBuffer Handle = VK_NULL_HANDLE;
            VmaAllocation Allocation = VK_NULL_HANDLE;
            void* Mapped = nullptr;
            uint64_t Size = 0;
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
            HWND Hwnd = nullptr;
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

        // A generation-checked slot table: Id = generation << 20 | (index + 1).
        template <typename T>
        struct Pool
        {
            struct Entry { T Value; uint32_t Generation = 1; bool Alive = false; };
            std::vector<Entry> Entries;
            std::vector<uint32_t> Free;

            uint32_t Add(const T& value)
            {
                uint32_t index;
                if (!Free.empty()) { index = Free.back(); Free.pop_back(); }
                else { index = static_cast<uint32_t>(Entries.size()); Entries.emplace_back(); }
                Entries[index].Value = value;
                Entries[index].Alive = true;
                return (Entries[index].Generation << 20) | (index + 1);
            }
            T* Get(uint32_t id)
            {
                const uint32_t index = (id & 0xFFFFFu) - 1;
                if (id == 0 || index >= Entries.size() || !Entries[index].Alive || Entries[index].Generation != (id >> 20))
                    return nullptr;
                return &Entries[index].Value;
            }
            const T* Get(uint32_t id) const { return const_cast<Pool*>(this)->Get(id); }
            bool Remove(uint32_t id, T& value)
            {
                T* entry = Get(id);
                if (!entry)
                    return false;
                const uint32_t index = (id & 0xFFFFFu) - 1;
                value = *entry;
                Entries[index].Value = T();
                Entries[index].Alive = false;
                Entries[index].Generation = (Entries[index].Generation + 1) & 0xFFFu;
                if (Entries[index].Generation == 0)
                    Entries[index].Generation = 1;
                Free.push_back(index);
                return true;
            }
        };

        // Everything submitted between two frame ends uses one context: its command pool and arena are reset only after
        // its timeline value has passed. ArenaSet is the per-draw constants set over the current arena buffer.
        struct FrameContext
        {
            VkCommandPool Pool = VK_NULL_HANDLE;
            std::vector<VkCommandBuffer> Commands;
            std::vector<xgUniquePtr<VulkanCommandList>> Lists;
            uint32_t Used = 0;
            uint64_t Value = 0;
            BufferHandle Arena;
            VkDescriptorSet ArenaSet = VK_NULL_HANDLE;
            uint64_t ArenaOffset = 0;
            // Timestamp slots written this frame (queries FrameIndex * MaxTimestamps + slot) and the frame they belong to.
            uint32_t Timestamps = 0;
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
        bool PickPhysicalDevice();
        bool CreateLogicalDevice();
        bool CreateAllocator();
        bool CreateFrames();
        bool CreateTimestamps();
        bool CreateBindingModel();
        bool Check(VkResult result, const char* what) const;
        void SetObjectName(VkObjectType type, uint64_t handle, const char* name);

        uint64_t SubmitCommands(VkCommandBuffer commands, VkSemaphore wait, VkSemaphore signal);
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

        VkSampler _samplers[2] = {};
        VkDescriptorSetLayout _bindlessLayout = VK_NULL_HANDLE;
        VkDescriptorSetLayout _constantsLayout = VK_NULL_HANDLE;
        VkPipelineLayout _pipelineLayout = VK_NULL_HANDLE;
        VkDescriptorPool _bindlessPool = VK_NULL_HANDLE;
        VkDescriptorPool _constantsPool = VK_NULL_HANDLE;
        VkDescriptorSet _bindlessSet = VK_NULL_HANDLE;
        std::vector<uint32_t> _freeBindless;
        std::vector<uint32_t> _freeStorage;
        uint32_t _bindlessCount = 0;

        Pool<Buffer> _buffers;
        Pool<Texture> _textures;
        Pool<Heap> _heaps;
        Pool<Pipeline> _pipelines;
        Pool<Surface> _surfaces;
    };

}
