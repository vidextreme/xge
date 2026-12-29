// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The internal render hardware interface. Renderer features (xgRenderGraph) record through it; each backend DLL
// implements it. It never crosses a module boundary: renderer DLLs link xgRenderGraph statically.
//
// Model:
//   - Objects are generation-checked handles. Destroy* is deferred: the backend frees the object once the GPU has passed
//     the frame that last used it.
//   - Every texture created with TextureUsage::Sampled has a bindless index (BindlessIndex) into the global texture array
//     that shaders index (set 0 binding 0 on Vulkan). Samplers are fixed: 0 linear clamp, 1 linear wrap,
//     2 anisotropic wrap (16x, or the device's highest).
//   - One pipeline layout for every graphics pipeline: 128 bytes of push constants, the bindless set, one per-draw
//     constants block (SetConstants, set 1 binding 0 on Vulkan, b1 on DX12) and one per-pass block (SetPassConstants,
//     set 1 binding 1 on Vulkan, b2 on DX12), both carved from the frame's upload memory. A list that sets draw constants
//     before any pass constants gets zeroed pass constants.
//   - Textures created with TextureUsage::Storage also have a storage index (StorageIndex) into the global storage
//     image array compute shaders write (RWTexture2D<float4> XGStorage[], set 0 binding 2 on Vulkan, u0 space2 on DX12).
//     Storage views use the texture's Format, so an sRGB texture can't be one; a UNORM texture with an sRGB target view
//     is written raw (the shader encodes).
//   - Buffers created with BufferUsage::Storage have a buffer index (BufferIndex) into the global raw buffer array
//     shaders read (ByteAddressBuffer XGBuffers[], set 0 binding 3 on Vulkan, t0 space3 on DX12). The frame's upload
//     memory is one, so a TransientSlice can be read at BufferIndex(slice.Buffer) + slice.Offset.
//   - Device buffers created with BufferUsage::StorageWrite (which includes Storage) can also be written by compute shaders,
//     at the same index (RWByteAddressBuffer XGRWBuffers[], set 0 binding 3 on Vulkan, u0 space3 on DX12), in
//     BufferState::Storage. buffer.common.hlsli declares both arrays.
//   - Compute pipelines share the layout: push constants and both constants blocks work the same after BindPipeline
//     binds one; Dispatch runs it.
//   - Barriers are explicit, in TextureState/BufferState terms (stage + access + layout on Vulkan). Storage -> Storage
//     is a write-after-write barrier between two dispatches, for textures and buffers.
//   - Viewports are given in top-left pixel space; the backend applies its own clip-space convention.
//   - Placed textures (Capabilities::PlacedTextures) live at an offset in a heap the caller owns, so textures whose
//     lifetimes don't overlap can share memory. A placed texture's first use after another one used its memory starts
//     with AliasTexture; destroy its placed textures before the heap.
//   - CreateGraphicsPipeline and CreateComputePipeline may run on any thread, alongside each other and the render
//     thread's recording. Every other Device call stays on the render thread, DestroyPipeline included, except
//     AllocateTransient.
//   - Command lists from BeginCommands may record on other threads (parallel recording), one thread per list at a time.
//     While they do, their recording, AllocateTransient and WriteTimestamp may run concurrently; the render thread
//     creates and destroys nothing but pipelines until they're done. Lists submitted together run in order.
#pragma once
#include <cstdint>
#include <map>
#include <string>
#include <type_traits>
#include <vector>
#include "xgRenderer.h"

namespace xg { class Window; }

namespace xg::rhi {

    inline constexpr uint32_t FramesInFlight = 2;
    // GPU timestamps one frame can write (CommandList::WriteTimestamp).
    inline constexpr uint32_t MaxTimestamps = 1024;
    inline constexpr uint32_t PushConstantBytes = 128;
    inline constexpr uint32_t MaxConstantsBytes = 256;
    inline constexpr uint32_t MaxPassConstantsBytes = 1024;
    // Colour attachments of one render pass (a G-buffer): Color plus up to MaxColorTargets - 1 extra texture targets.
    inline constexpr uint32_t MaxColorTargets = 4;
    inline constexpr uint32_t SamplerLinearClamp = 0;
    inline constexpr uint32_t SamplerLinearWrap = 1;
    inline constexpr uint32_t SamplerAnisotropicWrap = 2;
    inline constexpr uint32_t SamplerCount = 3;
    inline constexpr uint32_t MaxAnisotropy = 16;
    inline constexpr uint32_t InvalidBindless = UINT32_MAX;
    inline constexpr uint32_t MaxStorageTextures = 256;
    inline constexpr uint32_t MaxBindlessBuffers = 1024;

    enum class Format : uint32_t
    {
        Unknown = 0,
        RGBA8Unorm,
        RGBA8Srgb,
        BGRA8Unorm,
        BGRA8Srgb,
        BC1Unorm,
        BC1Srgb,
        BC3Unorm,
        BC3Srgb,
        BC4Unorm,
        BC5Unorm,
        D32Float,
        R32G32Float,
        R32G32B32Float,
        R32G32B32A32Float,
        RGBA16Float,
        RG8Unorm,
        RG16Float,
    };

    // Bytes per texel of an uncompressed format (BC formats and Unknown: 0).
    inline uint32_t TexelBytes(Format format)
    {
        switch (format)
        {
        case Format::RGBA8Unorm: case Format::RGBA8Srgb: case Format::BGRA8Unorm: case Format::BGRA8Srgb: case Format::D32Float: case Format::RG16Float: return 4;
        case Format::RG8Unorm: return 2;
        case Format::R32G32Float: case Format::RGBA16Float: return 8;
        case Format::R32G32B32Float: return 12;
        case Format::R32G32B32A32Float: return 16;
        default: return 0;
        }
    }

    // Row pitch alignment of CopyTextureRegionToBuffer (and its offsets' alignment).
    constexpr uint32_t ReadbackPitchAlignment = 256;
    constexpr uint32_t ReadbackPlacementAlignment = 512;

    inline uint32_t ReadbackPitch(Format format, uint32_t width)
    {
        const uint32_t bytes = TexelBytes(format) * width;
        return (bytes + ReadbackPitchAlignment - 1) / ReadbackPitchAlignment * ReadbackPitchAlignment;
    }

    enum class BufferUsage : uint32_t
    {
        None = 0,
        Vertex = 1u << 0,
        Index = 1u << 1,
        Uniform = 1u << 2,
        Storage = 1u << 3,
        Indirect = 1u << 4,
        CopySrc = 1u << 5,
        CopyDst = 1u << 6,
        AccelerationStructure = 1u << 7,
        StorageWrite = 1u << 8,
    };

    enum class TextureUsage : uint32_t
    {
        None = 0,
        Sampled = 1u << 0,
        ColorTarget = 1u << 1,
        DepthTarget = 1u << 2,
        CopySrc = 1u << 3,
        CopyDst = 1u << 4,
        Storage = 1u << 5,
    };

    template <typename T> requires std::is_enum_v<T>
    constexpr T operator|(T a, T b) { return static_cast<T>(static_cast<uint32_t>(a) | static_cast<uint32_t>(b)); }
    template <typename T> requires std::is_enum_v<T>
    constexpr bool Any(T value, T flag) { return (static_cast<uint32_t>(value) & static_cast<uint32_t>(flag)) != 0; }

    // Device: GPU only (filled through copies). Upload: CPU-written, persistently mapped. Readback: CPU-read, mapped.
    enum class MemoryKind : uint32_t
    {
        Device = 0,
        Upload = 1,
        Readback = 2,
    };

    enum class TextureState : uint32_t
    {
        Undefined = 0,
        ShaderRead,
        ColorTarget,
        DepthTarget,
        CopySrc,
        CopyDst,
        // Compute shader reads and writes through the storage view (UNORDERED_ACCESS, Vulkan GENERAL).
        Storage,
    };

    enum class BufferState : uint32_t
    {
        Undefined = 0,
        Vertex,
        Index,
        Uniform,
        CopySrc,
        CopyDst,
        HostRead,
        Indirect,
        ShaderRead,
        // Compute shader reads and writes through XGRWBuffers.
        Storage,
        // Vertex and ShaderRead at once: a vertex buffer that shaders also read through XGBuffers.
        VertexShaderRead,
    };

    enum class LoadOp : uint32_t { Load = 0, Clear, DontCare };
    enum class StoreOp : uint32_t { Store = 0, DontCare };
    enum class Topology : uint32_t { TriangleList = 0, LineList };

    // Opaque: source alpha blending of colour, then Alpha keeps one-minus-source-alpha in the target's alpha (UI), and
    // AlphaReplaceAlpha writes the source alpha (scene lines).
    // Additive: source plus destination, colour and alpha.
    enum class BlendMode : uint32_t { Opaque = 0, Alpha, AlphaReplaceAlpha, Additive };

    struct BufferHandle { uint32_t Id = 0; explicit operator bool() const { return Id != 0; } bool operator==(const BufferHandle&) const = default; };
    struct TextureHandle { uint32_t Id = 0; explicit operator bool() const { return Id != 0; } bool operator==(const TextureHandle&) const = default; };
    struct PipelineHandle { uint32_t Id = 0; explicit operator bool() const { return Id != 0; } bool operator==(const PipelineHandle&) const = default; };
    struct SurfaceHandle { uint32_t Id = 0; explicit operator bool() const { return Id != 0; } bool operator==(const SurfaceHandle&) const = default; };
    struct HeapHandle { uint32_t Id = 0; explicit operator bool() const { return Id != 0; } bool operator==(const HeapHandle&) const = default; };

    // The memory a placed texture needs. TypeBits: the heap kinds that can hold it (Vulkan memory types, 1 on DX12);
    // a heap created with some of these bits can place it.
    struct MemoryRequirements
    {
        uint64_t Size = 0;
        uint64_t Alignment = 0;
        uint32_t TypeBits = 0;
    };

    struct BufferDesc
    {
        uint64_t Size = 0;
        BufferUsage Usage = BufferUsage::None;
        MemoryKind Memory = MemoryKind::Device;
        const char* DebugName = nullptr;
    };

    // TargetFormat: the format the colour target view uses when it differs from Format (an sRGB target over a UNORM
    // texture the UI samples). Unknown = Format.
    struct TextureDesc
    {
        uint32_t Width = 1;
        uint32_t Height = 1;
        uint32_t MipCount = 1;
        rhi::Format Format = rhi::Format::RGBA8Unorm;
        rhi::Format TargetFormat = rhi::Format::Unknown;
        TextureUsage Usage = TextureUsage::Sampled;
        const char* DebugName = nullptr;
    };

    struct ShaderBytecode
    {
        const void* Code = nullptr;
        uint64_t Size = 0;
    };

    // Semantic: the HLSL input semantic with its index ("TEXCOORD0"); DXIL input layouts bind by it, SPIR-V by Location.
    struct VertexAttribute
    {
        uint32_t Location = 0;
        rhi::Format Format = rhi::Format::Unknown;
        uint32_t Offset = 0;
        const char* Semantic = nullptr;
    };

    // PS may be empty (depth-only pipelines); ColorFormat Unknown means no colour attachment. ExtraColorFormats are the
    // formats of SV_Target1.. (the leading ones that aren't Unknown), blended like target 0. DepthBias is in the depth
    // format's minimum resolvable units, DepthBiasSlope scales with the polygon's depth slope.
    struct GraphicsPipelineDesc
    {
        ShaderBytecode VS;
        ShaderBytecode PS;
        uint32_t VertexStride = 0;
        const VertexAttribute* Attributes = nullptr;
        uint32_t AttributeCount = 0;
        rhi::Topology Topology = rhi::Topology::TriangleList;
        rhi::Format ColorFormat = rhi::Format::Unknown;
        rhi::Format DepthFormat = rhi::Format::Unknown;
        bool DepthTest = false;
        bool DepthWrite = false;
        BlendMode Blend = BlendMode::Opaque;
        const char* DebugName = nullptr;
        int32_t DepthBias = 0;
        float DepthBiasSlope = 0.0f;
        // Flattens what lies outside the depth range onto its ends instead of cutting it off (cuts where the device can't).
        bool DepthClamp = false;
        // Draws the edges of the triangles only. Creating the pipeline fails where the device can't.
        bool Wireframe = false;
        rhi::Format ExtraColorFormats[MaxColorTargets - 1] = {};
    };

    struct ComputePipelineDesc
    {
        ShaderBytecode CS;
        const char* DebugName = nullptr;
    };

    // A colour attachment is either a texture (through its target view) or the image acquired from a surface. Surface
    // images are transitioned by the backend (to the target layout at BeginRenderPass, to present at EndRenderPass).
    struct ColorAttachment
    {
        TextureHandle Texture;
        SurfaceHandle Surface;
        LoadOp Load = LoadOp::Clear;
        StoreOp Store = StoreOp::Store;
        float Clear[4] = {};
    };

    struct DepthAttachment
    {
        TextureHandle Texture;
        LoadOp Load = LoadOp::Clear;
        StoreOp Store = StoreOp::DontCare;
        float Clear = 1.0f;
    };

    // Extra: colour attachments 1..ExtraCount (textures only), after Color.
    struct RenderPassDesc
    {
        ColorAttachment Color;
        DepthAttachment Depth;
        uint32_t Width = 0;
        uint32_t Height = 0;
        ColorAttachment Extra[MaxColorTargets - 1];
        uint32_t ExtraCount = 0;
    };

    // What DrawIndexedIndirect reads (the layout of both APIs). FirstInstance stays 0: SV_InstanceID counts from 0.
    struct DrawIndexedArguments
    {
        uint32_t IndexCount = 0;
        uint32_t InstanceCount = 0;
        uint32_t FirstIndex = 0;
        int32_t VertexOffset = 0;
        uint32_t FirstInstance = 0;
    };
    static_assert(sizeof(DrawIndexedArguments) == 20, "DrawIndexedArguments is read by the GPU");

    // Frame upload memory: valid until the frame's work completes. Buffer can be bound or used as a copy source.
    struct TransientSlice
    {
        uint8_t* Cpu = nullptr;
        BufferHandle Buffer;
        uint64_t Offset = 0;
    };

    // What the device can do. Later phases read the reserved fields; backends report false until they implement them.
    struct Capabilities
    {
        ShaderFormat Shaders = ShaderFormat::None;
        bool Bindless = false;
        bool TextureCompressionBC = false;
        // CommandList::DrawIndexedIndirect works.
        bool IndirectDraw = false;
        bool IndirectCount = false;
        // 32-bit indices may have any value (else they stay under 2^24).
        bool FullIndexRange = false;
        bool RayQuery = false;
        bool AccelerationStructures = false;
        bool MeshShaders = false;
        bool Multiview = false;
        uint32_t MaxBindlessTextures = 0;
        char AdapterName[128] = {};
        // The adapter draws on the CPU.
        bool Software = false;
        // CreateHeap, CreatePlacedTexture and AliasTexture work (transient aliasing).
        bool PlacedTextures = false;
        // CommandList::WriteTimestamp and Device::ReadTimestamps work.
        bool Timestamps = false;
        // LoadPipelineCache and SavePipelineCache work. PipelineCacheName names the blob for this backend and adapter
        // ("dx12-10de-2684"), so caches of different GPUs never meet.
        bool PipelineCache = false;
        char PipelineCacheName[64] = {};
    };

    // The adapters Device::Initialize may pick. A graphics card always comes before software.
    struct AdapterChoice
    {
        bool GraphicsCards = true;
        bool Software = true;
    };

    class CommandList
    {
    public:
        virtual ~CommandList() = default;

        virtual void BeginEvent(const char* name) = 0;
        virtual void EndEvent() = 0;

        // discard: the old contents aren't needed (the layout transition starts from undefined), but the barrier still
        // waits for the before state's accesses.
        virtual void TextureBarrier(TextureHandle texture, TextureState before, TextureState after, bool discard = false) = 0;
        virtual void BufferBarrier(BufferHandle buffer, BufferState before, BufferState after) = 0;

        virtual void BeginRenderPass(const RenderPassDesc& desc) = 0;
        virtual void EndRenderPass() = 0;
        virtual void SetViewport(float x, float y, float width, float height) = 0;
        virtual void SetScissor(int32_t x, int32_t y, uint32_t width, uint32_t height) = 0;
        // Clears a rectangle of the render pass's depth target, whatever the scissor is.
        virtual void ClearDepth(int32_t x, int32_t y, uint32_t width, uint32_t height, float depth) = 0;

        virtual void BindPipeline(PipelineHandle pipeline) = 0;
        virtual void PushConstants(const void* data, uint32_t size, uint32_t offset = 0) = 0;
        virtual bool SetConstants(const void* data, uint32_t size) = 0;
        // Constants shared by the following draws (lights, camera), until the next call or the end of the list.
        virtual bool SetPassConstants(const void* data, uint32_t size) = 0;
        virtual void BindVertexBuffer(BufferHandle buffer, uint64_t offset) = 0;
        virtual void BindIndexBuffer(BufferHandle buffer, uint64_t offset, IndexFormat format) = 0;
        virtual void Draw(uint32_t vertexCount, uint32_t firstVertex = 0) = 0;
        // instanceCount > 1: SV_InstanceID counts from 0 (no base instance).
        virtual void DrawIndexed(uint32_t indexCount, uint32_t firstIndex = 0, int32_t vertexOffset = 0, uint32_t instanceCount = 1) = 0;

        virtual void CopyBuffer(BufferHandle source, uint64_t sourceOffset, BufferHandle destination, uint64_t destinationOffset, uint64_t size) = 0;
        // Tightly packed rows (blocks for BC formats).
        virtual void CopyBufferToTexture(BufferHandle source, uint64_t sourceOffset, TextureHandle destination, uint32_t mip,
            int32_t x, int32_t y, uint32_t width, uint32_t height) = 0;
        virtual void CopyTextureToBuffer(TextureHandle source, BufferHandle destination, uint64_t destinationOffset, uint32_t width, uint32_t height) = 0;

        // Runs the bound compute pipeline over groupsX x groupsY x groupsZ thread groups (outside render passes).
        virtual void Dispatch(uint32_t groupsX, uint32_t groupsY, uint32_t groupsZ) = 0;

        // A placed texture takes over its memory from whatever used it before (outside render passes): waits for all
        // earlier work, drops the contents and moves the texture from before (its own last state) to after.
        virtual void AliasTexture(TextureHandle texture, TextureState before, TextureState after) = 0;

        // Writes the GPU time once the work recorded before it is done and returns its slot in the frame (slots count up
        // from 0 across the frame's lists in recording order); UINT32_MAX without Capabilities::Timestamps or past
        // MaxTimestamps.
        virtual uint32_t WriteTimestamp() = 0;

        // Copies width x height texels of mip 0 at (x, y) into destination at offset (a multiple of
        // ReadbackPlacementAlignment), rowPitch bytes apart (a multiple of ReadbackPitchAlignment, see ReadbackPitch),
        // without staging; the source is in CopySrc. Uncompressed formats only; depth textures copy their depth.
        virtual void CopyTextureRegionToBuffer(TextureHandle source, int32_t x, int32_t y, uint32_t width, uint32_t height,
            BufferHandle destination, uint64_t offset, uint32_t rowPitch) = 0;

        // One DrawIndexed whose arguments (DrawIndexedArguments) the GPU reads from arguments at offset (a multiple of 4).
        // The buffer has BufferUsage::Indirect and is in BufferState::Indirect.
        virtual void DrawIndexedIndirect(BufferHandle arguments, uint64_t offset) = 0;
    };

    class Device
    {
    public:
        virtual ~Device() = default;

        virtual bool Initialize(const AdapterChoice& choice) = 0;
        virtual const Capabilities& GetCapabilities() const = 0;
        virtual void* GetNativeHandle() const = 0;

        virtual BufferHandle CreateBuffer(const BufferDesc& desc) = 0;
        virtual void DestroyBuffer(BufferHandle buffer) = 0;
        // Upload and Readback buffers only; nullptr otherwise.
        virtual void* MappedPointer(BufferHandle buffer) = 0;

        virtual TextureHandle CreateTexture(const TextureDesc& desc) = 0;
        virtual void DestroyTexture(TextureHandle texture) = 0;
        virtual uint32_t BindlessIndex(TextureHandle texture) const = 0;

        virtual PipelineHandle CreateGraphicsPipeline(const GraphicsPipelineDesc& desc) = 0;
        virtual void DestroyPipeline(PipelineHandle pipeline) = 0;

        // Presentation targets for windows; destroy one before its window. lowLatency prefers mailbox/immediate
        // presentation.
        virtual SurfaceHandle CreateSurface(const Window& window, bool lowLatency) = 0;
        virtual void DestroySurface(SurfaceHandle surface) = 0;
        // Resizes when the window changed and acquires the next image. False = nothing to draw this frame (minimised,
        // out of date); failed = a device error.
        virtual bool AcquireSurface(SurfaceHandle surface, uint32_t& width, uint32_t& height, Format& format, bool& failed) = 0;

        // A command list from the current frame. Submit it once; present presents the surface acquired for it.
        virtual CommandList* BeginCommands() = 0;
        // Command lists from the current frame, run in order; present is presented after the last.
        virtual bool Submit(CommandList* const* lists, uint32_t count, SurfaceHandle present) = 0;
        bool Submit(CommandList* commands, SurfaceHandle present = {}) { return Submit(&commands, 1, present); }
        // Commands for resource uploads, opened on demand and submitted before the next Submit or Flush.
        virtual CommandList* UploadCommands() = 0;
        // Submits pending uploads and waits for all submitted work (readback).
        virtual bool Flush() = 0;

        virtual bool AllocateTransient(uint64_t size, uint64_t alignment, TransientSlice& slice) = 0;
        // Ends the frame: signals its work and moves to the next frame context, waiting until the GPU released it.
        virtual void EndFrame() = 0;
        virtual double LastFrameWaitMs() const = 0;

        virtual PipelineHandle CreateComputePipeline(const ComputePipelineDesc& desc) = 0;
        // The texture's index into the storage image array; InvalidBindless without TextureUsage::Storage.
        virtual uint32_t StorageIndex(TextureHandle texture) const = 0;
        // The buffer's index into the raw buffer array; InvalidBindless without BufferUsage::Storage or
        // StorageWrite. Any thread.
        virtual uint32_t BufferIndex(BufferHandle buffer) const = 0;

        // Placed textures (Capabilities::PlacedTextures; false and empty handles otherwise). DestroyHeap is deferred
        // like the other Destroy calls.
        virtual bool GetTextureMemory(const TextureDesc& desc, MemoryRequirements& requirements) = 0;
        virtual HeapHandle CreateHeap(uint64_t size, uint32_t typeBits, const char* debugName) = 0;
        virtual void DestroyHeap(HeapHandle heap) = 0;
        virtual TextureHandle CreatePlacedTexture(const TextureDesc& desc, HeapHandle heap, uint64_t offset) = 0;

        // The number of EndFrame calls so far: the index of the frame being recorded.
        virtual uint64_t FrameIndex() const = 0;
        // The timestamps of the newest frame the GPU finished, never waiting: frame = its FrameIndex, ticks[slot] in
        // ticksPerMs units, valid until the next EndFrame. Returns the slot count (0 when nothing finished yet).
        virtual uint32_t ReadTimestamps(uint64_t& frame, const uint64_t*& ticks, double& ticksPerMs) = 0;

        // The driver's pipeline cache (Capabilities::PipelineCache). Load a blob SavePipelineCache wrote before creating
        // the pipelines it should speed up; data the driver rejects (another driver version) starts an empty cache.
        virtual void LoadPipelineCache(const void* data, size_t size) = 0;
        virtual bool SavePipelineCache(std::vector<uint8_t>& data) = 0;
        // Pipelines created so far that the cache served, and the ones the driver had to compile.
        virtual void PipelineCacheCounts(uint32_t& hits, uint32_t& misses) const = 0;
    };

}
