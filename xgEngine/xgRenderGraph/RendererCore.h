// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// xg::Renderer over the RHI and the render graph. A backend DLL creates its rhi::Device and hands it here. Every frame
// builds a graph per surface from the render pipeline (views first, then the UI), compiles it (reusing the previous
// plan when its structure is unchanged) and executes it.
#pragma once
#include "features/ExternalFeatures.h"
#include "features/RenderResources.h"
#include "graph/GraphExecutor.h"
#include "graph/ReadbackStore.h"
#include "graph/RenderPipeline.h"
#include "scene/GpuScene.h"
#include "xgJobs.h"
#include "xgLog.h"
#include "xgPointers.h"
#include <atomic>
#include <string>
#include <vector>

namespace xg {

    // Set through the renderer DLL's optional exports before XG_CreateRenderer: the folder the driver's pipeline cache
    // is kept in (UTF-8; empty = not kept) and the engine's job system (material pipelines compile on its workers).
    void SetRendererCacheFolder(const char* folder);
    void SetRendererJobSystem(JobSystem* jobs);
    // Whether the renderer may draw with the processor when there's no graphics card it can use. On by default.
    void SetRendererSoftware(bool allowed);

    class RendererCore : public Renderer {
    public:
        // name: the log prefix ("RendererVulkan").
        RendererCore(xgUniquePtr<rhi::Device> device, const char* name);
        ~RendererCore() override;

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
        uint64_t CreateMeshWithMeshlets(const MeshDesc* desc, const MeshletsDesc* meshlets) override;
        void DestroyMesh(uint64_t id) override;
        void SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count) override;
        ShaderFormat GetShaderFormat() const override;
        uint64_t CreateShader(const ShaderDesc* desc) override;
        void DestroyShader(uint64_t id) override;
        uint64_t CreateMaterial(const MaterialDesc* desc) override;
        bool UpdateMaterial(uint64_t id, const MaterialDesc* desc) override;
        void DestroyMaterial(uint64_t id) override;
        void SetSceneDraws(const SceneDraw* draws, uint32_t count) override;
        void UpdateSceneDraws(const uint32_t* slots, const SceneDraw* draws, uint32_t count, uint32_t total) override;
        void SetRenderViewMaterialDraws(uint64_t viewId, const SceneDraw* draws, uint32_t count) override;
        void SetRenderViewFlags(uint64_t viewId, RenderViewFlags flags) override;
        void SetRenderViewProjection(uint64_t viewId, float orthographicSize) override;
        void SetSceneLights(const SceneLight* lights, uint32_t count) override;
        void SubmitDebugDraw(const DebugLine* lines, uint32_t count) override;
        bool GetRenderStats(RenderStats* stats) const override;
        void SetSceneCameras(const SceneCamera* cameras, uint32_t count) override;
        uint64_t CreateSurfaceShader(const SurfaceShaderDesc* desc) override;
        void SetSceneEnvironment(const SceneEnvironment* environment) override;
        uint64_t CreateRenderWorld() override;
        void DestroyRenderWorld(uint64_t world) override;
        void SetRenderWorldDraws(uint64_t world, const SceneDraw* draws, uint32_t count) override;
        void SetRenderWorldLights(uint64_t world, const SceneLight* lights, uint32_t count) override;
        void SetRenderWorldEnvironment(uint64_t world, const SceneEnvironment* environment) override;
        void SetRenderViewWorld(uint64_t viewId, uint64_t world) override;
        bool ReadRenderView(uint64_t viewId, void* rgba, uint64_t capacity) override;
        uint64_t RegisterRenderFeatureType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc) override;
        void UnregisterRenderFeatureType(uint64_t type) override;
        uint64_t FindRenderFeatureType(const char* id) const override;
        uint32_t GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const override;
        bool GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const override;
        uint64_t AddRenderFeature(uint32_t owner, uint64_t type, const XG_RenderFeatureDesc* desc) override;
        void RemoveRenderFeature(uint64_t feature) override;
        void SetRenderFeatureEnabled(uint64_t feature, bool enabled) override;
        int32_t GetRenderFeatureState(uint64_t feature) const override;
        uint32_t UnregisterRenderFeatures(uint32_t owner) override;
        bool GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const override;
        uint64_t GetRenderFeatureType(uint64_t feature) const override;
        uint32_t GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const override;
        bool SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size) override;
        uint32_t GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const override;
        uint32_t GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const override;
        uint32_t GetRenderQualityTier() const override;
        void SetRenderQualityTier(uint32_t tier) override;
        uint32_t GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const override;
        uint64_t CreateRenderTarget(const RenderTargetDesc* desc) override;
        void SetRenderTargetCamera(uint64_t id, uint64_t cameraActor) override;
        uint64_t CreateRenderMood(const RenderMoodDesc* desc) override;
        void DestroyRenderMood(uint64_t mood) override;
        void SetSceneMoodZones(const SceneMoodZone* zones, uint32_t count) override;
        uint32_t GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const override;
        bool SetRenderBasePipeline(uint32_t viewKinds, const char* base) override;
        const char* GetRenderBasePipeline(uint32_t index) const override;
        uint32_t GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const override;
        const char* GetRenderBasePipelineOf(uint32_t viewKind) const override;
        void SetRenderViewStage(uint64_t viewId, uint64_t feature, uint32_t mode) override;
        bool GetFrameSnapshot(FrameSnapshotInfo* info, FramePassInfo* passes, uint32_t passCapacity, FrameResourceInfo* resources,
            uint32_t resourceCapacity, FrameAccessInfo* accesses, uint32_t accessCapacity) override;
        void SetPipelineBudget(uint32_t budget) override;
        void SetFrameInspect(const FrameInspectDesc* desc) override;
        bool GetFrameInspect(FrameInspectInfo* info) override;
        void SetRenderViewDebug(uint64_t viewId, const RenderViewDebug* debug) override;
        bool GetRenderViewHistogram(uint64_t viewId, RenderViewHistogram* histogram) override;
        const char* GetLabel() const override { return _label.c_str(); }
        void SetRenderScale(float scale) override;
        void SetLightShadowAtlas(uint32_t size) override;
        void SetSoftShadows(uint32_t way) override;
        void SetAntiAliasing(uint32_t way) override;
        void SetFrameTime(float seconds) override;
        void SetRenderViewTonemap(uint32_t viewKinds, int32_t curve) override;
        uint64_t GetRenderMoodAt(const char* type, const char* setting, const float* position) const override;
        uint32_t GetRenderViewDensity(uint64_t viewId, RenderViewDensity* info, RenderViewDensityItem* items, uint32_t capacity) override;
        void SetRenderViewUI(uint64_t viewId, const UIRenderList* list) override;
        uint32_t GetRenderViews(RenderViewSize* views, uint32_t capacity) const override;
        void SetUISurface(uint64_t id, const UIRenderList* list, const UISurfacePlace* place) override;
        float GetRenderScale() const override;

        bool SupportsSurfaces() const override { return !_failed; }
        uint64_t CreateUISurface(Window& window) override;
        void DestroyUISurface(uint64_t surface) override;
        void SubmitUISurface(uint64_t surface, const UIDrawList* list) override;

    private:
        bool CreateBuiltinPipelines();
        rhi::PipelineHandle CreateShadowPipeline(rhi::ShaderBytecode vs, const char* name);
        void CreateMeshletPipelines(const rhi::GraphicsPipelineDesc& lit);
        // Checks a mesh's meshlets and puts them in a GPU buffer: false when they don't fit the mesh.
        bool CreateMeshlets(const MeshDesc& desc, const MeshletsDesc& meshlets, RenderMesh& mesh);
        rhi::ShaderBytecode Bytecode(const void* dxil, uint64_t dxilSize, const uint32_t* spirv, uint64_t spirvSize) const;
        bool CreateStaticBuffer(const void* data, uint64_t size, rhi::BufferUsage usage, rhi::BufferState state, const char* name, rhi::BufferHandle& buffer);
        bool UploadTexture(rhi::TextureHandle texture, const TextureMip* mips, uint32_t mipCount, uint32_t width, uint32_t height, bool firstUpload);

        bool DrawSurface(UISurfaceState& surface, bool withRenderViews);
        bool BuildAndExecute(UISurfaceState& surface, rhi::CommandList& commands, std::vector<rhi::CommandList*>& lists, rhi::Format format, uint32_t width,
            uint32_t height, bool withRenderViews);
        void UpdateHistory(RenderViewState& view);
        // False for a render texture without its camera this frame.
        bool ResolveViewCamera(RenderViewState& view) const;
        // The view's camera and, with one, the environment it is drawn with.
        bool ResolveView(RenderViewState& view) const;
        // Which render textures render this frame and what each view reads (before the views are set up).
        void PlanRenderTargets();
        void SetupView(size_t index, rg::RenderGraph& graph, FrameData& frame);
        void StoreDrawList(UISurfaceState& surface, const UIDrawList* list);
        UISurfaceState* FindSurface(uint64_t id);
        bool CreateRenderViewTargets(RenderViewState& view, uint32_t width, uint32_t height);
        // Creates the view's targets for its shown size and the render scale, unless it has them.
        bool FitRenderView(RenderViewState& view);
        // Whether a KeepUnchanged view can show its last picture this frame.
        bool KeepsPicture(RenderViewState& view);
        void LogFrameStats(double cpuMs);
        void LogTransientHeaps();
        // Every world's and view's GpuScene, before the frame records its draws.
        void UpdateInstances();
        void ReplaceDraws(std::vector<SceneDraw>& list, DrawChanges& changes, const SceneDraw* draws, uint32_t count);
        void UpdateLastStats(double cpuMs);
        void CaptureFrame(const rg::RenderGraph& graph);
        void ResolveTimestamps();
        // The resource viewer's passes, added to the compiled main window graph (which is compiled again); false when
        // nothing was added.
        bool AddInspectPasses(rg::RenderGraph& graph);
        void ReleaseInspect();

        // A material shader's pipelines compiling on a worker (copies of its bytecode in, handles out).
        struct PipelineJob
        {
            RendererCore* Core = nullptr;
            uint32_t Slot = 0;
            uint32_t Ticket = 0;
            ShaderPassTags Tags = ShaderPassTags::Default;
            std::vector<uint8_t> VS;
            std::vector<uint8_t> PS;
            std::vector<uint8_t> ShadowVS;
            std::vector<uint8_t> GBufferPS;
            // The shader's pipelines for meshes drawn by meshlet (VS: the engine's, without vertex input).
            bool Meshlet = false;
            // Only the forward pipeline, as edges (RenderShader::Edges).
            bool Edges = false;
            rhi::PipelineHandle Forward;
            rhi::PipelineHandle Shadow;
            rhi::PipelineHandle GBuffer;
            double Ms = 0.0;
            JobHandle Handle = 0;
            std::atomic<bool> Done = false;
        };

        rhi::PipelineHandle CreatePipeline(rg::PipelineSource source, const rhi::GraphicsPipelineDesc& desc);
        static void RunPipelineJob(void* user);
        void CompileSurface(PipelineJob& job);
        // Starts the meshlet pipelines of the shaders that need them.
        void RequestMeshletPipelines();
        void InstallMeshletPipelines(PipelineJob& job, RenderShader& shader);
        // Starts the edge pipelines of the material shaders while a view shows RenderViewDebugMode::LitEdges.
        void RequestEdgePipelines();
        // Runs job on a worker, or here without one.
        void StartPipelineJob(xgUniquePtr<PipelineJob> job);
        void InstallPipelines(PipelineJob& job);
        void CollectPipelines();
        void WaitPipelines();
        void WaitPreviewPipelines();
        void ReleaseShaderPipelines(RenderShader& shader);
        void LogPipelineVariants(xg::MessageType type);
        void LoadPipelineCache();
        void SavePipelineCache();

        // One main window frame: its graph, recorded at execute time, and the timestamp slots it wrote.
        struct FrameCapture
        {
            uint64_t DeviceFrame = UINT64_MAX;
            FrameSnapshotInfo Info = {};
            std::vector<FramePassInfo> Passes;
            std::vector<FrameResourceInfo> Resources;
            std::vector<FrameAccessInfo> Accesses;
            std::vector<uint32_t> Slots;
        };

        // The main window's first and last timestamp slot in a device frame (RenderStats::GpuMs).
        struct MainTimestamps
        {
            uint64_t DeviceFrame = UINT64_MAX;
            uint32_t First = UINT32_MAX;
            uint32_t Last = UINT32_MAX;
        };

        // The Frame panel's resource viewer.
        struct InspectState
        {
            FrameInspectDesc Desc = {};
            // The RenderStats frame SetFrameInspect was last called in (0: never).
            uint64_t Asked = 0;
            bool StatsWanted = false;
            FrameInspectState State = FrameInspectState::None;
            uint64_t TextureId = 0;
            rhi::TextureHandle Texture;
            uint32_t Width = 0;
            uint32_t Height = 0;
            rhi::Format SourceFormat = rhi::Format::Unknown;
            uint64_t StatsFrame = 0;
            float Min[4] = {};
            float Max[4] = {};
        };

        static constexpr uint32_t CaptureRing = rhi::FramesInFlight + 2;
        static constexpr uint64_t InspectProbeKey = 0x7853504543540001ull;
        static constexpr uint64_t InspectStatsKey = 0x7853504543540002ull;
        static constexpr uint64_t SnapshotKeepFrames = 120;

        static constexpr uint32_t MaxTextures = 512;
        static constexpr uint32_t MaxRenderViews = 16;
        static constexpr uint32_t MaxRenderTargets = 32;

        xgUniquePtr<rhi::Device> _device;
        const char* _name;
        std::string _label;
        float _renderScale = 0.0f;
        // Changes with every mesh, texture, shader, material, tier and base pipeline (ViewFingerprint).
        uint64_t _resourceVersion = 0;
        bool _failed = false;

        RenderResources _resources;
        // The base pipelines: the forward one also runs the frame-scoped features; each view kind runs _viewBases[kind].
        rg::RenderPipeline _pipeline{ "xg.Forward" };
        rg::RenderPipeline _deferred{ "xg.Deferred" };
        // Render textures that show only UI.
        rg::RenderPipeline _screens{ "xg.UI" };
        uint8_t _viewBases[4] = {};
        ExternalFeatures _external;
        // The Tonemap curve the pipeline of each view kind sets (-1: none).
        int32_t _tonemaps[4] = { -1, -1, -1, -1 };
        xgUniquePtr<rg::GraphExecutor> _executor;
        xgUniquePtr<rg::HistoryStore> _history;
        xgUniquePtr<EyeAdaptationStore> _eyeAdaptation;
        xgUniquePtr<rg::CullBufferStore> _cullBuffers;
        xgUniquePtr<rg::ShadowAtlas> _lightShadows;
        xgUniquePtr<rg::SunShadows> _sunShadows;
        // XG_RENDER_LIGHT_SHADOWS is set: SetLightShadowAtlas does nothing.
        bool _lightShadowsFixed = false;
        // What ByQualityTier comes to depends on the tier. Fixed: XG_RENDER_SOFT_SHADOWS (a SoftShadows number) is set.
        void ResolveSoftShadows();
        SoftShadows _softShadows = SoftShadows::ByQualityTier;
        bool _softShadowsFixed = false;
        // Like the soft shadows: XG_RENDER_ANTI_ALIASING fixes it.
        void ResolveAntiAliasing();
        bool CreateSmaaTables();
        AntiAliasing _antiAliasing = AntiAliasing::ByQualityTier;
        bool _antiAliasingFixed = false;
        xgUniquePtr<rg::ReadbackStore> _readbacks;
        rg::Blackboard _frameBoard;
        std::vector<rg::Blackboard> _viewBoards;
        rg::RenderGraph _readbackGraph;

        UISurfaceState _main;
        std::vector<xgUniquePtr<UISurfaceState>> _surfaces;
        uint64_t _nextSurfaceId = 1;
        std::vector<uint32_t> _freeTextureSlots;
        std::vector<uint32_t> _freeMeshes;
        std::vector<uint32_t> _freeShaders;
        std::vector<uint32_t> _freeMaterials;
        std::vector<uint32_t> _freeWorlds;

        bool _statsEnabled = false;
        bool _dumpGraphs = false;
        uint64_t _loggedHeapBytes = 0;
        bool _reportedGraphError = false;
        uint64_t _statsFrames = 0;
        double _statsCpuMs = 0.0;
        double _statsWaitMs = 0.0;
        double _statsGpuMs = 0.0;
        RenderStats _lastStats = {};
        uint64_t _renderedFrames = 0;
        uint32_t _targetsRendered = 0;
        uint32_t _targetsSkipped = 0;

        FrameCapture _captures[CaptureRing];
        FrameCapture _snapshot;
        bool _snapshotReady = false;
        // The RenderStats frame GetFrameSnapshot was last called in (0: never).
        mutable uint64_t _snapshotAsked = 0;
        MainTimestamps _mainTimestamps[CaptureRing];
        float _lastGpuMs = 0.0f;
        // The main window graph's last Execute (recording chunks and threads).
        rg::ExecuteStats _mainExecute;
        // Recording across the frames LogFrameStats averages.
        double _statsRecordMs = 0.0;
        InspectState _inspect;

        static constexpr uint32_t DefaultPipelineBudget = 512;
        // Shorter draw lists are culled on the CPU (XG_RENDER_GPU_CULLING_MIN).
        static constexpr uint32_t GpuCullThreshold = 256;
        // The edge of the light shadow atlas in texels (64 MB; XG_RENDER_LIGHT_SHADOWS=<edge>, 0: none).
        static constexpr uint32_t LightShadowSize = 4096;
        // Meshes under this many meshlets, and views with fewer triangles of larger ones, are faster drawn whole.
        static constexpr uint32_t MeshletMinCount = 96;
        static constexpr uint32_t MeshletMinTriangles = 3000000;
        static constexpr uint32_t MeshletMaxIndexMB = 256;
        // Frames without a pipeline compile before new pipelines are written to the cache file.
        static constexpr uint32_t PipelineCacheSaveFrames = 300;
        JobSystem* _jobs = nullptr;
        bool _syncPipelines = false;
        std::vector<xgUniquePtr<PipelineJob>> _pipelineJobs;
        uint32_t _nextTicket = 1;
        uint32_t _compiledPipelines = 0;
        double _compileMs = 0.0;
        std::string _pipelineCacheFile;
        uint32_t _savedCacheMisses = 0;
        uint32_t _quietFrames = 0;
    };

}
