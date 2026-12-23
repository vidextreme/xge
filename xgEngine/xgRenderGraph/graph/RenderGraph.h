// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The render graph: passes declare what they read and write, the compiler culls passes nothing needs, orders them,
// computes resource lifetimes and plans every barrier. It never touches a device, so it's tested headless
// (tools/verify/xgRenderGraphVerify); GraphExecutor runs a compiled graph through the RHI.
//
// Resources are versioned: every write returns a new version, and reads name the version they need. Imported resources
// (surfaces, render view targets, readback buffers) live outside the graph and their writes are always kept; transient
// textures are created by the graph and come from the executor's pool.
#pragma once
#include "rhi/xgRHI.h"
#include <cstdint>
#include <functional>
#include <string>
#include <vector>

namespace xg::rg {

    struct TextureRef
    {
        uint32_t Index = UINT32_MAX;
        uint32_t Version = 0;
        explicit operator bool() const { return Index != UINT32_MAX; }
        bool operator==(const TextureRef&) const = default;
    };

    struct BufferRef
    {
        uint32_t Index = UINT32_MAX;
        uint32_t Version = 0;
        explicit operator bool() const { return Index != UINT32_MAX; }
        bool operator==(const BufferRef&) const = default;
    };

    enum class PassType : uint8_t { Raster = 0, Compute, Copy };

    // Absolute: Width x Height. RenderRelative: Scale times the graph's render size (which already includes the
    // resolution scale).
    enum class SizeMode : uint8_t { Absolute = 0, RenderRelative };

    struct TextureInfo
    {
        const char* Name = "Transient";
        SizeMode Size = SizeMode::RenderRelative;
        uint32_t Width = 0;
        uint32_t Height = 0;
        float Scale = 1.0f;
        rhi::Format Format = rhi::Format::RGBA8Unorm;
        rhi::Format TargetFormat = rhi::Format::Unknown;
        uint32_t MipCount = 1;
    };

    // How a pass uses a texture. Attachments carry their load/store ops; the rest are plain accesses. StorageWrite is a
    // compute pass writing through the storage view: Load keeps the contents (read-modify-write), anything else
    // overwrites them. A buffer's StorageWrite is a compute pass reading and writing through XGRWBuffers; what it doesn't
    // write keeps its contents.
    enum class TextureAccess : uint8_t { ShaderRead = 0, ColorWrite, DepthWrite, DepthRead, CopySrc, CopyDst, StorageWrite };
    enum class BufferAccess : uint8_t { Vertex = 0, Index, Uniform, Indirect, CopySrc, CopyDst, HostRead, ShaderRead, StorageWrite };

    struct TextureUse
    {
        uint32_t Resource = 0;
        uint32_t Version = 0;
        TextureAccess Access = TextureAccess::ShaderRead;
        rhi::LoadOp Load = rhi::LoadOp::Load;
        rhi::StoreOp Store = rhi::StoreOp::Store;
        float Clear[4] = {};
        // Index of the attachment within the pass (colour attachments only).
        uint8_t Slot = 0;
    };

    struct BufferUse
    {
        uint32_t Resource = 0;
        uint32_t Version = 0;
        BufferAccess Access = BufferAccess::Vertex;
    };

    // One planned transition. Before == After on a writable state is a write-after-write dependency between two passes
    // (the executor drops it when it merges them into one render pass). Discard: the old contents aren't needed.
    struct Barrier
    {
        bool IsBuffer = false;
        uint32_t Resource = 0;
        uint32_t Before = 0;
        uint32_t After = 0;
        bool Discard = false;
    };

    class PassContext;
    using PassExecute = std::function<void(PassContext&)>;

    struct Pass
    {
        std::string Name;
        // Passes with the same group are wrapped in one GPU event ("Render View 3 (800x600)").
        std::string Group;
        PassType Type = PassType::Raster;
        bool SideEffect = false;
        // The module that declared the pass (render features of modules); 0 for the renderer's own passes.
        uint32_t Owner = 0;
        // The pipeline feature that declared the pass (a base pipeline feature's name, a render feature instance's name)
        // and the render feature instance id (0 for the base pipeline's own features).
        std::string Feature;
        uint64_t FeatureId = 0;
        // Execute calls code that must run on the thread that calls GraphExecutor::Execute (render features of other
        // modules, managed code): with parallel recording it's encoded there first and replayed in its chunk.
        bool MainThread = false;
        std::vector<TextureUse> Textures;
        std::vector<BufferUse> Buffers;
        PassExecute Execute;
    };

    struct TextureResource
    {
        TextureInfo Info;
        std::string Name;
        bool Imported = false;
        rhi::TextureHandle Texture;
        rhi::SurfaceHandle Surface;
        rhi::TextureState Initial = rhi::TextureState::Undefined;
        rhi::TextureState Final = rhi::TextureState::Undefined;
        uint32_t Width = 0;
        uint32_t Height = 0;
        uint32_t LatestVersion = 0;
        rhi::TextureUsage Usage = rhi::TextureUsage::None;
        uint32_t FirstPass = UINT32_MAX;
        uint32_t LastPass = 0;
    };

    struct BufferResource
    {
        std::string Name;
        rhi::BufferHandle Buffer;
        uint64_t Size = 0;
        rhi::BufferState Initial = rhi::BufferState::Undefined;
        rhi::BufferState Final = rhi::BufferState::Undefined;
        uint32_t LatestVersion = 0;
        uint32_t FirstPass = UINT32_MAX;
        uint32_t LastPass = 0;
    };

    class RenderGraph;

    class PassBuilder
    {
    public:
        TextureRef CreateTexture(const TextureInfo& info);
        void Read(TextureRef texture, TextureAccess access = TextureAccess::ShaderRead);
        // Colour attachment write: returns the new version. clear is used with LoadOp::Clear.
        TextureRef WriteColor(TextureRef texture, rhi::LoadOp load, const float* clear = nullptr, rhi::StoreOp store = rhi::StoreOp::Store);
        TextureRef WriteDepth(TextureRef texture, rhi::LoadOp load, float clear = 1.0f, rhi::StoreOp store = rhi::StoreOp::Store);
        // Depth test without depth writes: attached with LoadOp::Load.
        void ReadDepth(TextureRef texture);
        TextureRef CopyTo(TextureRef texture);
        // Compute passes only: a transient texture written through its storage view; returns the new version.
        TextureRef WriteStorage(TextureRef texture, rhi::LoadOp load);
        void Read(BufferRef buffer, BufferAccess access);
        BufferRef Write(BufferRef buffer, BufferAccess access);
        void SideEffect();
        void SetGroup(const char* group);
        void SetOwner(uint32_t owner);
        void SetFeature(const char* feature, uint64_t featureId);
        void SetExecute(PassExecute execute);
        void SetMainThread();
        uint32_t Index() const { return _pass; }

    private:
        friend class RenderGraph;
        PassBuilder(RenderGraph& graph, uint32_t pass) : _graph(graph), _pass(pass) {}
        RenderGraph& _graph;
        uint32_t _pass;
    };

    // What the compiler produced; indexed like the graph's passes and resources.
    struct CompiledGraph
    {
        bool Valid = false;
        std::vector<uint32_t> Order;
        std::vector<bool> Culled;
        // Barriers before each pass in Order (same indexing as Order).
        std::vector<std::vector<Barrier>> Before;
        // Transitions of imported resources to their final states, after the last pass.
        std::vector<Barrier> After;
        uint64_t Hash = 0;
    };

    class RenderGraph
    {
    public:
        // Starts a new frame of declarations. renderWidth/Height are already scaled by the resolution scale.
        void Reset(uint32_t renderWidth = 0, uint32_t renderHeight = 0);

        // targetFormat: the texture's colour target view format when it differs from format (an sRGB view of UNORM).
        TextureRef ImportTexture(const char* name, rhi::TextureHandle texture, uint32_t width, uint32_t height, rhi::Format format,
            rhi::TextureState initial, rhi::TextureState final, rhi::Format targetFormat = rhi::Format::Unknown);
        // A surface's acquired image: the backend transitions it, so the graph plans no barriers for it.
        TextureRef ImportSurface(const char* name, rhi::SurfaceHandle surface, uint32_t width, uint32_t height, rhi::Format format);
        BufferRef ImportBuffer(const char* name, rhi::BufferHandle buffer, uint64_t size, rhi::BufferState initial, rhi::BufferState final);

        PassBuilder AddPass(const char* name, PassType type = PassType::Raster);
        // A transient texture that no pass has written yet (the same as PassBuilder::CreateTexture).
        TextureRef CreateTexture(const TextureInfo& info);
        // A builder for a pass declared earlier this frame.
        PassBuilder EditPass(uint32_t pass) { return PassBuilder(*this, pass); }

        // What has been declared so far; Restore drops every pass, resource, write and error declared after it (a
        // render feature that failed half way).
        struct Checkpoint
        {
            size_t Passes = 0;
            size_t Textures = 0;
            size_t Buffers = 0;
            size_t Errors = 0;
            std::vector<uint32_t> TextureVersions;
            std::vector<uint32_t> BufferVersions;
        };
        Checkpoint Save() const;
        void Restore(const Checkpoint& checkpoint);

        // Culls, orders and plans barriers. Reuses the previous result when the structure hash is unchanged, or one of
        // the last CacheCapacity results with the same hash (a frame shape seen recently: a panel shown again, a render
        // texture that updates every few frames). On failure the errors are kept (Errors()) and the graph must not
        // execute.
        bool Compile();

        const CompiledGraph& Compiled() const { return _compiled; }
        const std::vector<std::string>& Errors() const { return _errors; }
        // True when the last Compile rebuilt the plan instead of reusing it; RecompileReason says why.
        bool Recompiled() const { return _recompiled; }
        const char* RecompileReason() const { return _recompileReason; }
        // The last Compile took a result from the cache (not the previous frame's).
        bool FromCache() const { return _fromCache; }
        // Compiles that reused a result (the previous one or a cached one) and compiles that built one.
        uint64_t CacheHits() const { return _cacheHits; }
        uint64_t CacheMisses() const { return _cacheMisses; }
        size_t CachedCount() const { return _cache.size(); }
        static constexpr size_t CacheCapacity = 8;
        uint64_t StructureHash() const;

        const std::vector<Pass>& Passes() const { return _passes; }
        const std::vector<TextureResource>& TextureResources() const { return _textures; }
        const std::vector<BufferResource>& BufferResources() const { return _buffers; }
        uint32_t RenderWidth() const { return _renderWidth; }
        uint32_t RenderHeight() const { return _renderHeight; }

        // A readable listing of passes, accesses, culling and barriers.
        std::string Dump() const;

        // The feature new passes are declared by (Pass::Feature), until the next call; nullptr clears it.
        void SetFeature(const char* feature, uint64_t featureId = 0);

    private:
        friend class PassBuilder;
        void Error(const char* format, ...);
        bool Validate();
        void Cull();
        void PlanBarriers();
        void ResolveSizes();

        std::vector<Pass> _passes;
        std::vector<TextureResource> _textures;
        std::vector<BufferResource> _buffers;
        std::vector<std::string> _errors;
        CompiledGraph _compiled;
        // Earlier valid results, least recently used first.
        std::vector<CompiledGraph> _cache;
        uint64_t _cacheHits = 0;
        uint64_t _cacheMisses = 0;
        bool _fromCache = false;
        uint32_t _renderWidth = 0;
        uint32_t _renderHeight = 0;
        bool _recompiled = false;
        const char* _recompileReason = "";
        std::string _feature;
        uint64_t _featureId = 0;
    };

    // Given to a pass's execute callback: the command list and the physical objects behind the pass's references.
    class PassContext
    {
    public:
        virtual ~PassContext() = default;
        virtual rhi::CommandList& Commands() = 0;
        virtual rhi::TextureHandle Texture(TextureRef texture) const = 0;
        virtual rhi::BufferHandle Buffer(BufferRef buffer) const = 0;
        virtual uint32_t BindlessIndex(TextureRef texture) const = 0;
        // The render area of the pass's attachments; for compute passes, the size of the first texture it writes (0 for
        // none).
        virtual uint32_t Width() const = 0;
        virtual uint32_t Height() const = 0;
        // The storage index of a texture the pass writes with WriteStorage (InvalidBindless otherwise).
        virtual uint32_t StorageIndex(TextureRef texture) const = 0;
    };

    rhi::TextureState StateOf(TextureAccess access);
    rhi::BufferState StateOf(BufferAccess access);
    const char* NameOf(rhi::TextureState state);
    const char* NameOf(rhi::BufferState state);

}
