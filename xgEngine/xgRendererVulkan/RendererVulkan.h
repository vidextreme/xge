// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include "xgRenderer.h"
#include "volk.h"
#include <memory>
#include <utility>
#include <vector>

namespace xg {

    // A named debug-utils label (RenderDoc, Nsight) around the commands recorded while it lives.
    class GpuLabel
    {
    public:
        GpuLabel(VkCommandBuffer commands, bool enabled, const char* format, ...);
        ~GpuLabel();
        GpuLabel(const GpuLabel&) = delete;
        GpuLabel& operator=(const GpuLabel&) = delete;

    private:
        VkCommandBuffer _commands;
        bool _enabled;
    };

    class RendererVulkan : public Renderer {
    public:
        RendererVulkan() = default;
        ~RendererVulkan() override;

        bool Initialize(Window& window);

        void Render() override;
        void* GetNativeHandle() const override;

        uint64_t CreateUITexture(int32_t width, int32_t height, const void* rgba) override;
        void UpdateUITexture(uint64_t id, int32_t x, int32_t y, int32_t width, int32_t height, const void* rgba, int32_t pitch) override;
        void DestroyUITexture(uint64_t id) override;
        void SubmitUI(const UIDrawList* list) override;
        void SetClearColor(const Color& color) override;

        uint64_t CreateRenderView(int32_t width, int32_t height) override;
        bool ResizeRenderView(uint64_t id, int32_t width, int32_t height) override;
        void DestroyRenderView(uint64_t id) override;
        void SetRenderViewCamera(uint64_t id, const RenderViewCamera* camera) override;

        bool SupportsTextureFormat(TextureFormat format) const override;
        uint64_t CreateTexture(const TextureDesc* desc, const TextureMip* mips) override;
        void DestroyTexture(uint64_t id) override;
        void SetRenderViewTexture(uint64_t viewId, uint64_t textureId, RenderViewTextureMode mode) override;
        uint64_t CreateMesh(const MeshDesc* desc) override;
        void DestroyMesh(uint64_t id) override;
        void SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count) override;
        ShaderFormat GetShaderFormat() const override { return ShaderFormat::SPIRV; }
        uint64_t CreateShader(const ShaderDesc* desc) override;
        void DestroyShader(uint64_t id) override;
        uint64_t CreateMaterial(const MaterialDesc* desc) override;
        bool UpdateMaterial(uint64_t id, const MaterialDesc* desc) override;
        void DestroyMaterial(uint64_t id) override;
        void SetSceneDraws(const SceneDraw* draws, uint32_t count) override;
        void SetRenderViewMaterialDraws(uint64_t viewId, const SceneDraw* draws, uint32_t count) override;
        void SetRenderViewFlags(uint64_t viewId, RenderViewFlags flags) override;
        void SetRenderViewProjection(uint64_t viewId, float orthographicSize) override;
        bool ReadRenderView(uint64_t viewId, void* rgba, uint64_t capacity) override;

        bool SupportsSurfaces() const override { return !_failed; }
        uint64_t CreateUISurface(Window& window) override;
        void DestroyUISurface(uint64_t surface) override;
        void SubmitUISurface(uint64_t surface, const UIDrawList* list) override;

    private:
        struct Buffer
        {
            VkBuffer Handle = VK_NULL_HANDLE;
            VkDeviceMemory Memory = VK_NULL_HANDLE;
            void* Mapped = nullptr;
            VkDeviceSize Size = 0;
        };

        struct Image
        {
            VkImage Handle = VK_NULL_HANDLE;
            VkDeviceMemory Memory = VK_NULL_HANDLE;
            VkImageView View = VK_NULL_HANDLE;
            // Render view color only: the sRGB attachment view (View is the UNORM view the UI samples).
            VkImageView TargetView = VK_NULL_HANDLE;
        };

        // Texture ids index _textures; Set indexes _textureSets and is replaced (the old set retired) when a render view
        // resizes, so frames in flight keep reading valid descriptors.
        struct UITexture
        {
            Image Target;
            uint32_t Set = UINT32_MAX;
            int32_t Width = 0;
            int32_t Height = 0;
            // Created by CreateTexture (any format, mips): not updatable with UpdateUITexture.
            bool Sampled = false;
        };

        static constexpr uint32_t FrameCount = 2;
        static constexpr uint32_t AcquireSlots = FrameCount + 1;

        // An acquire semaphore and the timeline value of the submit that waited on it; reused only after that value.
        struct AcquireSlot
        {
            VkSemaphore Semaphore = VK_NULL_HANDLE;
            uint64_t Value = 0;
        };

        // One swapchain-backed presentation target: the main window, or a secondary editor viewport window.
        struct Surface
        {
            uint64_t Id = 0;
            HWND Hwnd = nullptr;
            bool Immediate = false;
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
            uint32_t ImageIndex = 0;
            bool Stale = false;
            std::vector<UIVertex> Vertices;
            std::vector<uint16_t> Indices;
            std::vector<UIDrawCommand> Commands;
            float Display[4] = {};
            float Scale[2] = { 1.0f, 1.0f };
            bool Skip = false;
        };

        struct RenderView
        {
            uint64_t Id = 0;
            Image Depth;
            uint32_t Width = 0;
            uint32_t Height = 0;
            RenderViewCamera Camera = {};
            uint64_t Texture = 0;
            RenderViewTextureMode Mode = RenderViewTextureMode::Color;
            std::vector<RenderViewDraw> Draws;
            std::vector<SceneDraw> MaterialDraws;
            RenderViewFlags Flags = RenderViewFlags::None;
            float OrthographicSize = 0.0f;
        };

        struct GpuShader
        {
            VkPipeline Pipeline = VK_NULL_HANDLE;
        };

        // One copy per frame context: XGMaterial UBO (Constants, mapped) + textures t0..t3. A frame only writes its own
        // copy, after its fence, so updates never touch what a frame in flight reads. Views caches the image views written
        // into the set, so RefreshMaterialSets rewrites it only when a texture changed or was destroyed.
        struct MaterialFrame
        {
            Buffer Constants;
            VkDescriptorSet Set = VK_NULL_HANDLE;
            VkImageView Views[MaterialTextureSlots] = {};
            bool Dirty = true;
        };

        struct GpuMaterial
        {
            bool Alive = false;
            uint64_t Shader = 0;
            uint64_t Textures[MaterialTextureSlots] = {};
            float Params[MaterialParamFloats] = {};
            MaterialFrame Frames[FrameCount];
        };

        // Linear per-frame upload memory (UI geometry, small staging copies), reset when the frame's timeline value
        // comes back. Grows by retiring the old buffer.
        struct ArenaSlice
        {
            uint8_t* Cpu = nullptr;
            VkBuffer Handle = VK_NULL_HANDLE;
            VkDeviceSize Offset = 0;
        };

        // Everything submitted between two frame ends uses one context: its command pool and arena are reset only
        // after its timeline value has passed.
        struct FrameContext
        {
            VkCommandPool Pool = VK_NULL_HANDLE;
            std::vector<VkCommandBuffer> Commands;
            uint32_t Used = 0;
            uint64_t Value = 0;
            Buffer Arena;
            VkDeviceSize ArenaOffset = 0;
        };

        struct RetiredObject
        {
            uint64_t Value = 0;
            Buffer RetiredBuffer;
            Image RetiredImage;
            VkPipeline Pipeline = VK_NULL_HANDLE;
            VkDescriptorSet MaterialSet = VK_NULL_HANDLE;
            uint32_t TextureSet = UINT32_MAX;
        };

        struct GpuMesh
        {
            Buffer Vertices;
            Buffer Indices;
            uint32_t IndexCount = 0;
            VkIndexType IndexType = VK_INDEX_TYPE_UINT16;
        };

        bool CreateInstance();
        bool PickPhysicalDevice();
        bool CreateDevice();
        bool CreateCommandObjects();
        bool CreateUIPipelineObjects();
        VkPipeline GetUIPipeline(VkFormat format);
        bool CreateSurface(Surface& surface);
        bool CreateSwapchain(Surface& surface);
        void DestroySwapchainViews(Surface& surface);
        void DestroySurface(Surface& surface);
        bool ResizeIfNeeded(Surface& surface, bool& skipFrame);
        bool DrawSurface(Surface& surface, bool withRenderViews);
        void RecordSurface(Surface& surface);
        void RecordUI(Surface& surface);
        void StoreDrawList(Surface& surface, const UIDrawList* list);
        Surface* FindSurface(uint64_t id);

        uint64_t Submit(VkCommandBuffer commands, VkSemaphore wait, VkSemaphore signal);
        uint64_t Signal();
        bool WaitForValue(uint64_t value);
        bool WaitForGPU();
        void BeginFrame();
        void EndFrame();
        void ReleaseRetired(bool all = false);
        void DestroyRetired(RetiredObject& object);
        void RetireBuffer(Buffer& buffer);
        void RetireImage(Image& image);
        void RetirePipeline(VkPipeline pipeline);
        void RetireTextureSet(uint32_t set);
        void RetireMaterialSet(VkDescriptorSet set);
        uint32_t AllocateTextureSet();
        VkDescriptorSet TextureSet(uint64_t id);
        VkCommandBuffer AcquireCommandBuffer();
        VkCommandBuffer UploadCommands();
        bool FlushUploads();
        bool AllocateFrame(VkDeviceSize size, VkDeviceSize alignment, ArenaSlice& slice);
        bool AllocateStaging(VkDeviceSize size, VkDeviceSize alignment, ArenaSlice& slice);
        bool CreateStaticBuffer(const void* data, VkDeviceSize size, VkBufferUsageFlags usage, const char* name, Buffer& buffer);
        void SetObjectName(VkObjectType type, uint64_t handle, const char* name);
        void LogFrameStats(double cpuMs);

        bool CreateBuffer(VkDeviceSize size, VkBufferUsageFlags usage, Buffer& buffer, bool hostVisible = true);
        void DestroyBuffer(Buffer& buffer);
        bool CreateImage(uint32_t width, uint32_t height, VkFormat format, VkImageUsageFlags usage, VkImageAspectFlags aspect, Image& image,
            uint32_t mipLevels = 1, VkImageCreateFlags flags = 0);
        void DestroyImage(Image& image);
        bool FindMemoryType(uint32_t typeBits, VkMemoryPropertyFlags properties, uint32_t& index) const;
        void UploadTextureRegion(VkImage image, int32_t x, int32_t y, int32_t width, int32_t height,
            const void* rgba, int32_t pitch, bool firstUpload);
        void WriteTextureDescriptor(uint32_t set, VkImageView view);
        VkShaderModule CreateShaderModule(const uint32_t* code, size_t size);
        UITexture* FindTexture(uint64_t id);
        bool Check(VkResult result, const char* what);

        bool CreateScenePipeline();
        bool CreateTexturedPipeline();
        bool CreateLitPipeline();
        bool BuildMeshPipeline(VkPipelineLayout layout, VkShaderModule vertexShader, VkShaderModule pixelShader, VkPipeline& pipeline, const char* what);
        bool CreateSurfaceLayout();
        GpuMesh* FindMesh(uint64_t id);
        GpuShader* FindShader(uint64_t id);
        GpuMaterial* FindMaterial(uint64_t id);
        void WriteMaterial(GpuMaterial& material, const MaterialDesc& desc);
        void RefreshMaterialSets();
        bool CreateMaterialFrames(GpuMaterial& material);
        void RecordLitMesh(const GpuMesh& mesh, VkPipelineLayout layout, const float* world, const float* viewProjection);
        void RecordSceneDraws(const std::vector<SceneDraw>& draws, const float* viewProjection, bool skipEditorHidden);
        bool CreateRenderViewTargets(RenderView& view, uint32_t width, uint32_t height);
        void RecordRenderViews();
        RenderView* FindRenderView(uint64_t id);

        static constexpr uint32_t MaxTextures = 512;
        static constexpr uint32_t TextureSets = 1024;
        static constexpr VkDeviceSize StagingArenaLimit = 4ull << 20;
        static constexpr uint32_t MaxRenderViews = 16;
        static constexpr VkFormat UITextureFormat = VK_FORMAT_R8G8B8A8_UNORM;
        // Render views write linear color through an sRGB view of their UNORM color image.
        static constexpr VkFormat ViewColorTarget = VK_FORMAT_R8G8B8A8_SRGB;
        static constexpr VkFormat DepthFormat = VK_FORMAT_D32_SFLOAT;

        Surface _main;
        std::vector<std::unique_ptr<Surface>> _surfaces;
        uint64_t _nextSurfaceId = 1;

        VkInstance _instance = VK_NULL_HANDLE;
        VkDebugUtilsMessengerEXT _debugMessenger = VK_NULL_HANDLE;
        VkPhysicalDevice _physicalDevice = VK_NULL_HANDLE;
        VkPhysicalDeviceMemoryProperties _memoryProperties = {};
        uint32_t _queueFamily = 0;
        VkDevice _device = VK_NULL_HANDLE;
        VkQueue _queue = VK_NULL_HANDLE;
        VkCommandBuffer _frameCommands = VK_NULL_HANDLE;
        VkCommandBuffer _uploadCommands = VK_NULL_HANDLE;
        VkSemaphore _timeline = VK_NULL_HANDLE;
        uint64_t _nextValue = 1;
        FrameContext _frames[FrameCount];
        uint32_t _frame = 0;
        std::vector<RetiredObject> _retired;
        std::vector<uint32_t> _freeTextureSets;
        bool _debugUtils = false;

        bool _statsEnabled = false;
        uint64_t _statsFrames = 0;
        double _statsCpuMs = 0.0;
        double _statsWaitMs = 0.0;
        double _lastWaitMs = 0.0;

        float _clearColor[4] = { 0.1f, 0.2f, 0.4f, 1.0f };
        bool _failed = false;
        bool _supportsBC = false;

        VkSampler _sampler = VK_NULL_HANDLE;
        VkDescriptorSetLayout _uiSetLayout = VK_NULL_HANDLE;
        VkPipelineLayout _uiPipelineLayout = VK_NULL_HANDLE;
        VkShaderModule _uiVertexShader = VK_NULL_HANDLE;
        VkShaderModule _uiPixelShader = VK_NULL_HANDLE;
        std::vector<std::pair<VkFormat, VkPipeline>> _uiPipelines;
        VkDescriptorPool _descriptorPool = VK_NULL_HANDLE;
        std::vector<VkDescriptorSet> _textureSets;
        std::vector<UITexture> _textures;
        std::vector<uint32_t> _freeTextureSlots;

        std::vector<RenderView> _renderViews;
        VkPipelineLayout _scenePipelineLayout = VK_NULL_HANDLE;
        VkPipeline _sceneLinePipeline = VK_NULL_HANDLE;
        Buffer _sceneVertexBuffer;
        uint32_t _sceneLineVertexCount = 0;
        VkPipelineLayout _texturedPipelineLayout = VK_NULL_HANDLE;
        VkPipeline _texturedPipeline = VK_NULL_HANDLE;
        Buffer _cubeVertexBuffer;
        uint32_t _cubeVertexCount = 0;
        uint64_t _whiteTexture = 0;
        VkPipelineLayout _litPipelineLayout = VK_NULL_HANDLE;
        VkPipeline _litPipeline = VK_NULL_HANDLE;
        std::vector<GpuMesh> _meshes;
        std::vector<uint32_t> _freeMeshes;

        static constexpr uint32_t MaterialSets = 256;
        // Surface shaders: push constants (128 bytes), set 0 = XGMaterial UBO, t0..t3 and a wrapping sampler.
        VkSampler _surfaceSampler = VK_NULL_HANDLE;
        VkDescriptorSetLayout _surfaceSetLayout = VK_NULL_HANDLE;
        VkPipelineLayout _surfacePipelineLayout = VK_NULL_HANDLE;
        VkDescriptorPool _materialPool = VK_NULL_HANDLE;
        std::vector<GpuShader> _shaders;
        std::vector<uint32_t> _freeShaders;
        std::vector<GpuMaterial> _materials;
        std::vector<uint32_t> _freeMaterials;
        std::vector<SceneDraw> _sceneDraws;
    };

}
