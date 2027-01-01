// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Render scene data shared by the engine, native modules and managed code: the "xg.Camera" and "xg.Environment" pool
// layouts, debug draw records and frame statistics. xgReflectGen generates the managed mirrors (xgSharedKit.Managed/
// Generated/xgRenderScene.generated.cs) from the XG_ENUM and XG_SERIALIZABLE(managed) marks; their sizes are checked at
// startup through XG_RenderSizeOf.
#pragma once
#include <cstdint>
#include "xgComponentData.h"
#include "xgRenderPass.h"
#include "xgResources.h"

namespace xg
{
    XG_ENUM(flags)
    enum class CameraFlags : uint32_t
    {
        None = 0,
        // A candidate for the main camera (the Game view uses the main camera with the highest priority).
        Main = 1u << 0,
        // The editor draws the camera's frustum in the Scene view.
        ShowFrustum = 1u << 1,
    };

    XG_ENUM()
    enum class CameraProjection : uint32_t
    {
        Perspective = 0,
        Orthographic = 1,
    };

    XG_ENUM()
    enum class CameraFovAxis : uint32_t
    {
        Vertical = 0,
        Horizontal = 1,
    };

    XG_ENUM()
    enum class CameraClear : uint32_t
    {
        Color = 0,
        // Clears to the environment's sky colour.
        Skybox = 1,
        None = 2,
    };

    // GameView: the camera can be the main camera (the Game view). RenderTexture: it renders into TargetTexture (a render
    // texture asset) and is never the main camera.
    XG_ENUM()
    enum class CameraTarget : uint32_t
    {
        GameView = 0,
        RenderTexture = 1,
    };

    // When a render texture is rendered: WhenRead in frames where a drawn material or the UI samples it, EveryFrame
    // always, Once the first frame its camera is known (then it keeps its contents).
    XG_ENUM()
    enum class RenderTextureUpdate : uint32_t
    {
        WhenRead = 0,
        EveryFrame = 1,
        Once = 2,
    };

    // Where a mood zone (xg::MoodZoneData) applies: everywhere, inside a box (Size along the actor's axes) or a sphere
    // (diameter Size.x), scaled by the actor's transform.
    XG_ENUM(former = "xg.VolumeShape")
    enum class MoodZoneShape : uint32_t
    {
        Global = 0,
        Box = 1,
        Sphere = 2,
    };

    // A mood zone in the "xg.MoodZone" pool (one per actor): its mood (a .xcl asset) overrides render feature
    // settings for cameras inside the shape, fading in over BlendDistance world units outside it. Zones apply in
    // Priority order (higher last, so it wins), each scaled by Weight. 8-byte aligned.
    XG_SERIALIZABLE(managed, key = "xg.MoodZone", former = "xg.VolumeData")
    struct MoodZoneData
    {
        XG_FIELD(type = AssetReference, asset = mood, former = Profile)
        ResourceGUID Mood;
        MoodZoneShape Shape;
        int32_t Priority;
        XG_FIELD(min = 0, max = 1)
        float Weight;
        XG_FIELD(min = 0, max = 100)
        float BlendDistance;
        // x, y, z; the fourth float pads it like the 16-byte managed Vector3.
        XG_FIELD(type = Vector3)
        float Size[4];
    };
    static_assert(sizeof(MoodZoneData) == 48, "MoodZoneData is mirrored in managed code");

    inline constexpr const char* MoodZoneDataKey = "xg.MoodZone";

    // Camera settings in the "xg.Camera" pool (one per actor). The camera looks down its actor's +Z with +Y up, from the
    // actor's world position. Background is linear RGBA. 8-byte aligned like the managed struct.
    XG_SERIALIZABLE(managed, key = "xg.Camera")
    struct CameraData
    {
        CameraFlags Flags;
        int32_t Priority;
        CameraProjection Projection;
        // Degrees, along FovAxis.
        float FieldOfView;
        CameraFovAxis FovAxis;
        // Half the view's height in world units (orthographic).
        float OrthographicSize;
        float Near;
        float Far;
        CameraClear Clear;
        XG_FIELD(type = Color)
        float Background[4];
        // The part of the target the camera draws into, in 0..1 (x, y from the top-left, width, height).
        XG_FIELD(type = Vector4)
        float Viewport[4];
        CameraTarget Target;
        // The render texture asset the camera draws into when Target is RenderTexture.
        XG_FIELD(type = AssetReference, asset = rendertexture)
        ResourceGUID TargetTexture;
        // The layers it doesn't draw, one bit each (Actor.Layer): 0 draws all. Their actors still light and cast shadows.
        uint32_t IgnoredLayers;
        XG_FIELD(hide)
        uint32_t Reserved;
    };
    static_assert(sizeof(CameraData) == 96, "CameraData is mirrored in managed code");

    inline constexpr const char* CameraDataKey = "xg.Camera";

    // The tonemap curve of the output transform (the xg.Output section of moods and pipelines). Neutral keeps colours below about 0.8
    // unchanged and rolls off the highlights; ACES is the fitted filmic curve; Reinhard is x / (1 + x); None clamps.
    XG_ENUM()
    enum class TonemapCurve : uint32_t
    {
        Neutral = 0,
        ACES = 1,
        Reinhard = 2,
        None = 3,
    };

    XG_ENUM(flags)
    enum class DebugLineFlags : uint32_t
    {
        None = 0,
        // Drawn over everything instead of being hidden by nearer geometry.
        NoDepthTest = 1u << 0,
        // Drawn only in Scene views (editor gizmos), never in Game views, render textures or the player.
        SceneOnly = 1u << 1,
    };

    // One world-space line for one frame. Color is RGBA8 in sRGB (R in the low byte), like vertex colours.
    XG_SERIALIZABLE(managed)
    struct DebugLine
    {
        XG_FIELD(suffix = XYZ)
        float From[3];
        XG_FIELD(type = Color32)
        uint32_t Color;
        XG_FIELD(suffix = XYZ)
        float To[3];
        DebugLineFlags Flags;
    };
    static_assert(sizeof(DebugLine) == 32, "DebugLine is mirrored in managed code");

    // The renderer's last completed frame. Size is set by the caller (sizeof(RenderStats)); fields are only appended.
    XG_SERIALIZABLE(managed)
    struct RenderStats
    {
        uint32_t Size;
        uint32_t Views;
        uint32_t Passes;
        uint32_t RenderPasses;
        uint32_t Barriers;
        uint32_t PooledTextures;
        uint32_t Draws;
        uint32_t Culled;
        uint32_t Lights;
        uint32_t DebugLines;
        float CpuMs;
        float FrameWaitMs;
        uint64_t Frame;
        // The scene's instances in the GPU scene buffer, and how many were uploaded this frame (only changed ones).
        uint32_t Instances;
        uint32_t InstanceUploads;
        // Render textures rendered this frame, those skipped (nothing read them, or no camera), and the GPU memory of
        // every render texture's colour target.
        uint32_t RenderTargets;
        uint32_t RenderTargetsSkipped;
        uint64_t RenderTargetBytes;
        // The main window's GPU frame time from timestamps (0 until they arrive, or without them; a few frames late) and
        // the passes its graph culled.
        float GpuMs;
        uint32_t CulledPasses;
        // Transient textures of the main window: the bytes they'd take one by one, the bytes their aliased layout takes,
        // and the aliasing heaps' total.
        uint64_t TransientBytes;
        uint64_t PlacedBytes;
        uint64_t HeapBytes;
        // The main window graph's compile cache.
        uint64_t CacheHits;
        uint64_t CacheMisses;
        uint32_t CachedGraphs;
        uint32_t TransientTextures;
        // Live pipeline variants by source: material shaders (forward, G-buffer and shadow pipelines), pass shaders
        // (fullscreen and compute) and the renderer's own; the project's budget (0 = none) for their total.
        uint32_t SurfacePipelines;
        uint32_t PassPipelines;
        uint32_t BuiltinPipelines;
        uint32_t PipelineBudget;
        // Material shaders whose pipelines are compiling on workers, pipelines the driver's cache served and the ones it
        // compiled since start, and the workers' compile time so far.
        uint32_t PipelinesCompiling;
        uint32_t PipelineCacheHits;
        uint32_t PipelineCacheMisses;
        float PipelineCompileMs;
        // How the main window's passes were recorded: the command lists (chunks) and the threads that recorded them,
        // main-thread passes encoded on the render thread for replay, and the CPU time of recording (preparing,
        // encoding and every chunk, wall clock).
        uint32_t RecordChunks;
        uint32_t RecordThreads;
        uint32_t EncodedPasses;
        float RecordMs;
        // Mesh draw calls of every view (scene, material, G-buffer, shadow and object draws) and the mesh instances they
        // drew: instancing merges draws that share pipeline, material and mesh, so DrawCalls <= DrawInstances.
        uint32_t DrawCalls;
        uint32_t DrawInstances;
        // Draw lists culled on the GPU (one per list and camera; the others are culled on the CPU) and the instances they
        // tested. Their part of Draws, Culled and DrawInstances is a few frames late.
        uint32_t GpuCulledLists;
        uint32_t GpuTested;
        // Those of Culled that were in view but hidden behind other meshes (occlusion culling, GPU lists only).
        uint32_t Occluded;
        uint32_t Reserved;
        // Detailed meshes drawn by meshlet: their triangles in view, and those drawn, a few frames late.
        uint64_t MeshletTriangles;
        uint64_t MeshletTrianglesDrawn;
        // The shadow maps of point and spot lights: the lights that cast in some view, their tiles, the tiles that had to be
        // drawn, the atlas' edge in texels (0: turned off), the texels its tiles cover and its memory (0 while no light casts).
        uint32_t LightShadowLights;
        uint32_t LightShadowTiles;
        uint32_t LightShadowTilesDrawn;
        uint32_t LightShadowSize;
        uint64_t LightShadowTexels;
        uint64_t LightShadowBytes;
        // The sun's shadow in every view: its cascades, those drawn again at least in part, the texels drawn and the memory.
        uint32_t SunShadowCascades;
        uint32_t SunShadowCascadesDrawn;
        uint64_t SunShadowTexelsDrawn;
        uint64_t SunShadowBytes;
    };
    static_assert(sizeof(RenderStats) == 280, "RenderStats is mirrored in managed code");

    // Type ids for XG_RenderSizeOf.
    XG_ENUM()
    enum class RenderTypeId : int32_t
    {
        CameraData = 1,
        LightData = 2,
        DebugLine = 3,
        RenderStats = 4,
        MeshRendererData = 5,
        // The render feature ABI (xgRenderPass.h).
        RenderFeatureTypeDesc = 7,
        RenderViewInfo = 8,
        RenderTextureDesc = 9,
        RenderSetupApi = 10,
        RenderCommandApi = 11,
        RenderSlotDesc = 12,
        RenderFeatureDesc = 13,
        RenderFeatureTypeInfo = 14,
        RenderSettingDesc = 15,
        RenderPipelineEntry = 16,
        RenderFeatureInfo = 17,
        MoodZoneData = 18,
        RenderDrawObjectsDesc = 19,
        RenderTexture = 20,
        SceneRenderSettings = 21,
    };

    // Which views a pipeline assigned with RenderSceneSystem::SetRenderPipeline runs for: Default covers every view kind
    // without its own pipeline (Preview and Thumbnail always).
    enum class RenderPipelineSlot : uint32_t
    {
        Default = 0,
        Scene = 1,
        Game = 2,
    };

    // How a scene's settings compete with those of the other loaded scenes: Override beats RetainCurrent, which only counts
    // while no Override scene is loaded.
    XG_ENUM()
    enum class SceneBehavior : uint32_t
    {
        Override = 0,
        RetainCurrent = 1,
    };

    // The render settings of a loaded scene (Scene Settings). Pipeline and Mood are asset GUIDs (zero = none);
    // BlendDuration is in seconds. Id tells loaded scenes apart (ReserveSceneId; 0 = not loaded yet).
    struct SceneRenderSettings
    {
        ResourceGUID Pipeline;
        ResourceGUID Mood;
        SceneBehavior Behavior;
        int32_t Priority;
        float BlendDuration;
        uint32_t Id;
    };
    static_assert(sizeof(SceneRenderSettings) == 48, "SceneRenderSettings is mirrored in managed code");

    // One entry of the mood stack as a camera sees it (GetMoodStack). Layer is 0 for the project's mood, 1 for a scene's, 2
    // for a zone's and 3 for one a script pushed. Mood is zero without one and for a mood made by a script, whose id is
    // Script. Actor is the zone; Id the scene's or the push handle. Weight counts the distance to a zone.
    struct MoodStackEntry
    {
        ResourceGUID Mood;
        uint64_t Actor;
        uint64_t Id;
        uint64_t Script;
        uint32_t Layer;
        int32_t Priority;
        float Weight;
        uint32_t Reserved;
    };
    static_assert(sizeof(MoodStackEntry) == 56, "MoodStackEntry is mirrored in managed code");

    // A transition an editor shows without changing any scene, zone or push (SetMoodPreview). Weight is how far it is, 0 to
    // 1. By Layer: 0 fades everything out down to the project's mood, 1 fades from the scene mood From to To, 2 fades in the
    // zone of the actor Id wherever the camera is, 3 the pushed mood with the handle Id.
    struct MoodPreview
    {
        ResourceGUID From;
        ResourceGUID To;
        uint64_t Id;
        uint32_t Layer;
        float Weight;
    };
    static_assert(sizeof(MoodPreview) == 48, "MoodPreview is mirrored in managed code");

    // The engine side of the render scene: owns the "xg.Camera" pool, collects debug lines from every module during a
    // frame (handed to the renderer before it renders, then cleared) and keeps the renderer's last statistics. Main thread
    // only.
    class RenderSceneSystem : public Subsystem
    {
        XG_DECLARE_BASE_SUBSYSTEM(RenderSceneSystem)
    public:
        virtual ~RenderSceneSystem() = default;

        virtual DataTypeID GetCameraType() const = 0;
        // Adds lines drawn in every view that draws the scene, this frame only. Returns false past the per-frame limit.
        virtual bool AddDebugLines(const DebugLine* lines, uint32_t count) = 0;
        // Lines added so far this frame.
        virtual uint32_t GetDebugLineCount() const = 0;
        // The renderer's last frame (false without a renderer). stats->Size limits how much is written.
        virtual bool GetRenderStats(RenderStats* stats) const = 0;
        // Always 0: the pool is gone, moods and lights hold its values.
        virtual DataTypeID GetEnvironmentType() const = 0;

        // Render feature types and instances (xgRenderPass.h), forwarded to the renderer: 0 or nothing without one. The
        // engine drops a module's types and instances when it unloads.
        virtual uint64_t RegisterRenderFeatureType(uint32_t moduleId, const XG_RenderFeatureTypeDesc* desc) = 0;
        virtual void UnregisterRenderFeatureType(uint64_t type) = 0;
        virtual uint64_t FindRenderFeatureType(const char* id) const = 0;
        virtual uint32_t GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const = 0;
        virtual bool GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const = 0;
        virtual uint64_t AddRenderFeature(uint32_t moduleId, uint64_t type, const XG_RenderFeatureDesc* desc) = 0;
        virtual void RemoveRenderFeature(uint64_t feature) = 0;
        virtual void SetRenderFeatureEnabled(uint64_t feature, bool enabled) = 0;
        virtual int32_t GetRenderFeatureState(uint64_t feature) const = 0;
        // Settings of render feature types and instances (xgRenderPass.h): a type's setting descs, an instance's type, and
        // its settings block (Get returns the block's size and copies up to size bytes; Set writes size bytes at offset and
        // clamps the settings it touches).
        virtual bool GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const = 0;
        virtual uint64_t GetRenderFeatureType(uint64_t feature) const = 0;
        virtual uint32_t GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const = 0;
        virtual bool SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size) = 0;
        // The base pipeline's features in order (each with Size set), the added instances of every module, and the
        // quality tier (XG_RenderQualityTier). The listings fill up to capacity and return the full count.
        virtual uint32_t GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const = 0;
        virtual uint32_t GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const = 0;
        virtual uint32_t GetRenderQualityTier() const = 0;
        virtual void SetRenderQualityTier(uint32_t tier) = 0;
        // Copies up to size bytes of a type's default settings into data; returns the block's size (0: no settings).
        virtual uint32_t GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const = 0;
        // The "xg.MoodZone" pool (MoodZoneData), and an instance's settings as a camera at position (3 floats) sees them
        // through the zones (0 without a renderer).
        virtual DataTypeID GetMoodZoneType() const = 0;
        virtual uint32_t GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const = 0;
        // Render pipelines (.xgp, by asset GUID; RenderPipelineSlot): the engine adds each assigned pipeline's features as
        // its own instances and keeps them in step with the pipeline's data and the quality tier. Null unassigns a slot;
        // an unassigned default runs the engine's forward.xgp. A draft (a whole .xdp file, null to drop it) runs in place
        // of a pipeline's data. GetRenderPipelineFeature gives the instance a pipeline feature (by id) runs as (0 = not
        // running), IsRenderPipelineFeature whether an instance came from a pipeline, and the version changes whenever
        // the pipelines' instances are rebuilt.
        virtual bool SetRenderPipeline(uint32_t slot, const ResourceGUID* pipeline) = 0;
        virtual bool SetRenderPipelineDraft(const ResourceGUID* pipeline, const void* data, uint64_t size) = 0;
        virtual uint64_t GetRenderPipelineFeature(const ResourceGUID* pipeline, const char* featureId) const = 0;
        virtual bool IsRenderPipelineFeature(uint64_t feature) const = 0;
        virtual uint32_t GetRenderPipelineVersion() const = 0;
        // Base pipelines ("xg.Forward", "xg.Deferred"; an .xgp's base picks one for the views it's assigned to): the
        // views of viewKinds (XG_RenderView* bits) run base; GetRenderBasePipeline lists them (null past the last),
        // GetRenderBasePipelineLayout is GetRenderPipelineLayout for one, GetRenderBasePipelineOf the base one view kind
        // runs (null without a renderer).
        virtual bool SetRenderBasePipeline(uint32_t viewKinds, const char* base) = 0;
        virtual const char* GetRenderBasePipeline(uint32_t index) const = 0;
        virtual uint32_t GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const = 0;
        virtual const char* GetRenderBasePipelineOf(uint32_t viewKind) const = 0;
        // Puts every pipeline instance back to its pipeline's values and enables it again on the next update, undoing
        // what code changed at run time (RenderPipeline.Active); the editor calls it when play stops.
        virtual void RestoreRenderPipelines() = 0;
        // The project's pipeline variant budget (0 = none), kept across renderer changes; the renderer warns when its
        // live pipelines go over it.
        virtual void SetPipelineBudget(uint32_t budget) = 0;
        // The resolution the 3D views draw at, relative to their size (0.25 to 1; 0 = the renderer's choice), kept across
        // renderer changes. Get gives what it comes to (1 without a renderer).
        virtual void SetRenderScale(float scale) = 0;
        virtual float GetRenderScale() const = 0;
        // The edge in texels of the texture that holds the shadow maps of point and spot lights (1024 to 8192, a power of
        // two; 0 = these lights cast none), kept across renderer changes.
        virtual void SetLightShadowAtlas(uint32_t size) = 0;
        // How the shadows of lights with a size are smoothed (a xg::SoftShadows), kept across renderer changes.
        virtual void SetSoftShadows(uint32_t way) = 0;
        // How the edges in the views' pictures are smoothed (a xg::AntiAliasing), kept across renderer changes.
        virtual void SetAntiAliasing(uint32_t way) = 0;
        // The project's default mood (.xcl, by asset GUID; null or zero = none): the lowest of the moods, under the scene's
        // and the zones'.
        virtual void SetProjectMood(const ResourceGUID* mood) = 0;
        // The mood on top of a setting (by feature type id and setting name) for a camera at position (3 floats): a zero
        // GUID for one made by a script. False when none overrides it there.
        virtual bool GetRenderMoodAt(const char* type, const char* setting, const float* position, ResourceGUID* mood) const = 0;
        // Replaces the settings of the scenes a module loaded (copied; count 0 clears). Of all modules' scenes with a
        // pipeline or a mood one is in use: Override beats Retain Current, then the higher Priority, then the one with the
        // higher Id (Retain Current: the lower one). Its pipeline runs for the Scene and Game views in place of the
        // project's, and its mood lies over the project's. When loading or unloading changes the scene in use, the look
        // fades over the new scene's BlendDuration (over the old one's when that was unloaded).
        virtual void SetSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings* scenes, uint32_t count) = 0;
        // Adds the settings of one more scene the module loaded.
        virtual void AddSceneRenderSettings(uint32_t moduleId, const SceneRenderSettings& scene) = 0;
        // The Id for a scene that is about to load; they grow, so scenes keep the order they were requested in.
        virtual uint32_t ReserveSceneId() = 0;
        // Drops the settings of an unloaded scene; false when the module has none with this Id.
        virtual bool RemoveSceneRenderSettings(uint32_t moduleId, uint32_t sceneId) = 0;
        // The Id of the scene in use (0: none).
        virtual uint32_t GetSceneInUse() const = 0;
        // Moods made by scripts, over any asset: overrides by feature type id (or section) and setting name, value is 4
        // floats (null drops the override). A released mood lives on while it is pushed.
        virtual uint64_t CreateScriptMood(uint32_t moduleId) = 0;
        virtual bool SetScriptMoodValue(uint64_t mood, const char* type, const char* setting, const float* value) = 0;
        virtual void ReleaseScriptMood(uint64_t mood) = 0;
        // Lays a mood (an asset, or scriptMood when it isn't 0) over all scenes and zones, fading in over fadeSeconds of
        // real time. Later pushes cover earlier ones. Returns a handle for PopMood, which fades it out from where it is.
        virtual uint64_t PushMood(uint32_t moduleId, const ResourceGUID* mood, uint64_t scriptMood, float fadeSeconds) = 0;
        virtual bool PopMood(uint64_t handle, float fadeSeconds) = 0;
        // How much a pushed mood counts now, 0 to 1; negative once it is gone.
        virtual float GetPushedMoodWeight(uint64_t handle) const = 0;
        // Drops the scene settings, pushed moods and script moods of a module and ends every scene fade at once.
        virtual void ClearMoods(uint32_t moduleId) = 0;
        // The stack as of the last frame, lowest first, with the weights at position (3 floats; a NaN x: outside every zone).
        // Zones that don't count there are included. Copies up to capacity entries and returns how many there are.
        virtual uint32_t GetMoodStack(const float* position, MoodStackEntry* entries, uint32_t capacity) const = 0;
        // The render settings of the loaded scenes of all modules. Copies up to capacity and returns how many there are.
        virtual uint32_t GetSceneRenderSettings(SceneRenderSettings* scenes, uint32_t capacity) const = 0;
        // An override (4 floats) of a mood made by a script; false without one.
        virtual bool GetScriptMoodValue(uint64_t mood, const char* type, const char* setting, float* value) const = 0;
        // Uses a script mood in place of a mood asset everywhere, for unsaved edits (0: the asset again).
        virtual void SetMoodDraft(const ResourceGUID* mood, uint64_t scriptMood) = 0;
        // Null ends the preview.
        virtual void SetMoodPreview(const MoodPreview* preview) = 0;
        // The width in texels of the texture the sun's cascades share, one per view (256 to 4096, a power of two; 2048 until it is set).
        virtual void SetShadowResolution(uint32_t size) = 0;
    };
}
