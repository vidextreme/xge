// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The renderer features, written once over the RHI: UI on every surface, render views (grid, test cube, lit meshes,
// material draws, flags, projection, no-clear) and readback. A backend DLL creates its rhi::Device and hands it here.
#pragma once
#include <map>
#include <string>
#include "xgRenderer.h"
#include "rhi/xgRHI.h"
#include <memory>
#include <vector>

namespace xg {

    class RendererCore : public Renderer {
    public:
        // name: the log prefix ("RendererVulkan").
        RendererCore(std::unique_ptr<rhi::Device> device, const char* name);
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
        void DestroyMesh(uint64_t id) override;
        void SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count) override;
        ShaderFormat GetShaderFormat() const override;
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
        // Texture ids index _textures (render views share the table, so a view id is a UI texture id).
        struct TextureSlot
        {
            rhi::TextureHandle Texture;
            int32_t Width = 0;
            int32_t Height = 0;
            // Created by CreateTexture (any format, mips): not updatable with UpdateUITexture.
            bool Sampled = false;
        };

        struct UISurface
        {
            uint64_t Id = 0;
            rhi::SurfaceHandle Surface;
            std::vector<UIVertex> Vertices;
            std::vector<uint16_t> Indices;
            std::vector<UIDrawCommand> Commands;
            float Display[4] = {};
            float Scale[2] = { 1.0f, 1.0f };
        };

        struct RenderView
        {
            uint64_t Id = 0;
            rhi::TextureHandle Depth;
            bool DepthUsed = false;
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

        struct Mesh
        {
            rhi::BufferHandle Vertices;
            rhi::BufferHandle Indices;
            uint32_t IndexCount = 0;
            IndexFormat Format = IndexFormat::UInt16;
        };

        // Materials have no GPU object of their own: their constants (params + bindless texture indices) are written into
        // the frame's upload memory per draw, so updates never touch what a frame in flight reads.
        struct Material
        {
            bool Alive = false;
            uint64_t Shader = 0;
            uint64_t Textures[MaterialTextureSlots] = {};
            float Params[MaterialParamFloats] = {};
        };

        bool CreateBuiltinPipelines();
        rhi::PipelineHandle UIPipeline(rhi::Format format);
        rhi::ShaderBytecode Bytecode(const void* dxil, uint64_t dxilSize, const uint32_t* spirv, uint64_t spirvSize) const;
        bool CreateStaticBuffer(const void* data, uint64_t size, rhi::BufferUsage usage, rhi::BufferState state, const char* name, rhi::BufferHandle& buffer);
        bool UploadTexture(rhi::TextureHandle texture, const TextureMip* mips, uint32_t mipCount, uint32_t width, uint32_t height, bool firstUpload);

        bool DrawSurface(UISurface& surface, bool withRenderViews);
        void RecordUI(rhi::CommandList& commands, UISurface& surface, rhi::Format format, uint32_t width, uint32_t height);
        void StoreDrawList(UISurface& surface, const UIDrawList* list);
        UISurface* FindSurface(uint64_t id);

        void RecordRenderViews(rhi::CommandList& commands);
        void RecordSceneDraws(rhi::CommandList& commands, const std::vector<SceneDraw>& draws, const float* viewProjection, bool skipEditorHidden);
        void RecordLitMesh(rhi::CommandList& commands, const Mesh& mesh, const float* world, const float* viewProjection, uint32_t texture);
        bool CreateRenderViewTargets(RenderView& view, uint32_t width, uint32_t height);
        RenderView* FindRenderView(uint64_t id);

        TextureSlot* FindTexture(uint64_t id);
        uint32_t TextureIndex(uint64_t id);
        Mesh* FindMesh(uint64_t id);
        rhi::PipelineHandle* FindShader(uint64_t id);
        Material* FindMaterial(uint64_t id);
        void LogFrameStats(double cpuMs);

        static constexpr uint32_t MaxTextures = 512;
        static constexpr uint32_t MaxRenderViews = 16;
        static constexpr rhi::Format ViewColorFormat = rhi::Format::RGBA8Unorm;
        // Render views write linear colour through an sRGB target view of their UNORM colour texture.
        static constexpr rhi::Format ViewTargetFormat = rhi::Format::RGBA8Srgb;
        static constexpr rhi::Format DepthFormat = rhi::Format::D32Float;

        std::unique_ptr<rhi::Device> _device;
        const char* _name;
        bool _failed = false;

        UISurface _main;
        std::vector<std::unique_ptr<UISurface>> _surfaces;
        uint64_t _nextSurfaceId = 1;
        float _clearColor[4] = { 0.1f, 0.2f, 0.4f, 1.0f };

        std::vector<TextureSlot> _textures;
        std::vector<uint32_t> _freeTextureSlots;
        uint64_t _whiteTexture = 0;

        std::vector<std::pair<rhi::Format, rhi::PipelineHandle>> _uiPipelines;
        rhi::PipelineHandle _linePipeline;
        rhi::PipelineHandle _texturedPipeline;
        rhi::PipelineHandle _litPipeline;
        rhi::BufferHandle _lineVertices;
        uint32_t _lineVertexCount = 0;
        rhi::BufferHandle _cubeVertices;
        uint32_t _cubeVertexCount = 0;

        std::vector<RenderView> _renderViews;
        std::vector<Mesh> _meshes;
        std::vector<uint32_t> _freeMeshes;
        std::vector<rhi::PipelineHandle> _shaders;
        std::vector<uint32_t> _freeShaders;
        std::vector<Material> _materials;
        std::vector<uint32_t> _freeMaterials;
        std::vector<SceneDraw> _sceneDraws;

        bool _statsEnabled = false;
        uint64_t _statsFrames = 0;
        double _statsCpuMs = 0.0;
        double _statsWaitMs = 0.0;
    };

}
