// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// What RendererCore owns and its features read: textures, meshes, shaders, materials, render views, UI surfaces, the
// built-in pipelines and the per-frame blackboard entries.
#pragma once
#include <map>
#include <string>
#include "xgRenderer.h"
#include "rhi/xgRHI.h"
#include "features/MoodZones.h"
#include "features/StageCut.h"
#include "graph/DrawSource.h"
#include "graph/HistoryStore.h"
#include "graph/PipelineVariants.h"
#include "graph/ReadbackStore.h"
#include "graph/RenderGraph.h"
#include "graph/RenderPipeline.h"
#include "scene/GpuCulling.h"
#include "scene/GpuScene.h"
#include "scene/ShadowAtlas.h"
#include "scene/SunShadows.h"
#include <vector>
#include "xgPointers.h"

namespace xg {

    struct RenderTextureSlot
    {
        rhi::TextureHandle Texture;
        int32_t Width = 0;
        int32_t Height = 0;
        // Created by CreateTexture (any format, mips): not updatable with UpdateUITexture.
        bool Sampled = false;
    };

    struct RenderMesh
    {
        rhi::BufferHandle Vertices;
        rhi::BufferHandle Indices;
        uint32_t IndexCount = 0;
        IndexFormat Format = IndexFormat::UInt16;
        // Local bounds of the vertex positions, for per-view culling.
        float BoundsMin[3] = {};
        float BoundsMax[3] = {};
        bool HasBounds = false;
        // With meshlets (MeshletCount 0: none): MeshletDesc records, then their vertices (uints) and triangles (three bytes in a
        // uint) at these byte offsets. The bindless indices of that buffer and of Vertices.
        rhi::BufferHandle Meshlets;
        uint32_t MeshletCount = 0;
        uint32_t MeshletVertexOffset = 0;
        uint32_t MeshletTriangleOffset = 0;
        uint32_t MeshletIndex = rhi::InvalidBindless;
        uint32_t VertexIndex = rhi::InvalidBindless;
    };

    // A surface shader's pixel stages, kept for the pipelines that draw by meshlet.
    struct SurfaceCode
    {
        std::vector<uint8_t> PS;
        std::vector<uint8_t> GBufferPS;
    };

    // A surface shader's forward stages, kept for its pipeline of the lit edges debug view.
    struct ForwardCode
    {
        std::vector<uint8_t> VS;
        std::vector<uint8_t> PS;
    };

    // A surface shader's pipelines: the forward pass (into the HDR scene colour), the shadow caster (depth only;
    // empty: the built-in one) and the deferred G-buffer pass (empty: the shader draws forward in deferred views).
    struct RenderShader
    {
        rhi::PipelineHandle Forward;
        rhi::PipelineHandle Shadow;
        rhi::PipelineHandle GBuffer;
        ShaderPassTags Tags = ShaderPassTags::Default;
        // A fullscreen pass shader (//@pass fullscreen): Forward draws into sRGB targets (after the output transform),
        // ForwardHdr into the HDR scene colour; no material draw uses them.
        bool Fullscreen = false;
        rhi::PipelineHandle ForwardHdr;
        // A compute pass shader (//@pass compute): only this pipeline.
        rhi::PipelineHandle Compute;
        // The slot holds a shader (its pipelines may have failed). A material shader is Pending while its pipelines
        // compile on a worker (Ticket matches the job); it has no Forward pipeline until then, so draws use the lit fallback.
        bool Alive = false;
        bool Pending = false;
        uint32_t Ticket = 0;
        // Forward and GBuffer for meshes drawn by meshlet, made when a mesh with meshlets first uses the shader. Code is set for
        // the shaders that can have them: those that write EvaluateSurface.
        rhi::PipelineHandle MeshletForward;
        rhi::PipelineHandle MeshletGBuffer;
        xgSharedPtr<SurfaceCode> Code;
        bool MeshletWanted = false;
        bool MeshletAsked = false;
        // Forward as edges, made when a view first shows RenderViewDebugMode::LitEdges.
        rhi::PipelineHandle Edges;
        xgSharedPtr<ForwardCode> EdgesCode;
        bool EdgesAsked = false;

        rhi::PipelineHandle PassPipeline(bool hdr) const { return hdr && ForwardHdr ? ForwardHdr : Forward; }
    };

    // What changed in a draw list since its GpuScene last looked: every draw (All) or some slots. Version is new with every
    // change, also between lists (RenderResources::NextDrawVersion).
    struct DrawChanges
    {
        uint64_t Version = 0;
        std::vector<uint32_t> Slots;
        bool All = true;
        // Slots that lost their draw since then: what they hold now, if anything, is another draw that has no past.
        std::vector<uint32_t> Emptied;
    };

    // What a view draws and how it is lit: world 0 is the scene, the others belong to previews.
    struct RenderWorld
    {
        bool Alive = false;
        // A slot can be empty (Mesh 0).
        std::vector<SceneDraw> Draws;
        DrawChanges Changes;
        std::vector<SceneLight> Lights;
        SceneEnvironment Environment = {};
        bool HasEnvironment = false;
        // The environment sets a look, not only the sun's shadow.
        bool HasLook() const { return HasEnvironment && (static_cast<uint32_t>(Environment.Flags) & static_cast<uint32_t>(SceneEnvironmentFlags::SunOnly)) == 0; }
        // One instance per draw, read by instanced draws (DrawConstants.InstanceBuffer).
        rg::GpuScene Instances;
    };

    // Materials have no GPU object of their own: their constants (params + bindless texture indices) are written into
    // the frame's upload memory per draw, so updates never touch what a frame in flight reads.
    struct RenderMaterial
    {
        bool Alive = false;
        uint64_t Shader = 0;
        uint64_t Textures[MaterialTextureSlots] = {};
        float Params[MaterialParamFloats] = {};
    };

    class EyeAdaptationStore;

    // What a view keeps from the last frame it drew, and whether that still fits: Generation goes up when it doesn't (a new
    // size, a camera cut, frames left out).
    struct ViewHistory
    {
        uint64_t Generation = 0;
        const char* Reason = "created";
        RenderViewCamera LastCamera = {};
        uint32_t LastWidth = 0;
        uint32_t LastHeight = 0;
        float LastOrthographicSize = 0.0f;
        // Its view-projection, without the shift of temporal anti-aliasing, and the renderer's frame.
        float LastViewProjection[16] = {};
        uint64_t LastFrame = 0;
        // Frames since the last invalidation, those of them that temporal anti-aliasing mixed together, and how many of these in a
        // row nothing in the picture changed in, with the ViewFingerprint of that picture.
        uint32_t Frames = 0;
        uint32_t TemporalFrames = 0;
        uint32_t StillFrames = 0;
        uint64_t Picture = 0;
        bool Valid = false;
        // The camera jumped this frame.
        bool Cut = false;

        void Invalidate(const char* reason)
        {
            ++Generation;
            Reason = reason;
        }
    };

    // Mesh draw calls of the last frame and the instances they drew (counted by recording passes).
    struct DrawCounts
    {
        mutable uint32_t DrawCalls = 0;
        mutable uint32_t DrawInstances = 0;
    };

    // The game's UI over a view (Renderer::SetRenderViewUI).
    struct GameUIList
    {
        uint64_t Version = 0;
        std::vector<UIPrimitive> Primitives;
        std::vector<UITransform> Transforms;
        std::vector<UIClip> Clips;
        std::vector<uint64_t> Textures;
        float ToClip[16] = {};
    };

    // The game's UI on a surface in the scene (Renderer::SetUISurface).
    struct UISurfaceInScene
    {
        uint64_t Id = 0;
        UISurfacePlace Place = {};
        GameUIList List;
    };

    struct RenderViewState : DrawCounts
    {
        uint64_t Id = 0;
        // The size it draws at, and the size it was asked for (larger with a render scale below 1).
        uint32_t Width = 0;
        uint32_t Height = 0;
        uint32_t ShownWidth = 0;
        uint32_t ShownHeight = 0;
        // The camera the view renders with this frame: OwnCamera, or the main scene camera (RenderViewFlags::UseMainCamera).
        RenderViewCamera Camera = {};
        RenderViewCamera OwnCamera = {};
        uint64_t Texture = 0;
        // The render world it shows (0: the scene).
        uint64_t World = 0;
        RenderViewTextureMode Mode = RenderViewTextureMode::Color;
        std::vector<RenderViewDraw> Draws;
        std::vector<SceneDraw> MaterialDraws;
        DrawChanges MaterialChanges;
        GameUIList UI;
        // The instances of MaterialDraws.
        rg::GpuScene Instances;
        RenderViewFlags Flags = RenderViewFlags::None;
        float OrthographicSize = 0.0f;
        float OwnOrthographicSize = 0.0f;
        // The main scene camera asks for no clear (as RenderViewFlags::NoClear).
        bool CameraNoClear = false;
        // The scene camera clears to the sky, whose colour is Environment's.
        bool CameraSky = false;
        // The environment it is drawn with this frame: its world's, with the moods at its camera over it.
        ViewEnvironment Environment;
        ViewHistory History;
        // Smoothed over time this frame (View.TemporalAA), so View.AntiAliasing leaves it alone.
        bool Temporal = false;
        // Scene and material draws of the last frame, after culling against the view.
        uint32_t Drawn = 0;
        uint32_t Culled = 0;
        // The draw lists culled on the GPU last frame (one per list and camera) and the instances they tested. Drawn, Culled
        // and DrawInstances of those lists come from the newest results read back, FramesInFlight frames old.
        uint32_t GpuCulledLists = 0;
        uint32_t GpuTested = 0;
        // Those of Culled that were in view but behind others (occlusion culling), from the same results.
        uint32_t Occluded = 0;
        // Of the meshes drawn by meshlet: their triangles in view, and those drawn, from the same results.
        uint32_t MeshletTriangles = 0;
        uint32_t MeshletTrianglesDrawn = 0;
        // A render texture (CreateRenderTarget): renders through the scene camera of CameraActor, only in frames where
        // Active (its Update mode, or a view drawn this frame or the UI samples it).
        bool Target = false;
        uint64_t CameraActor = 0;
        RenderTextureUpdate Update = RenderTextureUpdate::WhenRead;
        bool Active = true;
        bool EverRendered = false;
        // A render texture without a camera that shows UI, and the version of it that is in the picture.
        bool UIOnly = false;
        uint64_t RenderedUI = 0;
        // RenderViewFlags::KeepUnchanged: what its picture was made from (ViewFingerprint), and the frames it still draws
        // after the last change.
        uint64_t Fingerprint = 0;
        uint32_t SettleFrames = 0;
        // Render textures this view's materials sample, declared as reads of their colour this frame.
        std::vector<uint64_t> ReadTargets;
        // Stage preview (Renderer::SetRenderViewStage): render features run up to StageFeature. StageMissing is set
        // once a missing feature was reported.
        uint64_t StageFeature = 0;
        rg::StageCutMode StageMode = rg::StageCutMode::None;
        bool StageMissing = false;
        // Renderer::SetRenderViewDebug.
        RenderViewDebugMode DebugMode = RenderViewDebugMode::None;
        RenderViewDebugFlags DebugFlags = RenderViewDebugFlags::None;
        uint64_t DebugTexture = 0;
    };

    // Debug view modes that show surface data, overdraw or edges: render features don't run (DebugSkipsGap) and the colour isn't
    // tonemapped, but for LitEdges.
    inline bool DebugSkipsFeatures(RenderViewDebugMode mode)
    {
        return mode == RenderViewDebugMode::Albedo || mode == RenderViewDebugMode::Normals || mode == RenderViewDebugMode::Roughness
            || mode == RenderViewDebugMode::Overdraw || mode == RenderViewDebugMode::Meshlets || mode == RenderViewDebugMode::AmbientOcclusion
            || mode == RenderViewDebugMode::Wireframe || mode == RenderViewDebugMode::TextureDensity || mode == RenderViewDebugMode::LitEdges;
    }

    // Whether a debug view mode leaves out the render features of a gap: the ambient occlusion mode keeps those before lighting.
    inline bool DebugSkipsGap(RenderViewDebugMode mode, uint32_t gap)
    {
        return DebugSkipsFeatures(mode) && !(mode == RenderViewDebugMode::AmbientOcclusion && gap == XG_RenderGapBeforeLighting);
    }

    // Debug view modes that draw every surface forward, also in the deferred pipeline.
    inline bool DebugDrawsForward(RenderViewDebugMode mode)
    {
        return mode == RenderViewDebugMode::Overdraw || mode == RenderViewDebugMode::Meshlets || mode == RenderViewDebugMode::Wireframe
            || mode == RenderViewDebugMode::TextureDensity || mode == RenderViewDebugMode::LitEdges;
    }

    // Debug view modes that draw the meshes whole and all of them, without occlusion culling and meshlets.
    inline bool DebugDrawsWhole(RenderViewDebugMode mode)
    {
        return mode == RenderViewDebugMode::Overdraw || mode == RenderViewDebugMode::Wireframe || mode == RenderViewDebugMode::LitWireframe
            || mode == RenderViewDebugMode::TextureDensity || mode == RenderViewDebugMode::LitEdges;
    }

    // The surface debug modes (XGDebug.x of the pass constants): lighting, albedo, normals, roughness, shadow cascades,
    // ambient occlusion.
    inline uint32_t SurfaceDebugMode(RenderViewDebugMode mode)
    {
        if (mode == RenderViewDebugMode::Meshlets)
            return static_cast<uint32_t>(RenderViewDebugMode::Lighting);
        if (mode == RenderViewDebugMode::ShadowCascades || mode == RenderViewDebugMode::AmbientOcclusion)
            return static_cast<uint32_t>(mode);
        return mode >= RenderViewDebugMode::Lighting && mode <= RenderViewDebugMode::Roughness ? static_cast<uint32_t>(mode) : 0u;
    }

    // The ReadbackStore key of a view's histogram samples.
    inline uint64_t HistogramReadbackKey(uint64_t viewId)
    {
        return 0x4869737400000000ull ^ viewId;
    }

    // The ReadbackStore key of a view's texture density samples.
    inline uint64_t DensityReadbackKey(uint64_t viewId)
    {
        return 0x44656E7300000000ull ^ viewId;
    }

    // The draw lists of a view that can be culled on the GPU: its scene and material draws against the camera, and the
    // scene's against the sun shadow.
    // SceneLate: the scene draws the occlusion test adds after the depth of Scene's.
    enum class CullListKind : uint32_t { Scene = 0, Materials, SceneLate };

    // The ReadbackStore key of a culled list's draw arguments, and the CullBufferStore key of its buffers.
    inline uint64_t CullKey(uint64_t viewId, CullListKind kind)
    {
        return 0x43756C6C00000000ull ^ (viewId << 2 | static_cast<uint64_t>(kind));
    }

    // The CullBufferStore key of drawing a view by meshlet, and the ReadbackStore keys of its early and late counts.
    inline uint64_t MeshletKey(uint64_t viewId, bool late)
    {
        return 0x4D73686C00000000ull ^ (viewId << 1 | (late ? 1u : 0u));
    }

    // The same keys for the casters of a pass light of a world (its cube face goes above the light, from bit 3), without the draws hidden in the editor or with them.
    inline uint64_t LightShadowKey(uint64_t world, bool skipHidden, uint32_t light)
    {
        return 0x4C53686400000000ull ^ (world << 9 | (skipHidden ? 0x100u : 0u) | light);
    }

    // The same keys for the casters of one part (up to 64) of a cascade of a view's sun shadow.
    inline uint64_t SunShadowKey(uint64_t viewId, uint32_t cascade, uint32_t part)
    {
        return 0x53756E5300000000ull ^ (viewId << 8 | static_cast<uint64_t>(cascade) << 6 | part);
    }

    struct UISurfaceState
    {
        uint64_t Id = 0;
        rhi::SurfaceHandle Surface;
        std::vector<UIVertex> Vertices;
        std::vector<uint16_t> Indices;
        std::vector<UIDrawCommand> Commands;
        float Display[4] = {};
        float Scale[2] = { 1.0f, 1.0f };
        rg::RenderGraph Graph;
    };

    class RenderResources
    {
    public:
        static constexpr rhi::Format ViewColorFormat = rhi::Format::RGBA8Unorm;
        // Render views write linear colour through an sRGB target view of their UNORM colour texture.
        static constexpr rhi::Format ViewTargetFormat = rhi::Format::RGBA8Srgb;
        // The view's colour up to the output transform: linear and unclamped.
        static constexpr rhi::Format SceneColorFormat = rhi::Format::RGBA16Float;
        // Set on a bindless index handed to pass shaders when the texture is a float one (XGLinearInput).
        static constexpr uint32_t LinearInputBit = 0x80000000u;
        static constexpr rhi::Format DepthFormat = rhi::Format::D32Float;
        // The deferred G-buffer after the colour (SceneColorFormat): albedo (written through an sRGB target view),
        // normal and material, in XGGBufferOutput order.
        static constexpr rhi::Format GBufferAlbedoFormat = rhi::Format::RGBA8Unorm;
        static constexpr rhi::Format GBufferAlbedoTarget = rhi::Format::RGBA8Srgb;
        static constexpr rhi::Format GBufferNormalFormat = rhi::Format::RGBA16Float;
        static constexpr rhi::Format GBufferMaterialFormat = rhi::Format::RGBA8Unorm;

        rhi::Device* Device = nullptr;
        // Every live pipeline by source (main thread).
        rg::PipelineVariants Variants;
        // History textures of render features (GetHistory), owned by the renderer.
        rg::HistoryStore* History = nullptr;
        // How far the views have adapted to the light, owned by the renderer, and the real time since the last frame.
        EyeAdaptationStore* EyeAdaptation = nullptr;
        float FrameSeconds = 0.0f;
        rhi::PipelineHandle ExposurePipeline;
        // GPU -> CPU copies (histograms), owned by the renderer.
        rg::ReadbackStore* Readbacks = nullptr;

        std::vector<RenderTextureSlot> Textures;
        uint64_t WhiteTexture = 0;
        std::vector<RenderMesh> Meshes;
        // Goes up when a mesh is created or destroyed (an id can come back with other bounds).
        uint64_t MeshVersion = 0;
        // Goes up when a shader's shadow stage or tags or a material's shader may have changed: a draw can then cast something
        // else without having changed itself.
        uint64_t CasterVersion = 0;
        uint64_t DrawVersion = 0;
        // The most draws one instanced draw takes (XG_RENDER_INSTANCING=0: 1, every draw alone).
        uint32_t MaxBatch = 0xFFFFFFFFu;
        // Draw lists with at least this many draws are culled on the GPU (~0: none, XG_RENDER_GPU_CULLING=0 or no support).
        uint32_t CullThreshold = 0xFFFFFFFFu;
        // Meshes with at least this many meshlets keep them, and a view draws them by meshlet when that many triangles of
        // such meshes are in view (UINT64_MAX: never, XG_RENDER_MESHLETS=0 or without occlusion culling).
        uint32_t MeshletMinCount = 0;
        uint64_t MeshletMinTriangles = UINT64_MAX;
        // The most bytes a view's meshlet index list grows to; what doesn't fit is drawn as whole meshes.
        uint64_t MeshletMaxIndexBytes = 0;
        // Draws culled on the CPU keep their list order within a batch, as on the GPU, instead of nearest first
        // (XG_RENDER_LIST_ORDER=1, to compare the two).
        bool ListOrder = false;
        // The buffers of GPU culling, owned by the renderer.
        rg::CullBufferStore* CullBuffers = nullptr;
        // The shadow maps of point and spot lights, owned by the renderer (null: they cast none, XG_RENDER_LIGHT_SHADOWS=0),
        // and what drawing them took last frame.
        rg::ShadowAtlas* LightShadowAtlas = nullptr;
        // How the shadows of lights with a size are read (XGSoft* in softshadow.common.hlsli; 0: like those of the others).
        uint32_t SoftShadows = 0;
        // How finished pictures are smoothed; never ByQualityTier.
        xg::AntiAliasing AntiAliasing = xg::AntiAliasing::Off;
        // The lookup textures of pass.smaa.weights.hlsl.
        rhi::TextureHandle SmaaArea;
        rhi::TextureHandle SmaaSearch;
        DrawCounts LightShadowDraws;
        uint32_t LightShadowGpuLists = 0;
        // The lights that cast last frame, their tiles, those of them it had to draw, and the texels they all cover.
        uint32_t LightShadowLights = 0;
        uint32_t LightShadowTiles = 0;
        uint32_t LightShadowTilesDrawn = 0;
        uint64_t LightShadowTexels = 0;
        // The sun's shadow maps of every view, owned by the renderer, and what they took last frame: their cascades, those drawn at
        // least in part, and the texels drawn.
        rg::SunShadows* SunShadows = nullptr;
        uint32_t SunShadowCascades = 0;
        uint32_t SunShadowCascadesDrawn = 0;
        uint64_t SunShadowTexelsDrawn = 0;
        std::vector<RenderShader> Shaders;
        std::vector<RenderMaterial> Materials;
        std::vector<RenderViewState> Views;
        std::vector<RenderWorld> Worlds;
        std::vector<SceneCamera> Cameras;
        std::vector<DebugLine> DebugLines;
        std::vector<UISurfaceInScene> UISurfaces;
        uint64_t UISurfaceVersion = 0;
        float ClearColor[4] = { 0.1f, 0.2f, 0.4f, 1.0f };

        // scene.lines.hlsl: soft strips from a buffer of DebugLine, tested against the depth, or over everything.
        rhi::PipelineHandle LinePipeline;
        rhi::PipelineHandle OverlayLinePipeline;
        rhi::PipelineHandle TexturedPipeline;
        rhi::PipelineHandle LitPipeline;
        // The built-in shadow caster: the lit vertex stage, depth only, with depth bias.
        rhi::PipelineHandle ShadowPipeline;
        // pass.copy.hlsl: copies a texture (bindless index in the first push constant) into an sRGB target, or into the
        // HDR scene colour (CopyPipelineHdr).
        rhi::PipelineHandle CopyPipeline;
        rhi::PipelineHandle CopyPipelineHdr;
        // The Frame panel's resource viewer (pass.inspect.hlsl, into the view target format).
        rhi::PipelineHandle InspectPipeline;
        // The overdraw debug view (scene.overdraw.hlsl: lit vertex layout, no depth test, additive) and the
        // histogram's luminance samples (pass.luminance.hlsl, into the HDR format).
        rhi::PipelineHandle OverdrawPipeline;
        // The wireframe debug view (scene.wireframe.hlsl). None where the device can't draw lines.
        rhi::PipelineHandle WireframePipeline;
        // The texture density debug view (scene.density.hlsl).
        rhi::PipelineHandle DensityPipeline;
        // Measures texture density (scene.density.measure.hlsl) into DensityFormat.
        static constexpr rhi::Format DensityFormat = rhi::Format::R32G32B32A32Float;
        rhi::PipelineHandle DensityMeasurePipeline;
        // The wireframe's lines over the finished view (scene.wireframe.lit.hlsl).
        rhi::PipelineHandle LitWireframePipeline;
        // LitPipeline as edges, for the lit edges debug view and what has no RenderShader::Edges yet.
        rhi::PipelineHandle LitEdgesPipeline;
        rhi::PipelineHandle LuminancePipeline;
        // The built-in filters of render features (pass.downsample/blur/upsample.hlsl), each for an sRGB target and
        // for the HDR scene colour: index 0 LDR, 1 HDR.
        rhi::PipelineHandle DownsamplePipeline[2];
        rhi::PipelineHandle BlurPipeline[2];
        rhi::PipelineHandle UpsamplePipeline[2];
        // pass.output.hlsl: the output transform, writing the view's sRGB target (OutputBlendPipeline: over what the
        // target holds, for views that don't clear).
        rhi::PipelineHandle OutputPipeline;
        rhi::PipelineHandle OutputBlendPipeline;
        // pass.fxaa.hlsl and pass.smaa.*.hlsl, made when a view first needs them (AntiAliasing.cpp).
        struct AntiAliasingPipelines
        {
            rhi::PipelineHandle Fxaa;
            rhi::PipelineHandle Edges;
            rhi::PipelineHandle Weights;
            rhi::PipelineHandle Blend;
            // pass.temporal.hlsl.
            rhi::PipelineHandle Temporal;
            bool AskedTemporal = false;
            bool AskedFxaa = false;
            bool AskedSmaa = false;
        };
        AntiAliasingPipelines EdgeFilters;
        // View.Velocity: pass.velocity.hlsl and scene.velocity.hlsl (Velocity.cpp).
        static constexpr rhi::Format VelocityFormat = rhi::Format::RG16Float;
        rhi::PipelineHandle CameraVelocityPipeline;
        rhi::PipelineHandle SceneVelocityPipeline;
        // pass.deferred.hlsl: lights the G-buffer into the HDR scene colour (View.DeferredLighting).
        rhi::PipelineHandle DeferredLightingPipeline;
        // pass.sdao.hlsl, pass.sdao.blur.hlsl and pass.sdao.grow.hlsl, made when a view first needs them (AmbientOcclusion.cpp).
        struct OcclusionPipelines
        {
            rhi::PipelineHandle Occlusion;
            rhi::PipelineHandle Blur;
            rhi::PipelineHandle Grow;
            bool Asked = false;
        };
        OcclusionPipelines AmbientOcclusion;
        // pass.bounce.hlsl, pass.bounce.blur.hlsl and pass.bounce.add.hlsl, made when a view first needs them.
        struct BouncePipelines
        {
            rhi::PipelineHandle Gather;
            rhi::PipelineHandle Blur;
            rhi::PipelineHandle Add;
            bool Asked = false;
        };
        BouncePipelines BounceLight;
        // GPU culling: cull.test, cull.count and cull.compact.hlsl.
        rhi::PipelineHandle CullPipelines[3];
        // Occlusion culling: cull.occlusion.hlsl (in place of cull.test) and cull.pyramid.hlsl; both or neither
        // (XG_RENDER_OCCLUSION=0).
        rhi::PipelineHandle OcclusionPipeline;
        rhi::PipelineHandle PyramidPipeline;
        // shadow.blocks.hlsl; without it soft shadows never skip the search for casters.
        rhi::PipelineHandle ShadowBlocksPipeline;
        // View.Depth: only depth, with the position alone (scene.overdraw.hlsl) and by meshlet.
        rhi::PipelineHandle DepthPipeline;
        rhi::PipelineHandle DepthMeshletPipeline;
        // Culling meshlets: meshlet.test, .count, .plan and .emit.hlsl.
        rhi::PipelineHandle MeshletPipelines[4];
        // surface.meshlet.hlsl with scene.lit's pixel stage, and with its own (the Meshlets debug view).
        rhi::PipelineHandle LitMeshletPipeline;
        rhi::PipelineHandle MeshletViewPipeline;
        // The grid's lines (DebugLine).
        rhi::BufferHandle GridLines;
        uint32_t GridLineCount = 0;

        uint64_t NextDrawVersion() { return ++DrawVersion; }

        RenderTextureSlot* FindTexture(uint64_t id)
        {
            if (id == 0 || id > Textures.size())
                return nullptr;
            RenderTextureSlot& texture = Textures[static_cast<size_t>(id - 1)];
            return texture.Texture ? &texture : nullptr;
        }

        uint32_t TextureIndex(uint64_t id)
        {
            const RenderTextureSlot* texture = FindTexture(id);
            if (!texture)
                texture = FindTexture(WhiteTexture);
            return texture ? Device->BindlessIndex(texture->Texture) : 0;
        }

        const RenderMesh* FindMesh(uint64_t id) const
        {
            if (id == 0 || id > Meshes.size())
                return nullptr;
            const RenderMesh& mesh = Meshes[static_cast<size_t>(id - 1)];
            return mesh.Vertices ? &mesh : nullptr;
        }

        const RenderShader* FindShader(uint64_t id) const
        {
            if (id == 0 || id > Shaders.size())
                return nullptr;
            const RenderShader& shader = Shaders[static_cast<size_t>(id - 1)];
            return shader.Forward ? &shader : nullptr;
        }

        // A material shader whose pipelines are still compiling (its draws use the lit fallback meanwhile).
        bool ShaderPending(uint64_t id) const
        {
            return id != 0 && id <= Shaders.size() && Shaders[static_cast<size_t>(id - 1)].Pending;
        }

        // FindShader, plus compute pass shaders (no Forward pipeline; never used by material draws).
        const RenderShader* FindPassShader(uint64_t id) const
        {
            if (id == 0 || id > Shaders.size())
                return nullptr;
            const RenderShader& shader = Shaders[static_cast<size_t>(id - 1)];
            return shader.Forward || shader.Compute ? &shader : nullptr;
        }

        RenderWorld* FindWorld(uint64_t id)
        {
            if (id >= Worlds.size())
                return nullptr;
            RenderWorld& world = Worlds[static_cast<size_t>(id)];
            return world.Alive ? &world : nullptr;
        }

        RenderWorld& WorldOf(const RenderViewState& view)
        {
            RenderWorld* world = FindWorld(view.World);
            return world ? *world : Worlds[0];
        }

        RenderWorld& MainWorld() { return Worlds[0]; }

        const RenderMaterial* FindMaterial(uint64_t id) const
        {
            if (id == 0 || id > Materials.size())
                return nullptr;
            const RenderMaterial& material = Materials[static_cast<size_t>(id - 1)];
            return material.Alive ? &material : nullptr;
        }

        // What draws a material into shadow maps, empty when its shader leaves that pass out.
        rhi::PipelineHandle CasterPipeline(uint64_t material) const
        {
            const RenderMaterial* found = FindMaterial(material);
            const RenderShader* shader = found ? FindShader(found->Shader) : nullptr;
            if (shader && !HasFlag(shader->Tags, ShaderPassTags::ShadowCaster))
                return {};
            return shader && shader->Shadow ? shader->Shadow : ShadowPipeline;
        }

        // Whether draws with this material can be drawn by meshlet now. Asks for the pipelines of its shader when only they are
        // missing.
        bool MeshletMaterial(uint64_t id)
        {
            const RenderMaterial* material = FindMaterial(id);
            if (!material || !FindShader(material->Shader))
                return static_cast<bool>(LitMeshletPipeline);
            RenderShader& shader = Shaders[static_cast<size_t>(material->Shader - 1)];
            if (shader.MeshletForward && shader.MeshletGBuffer)
                return true;
            shader.MeshletWanted = shader.Code != nullptr;
            return false;
        }

        RenderViewState* FindView(uint64_t id)
        {
            for (RenderViewState& view : Views)
                if (view.Id == id)
                    return &view;
            return nullptr;
        }
    };

    // Frame blackboard: the surface being drawn and the colour of every view drawn or shown in this graph.
    struct FrameData
    {
        UISurfaceState* Surface = nullptr;
        rhi::Format SurfaceFormat = rhi::Format::Unknown;
        rg::TextureRef Backbuffer;
        std::vector<std::pair<uint64_t, rg::TextureRef>> ViewColors;
        // Render views are drawn in this graph (only in the main window's).
        bool DrawsViews = false;
    };

    // The lights of a world whose shadows some views share: Tiles has each pass light's first tile + 1 (0: none), negative
    // when it is the first of six cube tiles, CurvedShadowTiles more for the first of two curved ones. Views that
    // leave out what is hidden in the editor and those that don't share them only while nothing is hidden (EveryView).
    struct LightShadowSet
    {
        uint64_t World = 0;
        bool SkipHidden = false;
        bool EveryView = false;
        int32_t Tiles[shaders::MaxPassLights] = {};
    };

    // The blocks of a shadow map (rg::ShadowBlocks) in this frame's graph, and their bindless index (InvalidBindless: none).
    struct MapBlocks
    {
        rg::BufferRef Buffer;
        uint32_t Index = rhi::InvalidBindless;
    };

    // Frame blackboard, with light shadows only (LightShadows): the atlas and where the tiles' LightShadowTile records are.
    struct FrameLightShadows
    {
        rg::TextureRef Atlas;
        uint32_t Size = 0;
        MapBlocks Blocks;
        uint32_t Buffer = 0;
        uint32_t Offset = 0;
        std::vector<LightShadowSet> Sets;
    };

    // View blackboard: the view being drawn and its camera matrices. ViewProjection draws the scene: with temporal anti-aliasing it is
    // shifted by Shift (clip space, a part of a pixel, another one every frame), and so is the depth. SteadyViewProjection isn't: what
    // is drawn over the smoothed picture uses it. LastViewProjection: the steady one of the last frame.
    struct ViewData
    {
        RenderViewState* View = nullptr;
        rg::ViewKind Kind = rg::ViewKind::Scene;
        float ViewProjection[16] = {};
        float SteadyViewProjection[16] = {};
        float LastViewProjection[16] = {};
        float Shift[2] = {};
        // The new frame's share in View.TemporalAA, and whether it takes the past as it is.
        float TemporalShare = 1.0f;
        bool TemporalKeepsPast = false;
        // View.TemporalAA ran.
        bool Smoothed = false;
        char Group[64] = {};
    };

    // The view's targets: Color is the HDR scene colour up to View.OutputTransform, then the view's own sRGB texture (with
    // anti-aliasing: a texture like it until View.AntiAliasing)
    // (Output until then).
    struct ViewResources
    {
        rg::TextureRef Color;
        rg::TextureRef Depth;
        rg::TextureRef Output;
    };

    // The G-buffer of a view (View.GBuffer, or View.Surfaces in a forward view with bounce light), read by View.DeferredLighting and
    // xg.AmbientOcclusion.
    struct ViewGBuffer
    {
        rg::TextureRef Albedo;
        rg::TextureRef Normal;
        rg::TextureRef Material;
    };

    // On the blackboard of a view whose xg.AmbientOcclusion has bounce light.
    struct ViewBounceLight
    {
        float Intensity = 0.0f;
        float Radius = 0.0f;
        int32_t Samples = 0;
    };

    // On the blackboard of a forward view whose depth View.Depth drew before its lighting.
    struct ViewDepthDrawn
    {
    };

    // The view's sun shadow (View.Shadow): the texture with its cascades, the axes and the point they lie around, which light
    // casts it, and per cascade what PassConstants::ShadowCascades holds.
    struct ViewShadow
    {
        rg::TextureRef Map;
        MapBlocks Blocks;
        rg::SunAxes Axes;
        float Center[3] = {};
        uint32_t Count = 0;
        uint32_t Size = 0;
        uint32_t Light = 0;
        float Cascades[rg::MaxSunCascades][4] = {};
    };

    // A draw list culled on the GPU (View.Cull.*): the visible instances and one DrawIndexedArguments per bin. Passes that
    // draw it read both; empty when the list is culled on the CPU.
    struct CulledList
    {
        rg::BufferRef Work;
        rg::BufferRef Arguments;
        uint64_t Key = 0;
        // The draws the occlusion test added to an early list of the same draws.
        bool Late = false;
        // The bins drawn by meshlet: their index list and arguments (empty: none are).
        rg::BufferRef MeshletIndices;
        rg::BufferRef MeshletArguments;
        explicit operator bool() const { return static_cast<bool>(Work); }
    };

    // The parts of the view's sun shadow to draw this frame, planned once by the first feature that asks (Valid: it has one).
    struct SunPart
    {
        uint32_t Cascade = 0;
        rg::SunPiece Piece;
        float CullMatrix[16] = {};
        CulledList Culled;
    };

    struct SunPlan
    {
        bool Valid = false;
        bool Created = false;
        // Every tile is drawn whole.
        bool All = false;
        // Soft shadows read blocks of its map.
        bool Blocks = false;
        rg::SunView* Held = nullptr;
        ViewShadow Shadow;
        float Matrices[rg::MaxSunCascades][16] = {};
        std::vector<SunPart> Parts;
    };

    struct ViewCulls
    {
        CulledList Scene;
        CulledList Materials;
        // With occlusion culling Scene holds only what was visible last frame, and passes that draw the scene draw this
        // one too. Empty until the first of them added the occlusion passes (ViewOcclusion::Done).
        CulledList SceneLate;
    };

    // Drawing the view's scene by meshlet, planned with its occlusion culling: what the late steps still need.
    struct ViewMeshlets
    {
        rg::BufferRef Work;
        rg::BufferRef History;
        rg::BufferRef Indices;
        rg::BufferRef LateArguments;
        uint32_t LateArgumentsIndex = 0;
        shaders::CullConstants Cull = {};
        shaders::OcclusionConstants Test = {};
        explicit operator bool() const { return static_cast<bool>(Work); }
    };

    // Occlusion culling of the view's scene draws, planned by View.Cull: what the passes between the early and the late
    // scene draws need.
    struct ViewOcclusion
    {
        bool Done = false;
        CulledList Late;
        rg::BufferRef Pyramid;
        rg::BufferRef History;
        shaders::CullConstants Cull = {};
        shaders::OcclusionConstants Test = {};
        ViewMeshlets Meshlets;
    };

    // The view-projection of a camera (row vectors, depth 0..1); orthographicSize is half the height it sees, 0 for a perspective one.
    void ViewProjectionLH(const RenderViewCamera& camera, float aspect, float orthographicSize, float out[16]);

    class ExternalFeatures;

    // XG_RenderSetupApi::DrawObjects on a pass the setup added: reads the view's shadow map and the render textures its
    // materials sample, writes color and depth (loaded; both become the written versions) and records the view's scene
    // and material draws whose shader has any of tags (0 = Forward), with material in place of their own when it isn't 0.
    void DeclareObjectDraws(rg::ViewSetup& setup, rg::PassBuilder& pass, RenderResources& resources, rg::TextureRef& color, rg::TextureRef& depth,
        uint32_t tags, uint64_t material, uint32_t flags = 0);

    // The built-in pipeline: frame-scoped LightShadows (the shadow atlas of point and spot lights, before all views), view-scoped View.Cull (GPU culling of long draw lists), View.Shadow, View.Clear, View.Depth (only for a feature in the next gap),
    // the gap BeforeLighting, View.Lit, View.Materials, View.Scene,
    // View.Velocity, the gap AfterOpaque, View.TemporalAA, the gap BeforePost (render features of modules, on the HDR colour), View.OutputTransform, View.AntiAliasing, the
    // gap AfterPost, View.Grid, View.DebugLines, the gap Overlay, View.UI (the game's) and the frame-scoped UI (the editor's).
    void AddForwardFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external);

    // The deferred pipeline (xg.Deferred): LightShadows, View.Cull, View.Shadow, View.Clear, View.Lit, View.GBuffer (surface
    // shaders with a G-buffer stage), View.DeferredLighting, then View.Materials and View.Scene for the draws the
    // G-buffer can't take, and the same gaps, output transform, overlays and UI as the forward pipeline.
    void AddDeferredFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external);
    // What a render texture without a camera is drawn with: View.Clear and View.UI.
    void AddScreenFeatures(rg::RenderPipeline& pipeline, RenderResources& resources);

}
