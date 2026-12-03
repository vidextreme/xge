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
#include "graph/DrawSource.h"
#include "graph/RenderGraph.h"
#include "graph/RenderPipeline.h"
#include <vector>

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
    };

    // A surface shader's pipelines: the forward pass and the shadow caster (depth only; empty: the built-in one).
    struct RenderShader
    {
        rhi::PipelineHandle Forward;
        rhi::PipelineHandle Shadow;
        ShaderPassTags Tags = ShaderPassTags::Default;
        // A fullscreen pass shader (//@pass fullscreen): Forward is its pipeline, which no material draw uses.
        bool Fullscreen = false;
    };

    // What a view draws and how it is lit: world 0 is the scene, the others belong to previews.
    struct RenderWorld
    {
        bool Alive = false;
        std::vector<SceneDraw> Draws;
        std::vector<SceneLight> Lights;
        SceneEnvironment Environment = {};
        bool HasEnvironment = false;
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

    // One invalidation signal per view that every history read checks (TAA, auto-exposure, accumulation).
    struct ViewHistory
    {
        uint64_t Generation = 0;
        const char* Reason = "created";
        RenderViewCamera LastCamera = {};
        uint32_t LastWidth = 0;
        uint32_t LastHeight = 0;
        float LastOrthographicSize = 0.0f;
        bool Valid = false;

        void Invalidate(const char* reason)
        {
            ++Generation;
            Reason = reason;
        }
    };

    struct RenderViewState
    {
        uint64_t Id = 0;
        uint32_t Width = 0;
        uint32_t Height = 0;
        // The camera the view renders with this frame: OwnCamera, or the main scene camera (RenderViewFlags::UseMainCamera).
        RenderViewCamera Camera = {};
        RenderViewCamera OwnCamera = {};
        uint64_t Texture = 0;
        // The render world it shows (0: the scene).
        uint64_t World = 0;
        RenderViewTextureMode Mode = RenderViewTextureMode::Color;
        std::vector<RenderViewDraw> Draws;
        std::vector<SceneDraw> MaterialDraws;
        RenderViewFlags Flags = RenderViewFlags::None;
        float OrthographicSize = 0.0f;
        float OwnOrthographicSize = 0.0f;
        // The main scene camera asks for no clear (as RenderViewFlags::NoClear).
        bool CameraNoClear = false;
        ViewHistory History;
        // Scene and material draws of the last frame, after culling against the view.
        uint32_t Drawn = 0;
        uint32_t Culled = 0;
    };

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
        static constexpr rhi::Format DepthFormat = rhi::Format::D32Float;

        rhi::Device* Device = nullptr;

        std::vector<RenderTextureSlot> Textures;
        uint64_t WhiteTexture = 0;
        std::vector<RenderMesh> Meshes;
        std::vector<RenderShader> Shaders;
        std::vector<RenderMaterial> Materials;
        std::vector<RenderViewState> Views;
        std::vector<RenderWorld> Worlds;
        std::vector<SceneCamera> Cameras;
        std::vector<DebugLine> DebugLines;
        float ClearColor[4] = { 0.1f, 0.2f, 0.4f, 1.0f };
        // Scratch of the draw sort (one view's pass at a time).
        std::vector<rg::DrawItem> DrawItems;
        std::vector<rg::DrawItem> DrawScratch;

        rhi::PipelineHandle LinePipeline;
        rhi::PipelineHandle OverlayLinePipeline;
        rhi::PipelineHandle TexturedPipeline;
        rhi::PipelineHandle LitPipeline;
        // The built-in shadow caster: the lit vertex stage, depth only, with depth bias.
        rhi::PipelineHandle ShadowPipeline;
        // pass.copy.hlsl: copies a texture (bindless index in the first push constant) into the target.
        rhi::PipelineHandle CopyPipeline;
        rhi::BufferHandle LineVertices;
        uint32_t LineVertexCount = 0;
        rhi::BufferHandle CubeVertices;
        uint32_t CubeVertexCount = 0;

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
    };

    // View blackboard: the view being drawn, its camera matrices and its targets (latest versions).
    struct ViewData
    {
        RenderViewState* View = nullptr;
        rg::ViewKind Kind = rg::ViewKind::Scene;
        float ViewProjection[16] = {};
        char Group[64] = {};
    };

    struct ViewResources
    {
        rg::TextureRef Color;
        rg::TextureRef Depth;
    };

    // The view's sun shadow (View.Shadow): the map, the world-to-shadow-clip matrix and which light casts it.
    struct ViewShadow
    {
        rg::TextureRef Map;
        float Matrix[16] = {};
        uint32_t Size = 0;
        uint32_t Light = 0;
    };

    class ExternalFeatures;

    // The built-in pipeline: view-scoped View.Shadow, View.Clear, View.TestCube, View.Lit, View.Materials, View.Scene,
    // the gaps AfterOpaque, BeforePost and AfterPost (render features of modules), View.Grid, View.DebugLines, the gap
    // Overlay and the frame-scoped UI.
    void AddForwardFeatures(rg::RenderPipeline& pipeline, RenderResources& resources, ExternalFeatures& external);

}
