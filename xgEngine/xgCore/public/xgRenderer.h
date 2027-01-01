// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
#pragma once
#include <cstdint>
#include "xgHandles.h"
#include "xgModules.h"
#include "xgLights.h"
#include "xgRenderPass.h"
#include "xgRenderScene.h"
#include "xgUIDraw.h"
#include "xgUIRender.h"
#include "xgVec3.h"

namespace xg {

    class Window;
    class Logger;

    // Camera for an offscreen render view. Y is up; FovY is in radians.
    // Crosses into managed code (xgEditorKernel scene view exports): 80 bytes, Vec3 and Color are 16-byte aligned.
    struct RenderViewCamera
    {
        Vec3 Eye;
        Vec3 Target;
        Vec3 Up;
        float FovY;
        float NearZ;
        float FarZ;
        // Scene draws and world UI on these layers (one bit each) aren't drawn.
        uint32_t IgnoredLayers;
        Color ClearColor;
    };
    static_assert(sizeof(RenderViewCamera) == 80, "RenderViewCamera layout is mirrored in managed code");

    // GPU texture formats. The values match the editor's TextureHardwareFormat and a .xdt TXPX chunk's Extra.
    enum class TextureFormat : uint32_t
    {
        RGBA8 = 1,
        BC1 = 2,
        BC3 = 3,
        BC4 = 4,
        BC5 = 5,
    };

    enum class TextureFlags : uint32_t
    {
        None = 0,
        // Color data stored in sRGB: sampled through an sRGB view, so shaders read linear values.
        SRGB = 1u << 0,
        // A render texture (CreateRenderTarget): a camera renders into it.
        RenderTarget = 1u << 1,
    };

    // A render texture: an sRGB colour target a scene camera renders into (SetRenderTargetCamera), sampled like any
    // texture. Update says when it's rendered. Size is sizeof(RenderTargetDesc); fields are only appended.
    struct RenderTargetDesc
    {
        uint32_t Size;
        int32_t Width;
        int32_t Height;
        RenderTextureUpdate Update;
        uint32_t Flags;
        uint32_t Reserved;
    };
    static_assert(sizeof(RenderTargetDesc) == 24, "RenderTargetDesc is a stable renderer ABI record");

    // One override of a mood: the setting Setting (by name) of every instance of the feature type Type
    // (by id). Value holds the setting's components (Int and Bool settings read Value[0]).
    struct RenderMoodOverride
    {
        const char* Type;
        const char* Setting;
        float Value[4];
    };
    static_assert(sizeof(RenderMoodOverride) == 32, "RenderMoodOverride is a stable renderer ABI record");

    // A mood (CreateRenderMood). Size is sizeof(RenderMoodDesc); fields are only appended. The renderer
    // copies the overrides and matches them to feature types by name every frame, so types may register later.
    struct RenderMoodDesc
    {
        uint32_t Size;
        uint32_t OverrideCount;
        const RenderMoodOverride* Overrides;
    };
    static_assert(sizeof(RenderMoodDesc) == 16, "RenderMoodDesc is a stable renderer ABI record");

    // Where a mood lies in the stack; a higher layer covers a lower one whatever the priorities.
    enum class MoodLayer : uint32_t
    {
        Project = 0,
        Scene = 1,
        Zone = 2,
        Script = 3,
    };

    // A mood zone of the scene in world space (SetSceneMoodZones): Mood is a CreateRenderMood id; Axes are the
    // unit X, Y and Z axes of the shape (rows), Extents its half sizes along them (a sphere's radius in Extents[0]). The
    // project's, the scene's and the scripts' moods are Global zones of their layers. Zones of equal Priority mix by their
    // weights and a higher Priority covers a lower one. In the Scene layer each zone is a whole look, in order: values its
    // mood doesn't override (Mood 0: all of them) go back to what lies under the layer, by its weight.
    struct SceneMoodZone
    {
        uint64_t Mood;
        MoodZoneShape Shape;
        int32_t Priority;
        float Weight;
        float BlendDistance;
        float Center[3];
        float Extents[3];
        float Axes[9];
        MoodLayer Layer;
    };
    static_assert(sizeof(SceneMoodZone) == 88, "SceneMoodZone is a stable renderer ABI record");

    struct TextureDesc
    {
        int32_t Width;
        int32_t Height;
        int32_t MipCount;
        TextureFormat Format;
        TextureFlags Flags;
    };

    // One mip level, tightly packed rows (RowPitch = bytes per row of pixels or of 4x4 blocks).
    struct TextureMip
    {
        const void* Data;
        uint64_t Size;
        uint32_t RowPitch;
    };

    // The data of a Ready "texture" resource (ResourceSystem::GetData), loaded from a .xdt by breadcrumb
    // <file-guid>/<texture item guid>. Usage is the editor's TextureUsage (0 color, 1 normal, 2 luminance).
    struct TextureResourceInfo
    {
        uint64_t TextureId;
        int32_t Width;
        int32_t Height;
        int32_t MipCount;
        TextureFormat Format;
        uint32_t Usage;
        TextureFlags Flags;
    };

    inline constexpr const char* TextureResourceType = "texture";

    enum class IndexFormat : uint32_t
    {
        UInt16 = 0,
        UInt32 = 1,
    };

    // Static triangle-list geometry. Vertices use the scene.lit layout (shaders::SceneLitVertex, Stride 52).
    struct MeshDesc
    {
        int32_t VertexCount;
        int32_t Stride;
        const void* Vertices;
        int32_t IndexCount;
        IndexFormat Format;
        const void* Indices;
    };

    // A mesh's triangles split into small groups (meshlets) that the renderer can cull one by one. Vertices are indices into
    // the mesh's vertices; Triangles has three bytes per triangle, each a place in its meshlet's part of Vertices. Together the
    // meshlets hold the mesh's triangles, each once.
    struct MeshletDesc
    {
        // In Vertices, at most 64 each.
        uint32_t VertexOffset;
        uint32_t VertexCount;
        // In triangles.
        uint32_t TriangleOffset;
        uint32_t TriangleCount;
        float Center[3];
        float Radius;
        float ConeAxis[3];
        float ConeCutoff;
    };
    static_assert(sizeof(MeshletDesc) == 48, "MeshletDesc is the .xdv MLET record");

    // Size is sizeof(MeshletsDesc); fields are only appended.
    struct MeshletsDesc
    {
        uint32_t Size;
        uint32_t MeshletCount;
        const MeshletDesc* Meshlets;
        const uint32_t* Vertices;
        const uint8_t* Triangles;
        uint32_t VertexCount;
        uint32_t TriangleBytes;
    };

    // One mesh drawn in a render view: world is row-major for row vectors (v * M); texture 0 = white.
    struct RenderViewDraw
    {
        uint64_t Mesh;
        uint64_t Texture;
        float World[16];
    };

    // One drawn part of a Ready "model" resource: a GPU mesh and where it sits (node world times geometry offset).
    struct ModelPartInfo
    {
        uint64_t Mesh;
        int32_t MaterialIndex;
        int32_t TriangleCount;
        float World[16];
    };

    // The data of a Ready "model" resource (ResourceSystem::GetData), loaded from <guid>.xdv and <guid>.xdh by the
    // asset GUID alone. Bounds are in model space, over every drawn part. Parts stays valid while the resource lives.
    struct ModelResourceInfo
    {
        int32_t PartCount;
        int32_t NodeCount;
        float BoundsMin[3];
        float BoundsMax[3];
        const ModelPartInfo* Parts;
    };

    inline constexpr const char* ModelResourceType = "model";

    // How a render view's test cube reads its texture.
    enum class RenderViewTextureMode : int32_t
    {
        Color = 0,
        // Tangent-space normal in RG (BC5): Z is rebuilt and the normal is shown as a color.
        Normal = 1,
        // One channel in R (BC4), shown as gray.
        Luminance = 2,
    };

    // Bytecode a renderer consumes: DX12 takes DXIL, Vulkan SPIR-V.
    enum class ShaderFormat : uint32_t
    {
        None = 0,
        DXIL = 1,
        SPIRV = 2,
    };

    // A surface shader (surface.common.hlsli contract): vertex and pixel bytecode in the renderer's ShaderFormat.
    struct ShaderDesc
    {
        const void* VS;
        uint64_t VSSize;
        const void* PS;
        uint64_t PSSize;
    };

    // The passes a surface shader takes part in (its //@tags).
    XG_ENUM(flags)
    enum class ShaderPassTags : uint32_t
    {
        None = 0,
        DepthOnly = 1u << 0,
        DepthNormal = 1u << 1,
        Forward = 1u << 2,
        ShadowCaster = 1u << 3,
        Outline = 1u << 4,
        Picking = 1u << 5,
        Default = DepthOnly | Forward | ShadowCaster,
    };

    inline constexpr bool HasFlag(ShaderPassTags tags, ShaderPassTags tag)
    {
        return (static_cast<uint32_t>(tags) & static_cast<uint32_t>(tag)) != 0;
    }

    // A surface shader with its pass tags and the shadow caster's vertex stage (empty: the engine's position-only stage).
    // Size is sizeof(SurfaceShaderDesc); fields are only appended.
    struct SurfaceShaderDesc
    {
        uint32_t Size;
        ShaderPassTags Tags;
        const void* VS;
        uint64_t VSSize;
        const void* PS;
        uint64_t PSSize;
        const void* ShadowVS;
        uint64_t ShadowVSSize;
        // SurfaceShaderKind: a fullscreen pass shader (//@pass fullscreen) has no vertex input, no depth and no tags; a
        // compute pass shader (//@pass compute) has only CS (VS and PS may be null).
        uint32_t Kind;
        uint32_t Reserved;
        // The deferred G-buffer pixel stage (XGGBufferPS; surface shaders that write EvaluateSurface). Without it the
        // shader draws forward in deferred views.
        const void* GBufferPS;
        uint64_t GBufferPSSize;
        // The compute stage of a //@pass compute shader (CSMain).
        const void* CS;
        uint64_t CSSize;
    };

    XG_ENUM()
    enum class SurfaceShaderKind : uint32_t
    {
        Surface = 0,
        Fullscreen = 1,
        Compute = 2,
    };

    inline constexpr int32_t MaterialTextureSlots = 4;
    inline constexpr int32_t MaterialParamFloats = 16;
    inline constexpr int32_t MaterialParamSlots = MaterialParamFloats / 4;

    // A shader with its XGMaterial values (Params = float4 Params[4]) and textures t0..t3 (0 = white).
    struct MaterialDesc
    {
        uint64_t Shader;
        uint64_t Textures[MaterialTextureSlots];
        float Params[MaterialParamFloats];
    };

    enum class SceneDrawFlags : uint32_t
    {
        None = 0,
        // Hidden in the editor: skipped by views with RenderViewFlags::HideEditorHidden (the Scene view).
        EditorHidden = 1u << 0,
        // Selected in the editor: what XG_RenderDrawObjectsSelected draws (the selection outline).
        EditorSelected = 1u << 1,
    };

    // One mesh drawn with a material (0 or a destroyed material = the built-in lit look, white). World as RenderViewDraw.
    struct SceneDraw
    {
        uint64_t Mesh;
        uint64_t Material;
        float World[16];
        SceneDrawFlags Flags;
        // The layer of its actor, 0 to 31: cameras can leave layers out.
        uint32_t Layer;
    };

    enum class RenderViewFlags : uint32_t
    {
        None = 0,
        // No test cube and grid (material previews).
        HideTestScene = 1u << 0,
        // The global scene draws (SetSceneDraws) aren't drawn in this view.
        HideSceneDraws = 1u << 1,
        // Scene draws flagged SceneDrawFlags::EditorHidden aren't drawn in this view.
        HideEditorHidden = 1u << 2,
        // The color target keeps its previous contents instead of being cleared (depth is still cleared).
        NoClear = 1u << 3,
        // Renders through the scene camera marked SceneCameraFlags::Main (SetSceneCameras) while there is one: its pose,
        // projection, clipping, background and clear replace the view's own camera, projection and NoClear.
        UseMainCamera = 1u << 4,
        // A player's window: no test cube or grid; the view kind still follows the other flags (Game with UseMainCamera).
        PlayerView = 1u << 5,
        // The view may show its last picture again while nothing it draws changed. Render features that move by themselves
        // stand still meanwhile. The renderer decides whether it's worth it: it draws every frame on a GPU.
        KeepUnchanged = 1u << 6,
        // Mood zones don't change this view; the project's, the scene's and the scripts' moods still do.
        NoMoodZones = 1u << 7,
        // No grid; the view stays a Scene view, unlike with HideTestScene.
        HideGrid = 1u << 8,
    };

    enum class SceneCameraFlags : uint32_t
    {
        None = 0,
        // The main camera: the Main camera with the highest priority (first in pool order on a tie).
        Main = 1u << 0,
        // The view's color target is not cleared.
        NoClear = 1u << 1,
        // Clears to the sky: ClearColor is the scene's sky colour, or the background without one, which moods override.
        Sky = 1u << 2,
    };

    // One camera of the scene in world space (SetSceneCameras). FieldOfView is in radians along FovAxis (0 vertical,
    // 1 horizontal, converted with each view's aspect); OrthographicSize > 0 is an orthographic projection that many units
    // from the center to the top edge. ClearColor is linear RGBA. The w components are unused.
    struct SceneCamera
    {
        uint64_t Actor;
        SceneCameraFlags Flags;
        uint32_t FovAxis;
        float Eye[4];
        float Target[4];
        float Up[3];
        // Scene draws and world UI on these layers (one bit each) aren't drawn.
        uint32_t IgnoredLayers;
        float FieldOfView;
        float OrthographicSize;
        float NearZ;
        float FarZ;
        float ClearColor[4];
    };
    static_assert(sizeof(SceneCamera) == 96, "SceneCamera is a stable renderer ABI record");

    enum class SceneEnvironmentFlags : uint32_t
    {
        None = 0,
        // Exponential fog towards FogColor (density in FogColor[3]) past FogStart.
        Fog = 1u << 0,
        // Only ShadowLight and the Shadow fields count; the look comes from the moods and the engine's defaults.
        SunOnly = 1u << 1,
    };

    // The scene's environment (SetSceneEnvironment / SetRenderWorldEnvironment), resolved by the engine: Ambient is linear
    // with its intensity applied and adds to the ambient lights; Exposure multiplies the view's HDR colour in the output
    // transform, which then applies the Tonemap curve (a TonemapCurve).
    // ShadowLight indexes the world's lights (SetSceneLights) of the directional light that casts the sun shadow (-1:
    // none); its shadow reaches ShadowDistance from each view's camera in ShadowCascades (1 to 4; 0: 4). ShadowCascadeSplits
    // are the ends of all but the last as rising shares of that distance (first one 0: the balanced ones). ShadowBias is a
    // share of a cascade's reach (of the range for other lights), ShadowNormalBias in world units along the normal.
    // AmbientColor and AmbientIntensity are what Ambient was made from, for moods that override one of them (all zero:
    // Ambient at intensity 1). Size is sizeof(SceneEnvironment); fields are only appended.
    struct SceneEnvironment
    {
        uint32_t Size;
        SceneEnvironmentFlags Flags;
        int32_t ShadowLight;
        uint32_t ShadowResolution;
        float Ambient[4];
        float SkyColor[4];
        float FogColor[4];
        float FogStart;
        float Exposure;
        float ShadowDistance;
        float ShadowBias;
        float ShadowNormalBias;
        float ShadowStrength;
        TonemapCurve Tonemap;
        uint32_t ShadowCascades;
        float ShadowCascadeSplits[3];
        uint32_t Reserved;
        float AmbientColor[3];
        float AmbientIntensity;
    };
    static_assert(sizeof(SceneEnvironment) == 128, "SceneEnvironment is a stable renderer ABI record");

    // One light of the scene in world space (SetSceneLights). Type is a LightType; Color is linear and already includes
    // the intensity. Direction is the unit vector the light shines along (directional, spot). Range is where point and spot
    // lights fade out; the cosines are of the spot cone's outer and inner half-angles. Direction[3] is 1 for a point or spot
    // light that casts shadows, 2 for a point light that casts them through two curved views (ShadowProjection::DualParaboloid),
    // else 0 (the sun's shadow is SceneEnvironment::ShadowLight).
    struct SceneLight
    {
        LightType Type;
        float Range;
        float SpotCosOuter;
        float SpotCosInner;
        float Color[4];
        float Position[4];
        float Direction[4];
    };
    static_assert(sizeof(SceneLight) == 64, "SceneLight is a stable renderer ABI record");

    inline constexpr bool HasFlag(RenderViewFlags flags, RenderViewFlags flag)
    {
        return (static_cast<uint32_t>(flags) & static_cast<uint32_t>(flag)) != 0;
    }

    // A //@param of a surface shader: Type is the editor's ShaderParamType (1 float .. 4 float4, 5 color); Slot indexes
    // XGMaterial.Params.
    struct ShaderParamInfo
    {
        char Name[32];
        uint32_t Type;
        int32_t Slot;
        float Default[4];
    };
    static_assert(sizeof(ShaderParamInfo) == 56, "ShaderParamInfo matches the .xdb SHPR record");

    // A //@texture of a surface shader: Usage 0 color, 1 normal, 2 luminance; Slot is the t register.
    struct ShaderTextureInfo
    {
        char Name[32];
        uint32_t Usage;
        int32_t Slot;
    };
    static_assert(sizeof(ShaderTextureInfo) == 40, "ShaderTextureInfo matches the .xdb SHTX record");

    // The data of a Ready "shader" resource, loaded from <guid>.xdb by the asset GUID alone.
    struct ShaderResourceInfo
    {
        uint64_t ShaderId;
        int32_t ParamCount;
        int32_t TextureCount;
        ShaderParamInfo Params[MaterialParamSlots];
        ShaderTextureInfo Textures[MaterialTextureSlots];
    };

    inline constexpr const char* ShaderResourceType = "shader";

    // The data of a Ready "material" resource, loaded from <guid>.xdm by the asset GUID alone. Its renderer material
    // is created once the shader and textures it names are loaded (MaterialId stays 0 until then).
    struct MaterialResourceInfo
    {
        uint64_t MaterialId;
        uint64_t ShaderHi;
        uint64_t ShaderLo;
        int32_t ParamCount;
        int32_t TextureCount;
    };

    inline constexpr const char* MaterialResourceType = "material";

    // The main window's frame graph as it last ran (Renderer::GetFrameSnapshot), for the editor's Frame panel. Strings
    // are UTF-8, cut to fit. Mirrored in managed code (xgEditor.CoreCLR FrameSnapshot.cs).
    enum class FramePassFlags : uint32_t
    {
        None = 0,
        Compute = 1,
        Copy = 2,
        // GpuMs came from timestamps.
        Timed = 4,
        SideEffect = 8,
    };

    struct FramePassInfo
    {
        char Name[96];
        // The pipeline feature that declared it and its render feature instance id (0 for the base pipeline's own).
        char Feature[64];
        char Group[64];
        uint64_t FeatureId;
        // The module that declared it; 0 for the renderer.
        uint32_t Owner;
        uint32_t Flags;
        uint32_t Barriers;
        // From the timestamp before it to the next one (its barriers included).
        float GpuMs;
        uint32_t FirstAccess;
        uint32_t AccessCount;
    };
    static_assert(sizeof(FramePassInfo) == 256, "FramePassInfo is mirrored in managed code");

    enum class FrameResourceFlags : uint32_t
    {
        None = 0,
        Imported = 1,
        // A transient placed in an aliasing heap.
        Placed = 2,
        Buffer = 4,
    };

    struct FrameResourceInfo
    {
        char Name[96];
        // A transient texture's own memory or a buffer's size; 0 for imported textures.
        uint64_t Bytes;
        uint32_t Width;
        uint32_t Height;
        // The RHI format (textures).
        uint32_t Format;
        uint32_t Flags;
        // The first and last snapshot pass that use it.
        uint32_t FirstPass;
        uint32_t LastPass;
    };
    static_assert(sizeof(FrameResourceInfo) == 128, "FrameResourceInfo is mirrored in managed code");

    struct FrameAccessInfo
    {
        uint32_t Resource;
        // The graph's TextureAccess (ShaderRead, ColorWrite, DepthWrite, DepthRead, CopySrc, CopyDst, StorageWrite) or,
        // for buffers, BufferAccess (Vertex, Index, Uniform, Indirect, CopySrc, CopyDst, HostRead, ShaderRead,
        // StorageWrite).
        uint32_t Access;
        uint32_t Write;
        uint32_t Reserved;
    };
    static_assert(sizeof(FrameAccessInfo) == 16, "FrameAccessInfo is mirrored in managed code");

    struct FrameSnapshotInfo
    {
        // Set by the caller (sizeof(FrameSnapshotInfo)).
        uint32_t Size;
        // What the snapshot has; the arrays get at most their capacity.
        uint32_t PassCount;
        uint32_t ResourceCount;
        uint32_t AccessCount;
        uint32_t CulledPasses;
        uint32_t Width;
        uint32_t Height;
        // First timestamp to last; 0 without timestamps.
        float GpuMs;
        // The RenderStats::Frame it was recorded in.
        uint64_t Frame;
        uint64_t TransientBytes;
        uint64_t PlacedBytes;
        uint64_t HeapBytes;
    };
    static_assert(sizeof(FrameSnapshotInfo) == 64, "FrameSnapshotInfo is mirrored in managed code");

    enum class FrameInspectFlags : uint32_t
    {
        None = 0,
        // Read the source texel at ProbeX, ProbeY back (FrameInspectInfo::Probe, a few frames late).
        Probe = 1,
        // Read the whole source back once for FrameInspectInfo::Min/Max (StatsFrame changes when they arrive).
        Stats = 2,
    };

    // The resource viewer of the Frame panel: a texture of the main window's frame graph, as the frame left it, drawn
    // into an image the UI can show. Resource is its index in the Frame snapshot's resources and Name its name there:
    // while they don't match the current graph nothing is shown. Resource UINT32_MAX stops.
    struct FrameInspectDesc
    {
        uint32_t Size;
        uint32_t Resource;
        char Name[96];
        // Bits 0..3 show R, G, B, A (one bit: that channel as grey); 0 = RGB.
        uint32_t Channels;
        uint32_t Flags;
        // Source values mapped to black and white.
        float RangeMin;
        float RangeMax;
        int32_t ProbeX;
        int32_t ProbeY;
    };
    static_assert(sizeof(FrameInspectDesc) == 128, "FrameInspectDesc is mirrored in managed code");

    enum class FrameInspectState : uint32_t
    {
        None = 0,
        Showing = 1,
        // The resource isn't in the current graph (the frame changed) or can't be shown (a buffer, the window itself).
        NotFound = 2,
        Unsupported = 3,
    };

    struct FrameInspectInfo
    {
        // Set by the caller (sizeof(FrameInspectInfo)).
        uint32_t Size;
        // FrameInspectState.
        uint32_t State;
        // A UI texture id of the image (the source's size), 0 when none.
        uint64_t Texture;
        uint32_t Width;
        uint32_t Height;
        // The source's RHI format.
        uint32_t Format;
        uint32_t ProbeValid;
        int32_t ProbeX;
        int32_t ProbeY;
        // The texel at ProbeX, ProbeY: colour channels as stored (UNORM 0..1, float as is, depth in R).
        float Probe[4];
        float Min[4];
        float Max[4];
        // The frame the stats were read in (0: none yet).
        uint64_t StatsFrame;
    };
    static_assert(sizeof(FrameInspectInfo) == 96, "FrameInspectInfo is mirrored in managed code");

    // Debug view modes of a render view (Renderer::SetRenderViewDebug).
    enum class RenderViewDebugMode : uint32_t
    {
        None = 0,
        // Only the light surfaces take (diffuse times the lights; unlit surfaces white), exposed and tonemapped.
        Lighting = 1,
        // Surface albedo, world-space normals (as 0..1) and roughness, shown as stored; render features don't run.
        Albedo = 2,
        Normals = 3,
        Roughness = 4,
        // How many surfaces each pixel was drawn for (1 blue to 6 or more red); render features don't run.
        Overdraw = 5,
        // The exposed luminance in stops around middle grey (0.18) as colour bands, in place of the tonemap.
        FalseColor = 6,
        // Every meshlet in a colour of its own; what is drawn as a whole mesh shows its lighting. Render features don't run.
        Meshlets = 7,
        // The frame as rendered but in grey, tinted by the cascade of the sun's shadow each surface is in.
        ShadowCascades = 8,
        // The light the view's ambient occlusion leaves (white: all of it), shown as stored; only the render features
        // before lighting run.
        AmbientOcclusion = 9,
        // The edges of every triangle in one colour, hidden ones too; render features don't run. Where the device can't draw
        // lines (rhi::GraphicsPipelineDesc::Wireframe), surfaces are drawn filled.
        Wireframe = 10,
        // The frame as rendered with the edges of the triangles over it, where nothing is in front of them.
        LitWireframe = 11,
        // RenderViewDebug::Texture on every surface by its texture coordinates, as large as 1024 texels of the
        // material's first texture (as the whole 0..1 square without one). Render features don't run.
        TextureDensity = 12,
        // Only the edges of the triangles, hidden ones too, each drawn with its own material and lit as the frame is.
        // Render features don't run.
        LitEdges = 13,
    };

    enum class RenderViewDebugFlags : uint32_t
    {
        None = 0,
        // Read the view's exposed luminance back each frame for GetRenderViewHistogram.
        Histogram = 1,
        // Measure the texture density of the scene's draws each frame for GetRenderViewDensity, in any debug view mode.
        Density = 2,
    };

    struct RenderViewDebug
    {
        // Set by the caller (sizeof(RenderViewDebug); 16, without Texture, is allowed).
        uint32_t Size;
        // RenderViewDebugMode.
        uint32_t Mode;
        // RenderViewDebugFlags.
        uint32_t Flags;
        uint32_t Reserved;
        // The renderer texture RenderViewDebugMode::TextureDensity shows (0: white).
        uint64_t Texture;
    };
    static_assert(sizeof(RenderViewDebug) == 24, "RenderViewDebug is mirrored in managed code");

    constexpr uint32_t RenderViewHistogramBins = 64;

    struct RenderViewHistogram
    {
        // Set by the caller (sizeof(RenderViewHistogram)).
        uint32_t Size;
        uint32_t Valid;
        uint32_t BinCount;
        // Pixels counted (a quarter of the view's in each direction).
        uint32_t Samples;
        // The stops of exposed luminance around middle grey (0.18) the bins cover; values outside go to the end bins.
        float MinEV;
        float MaxEV;
        // The log average of the exposed luminance, in the same stops.
        float AverageEV;
        // How far the view has adapted to the light (the xg.View.Exposure entry), in stops; part of the exposed luminance.
        float AdaptationEV;
        // The frame the luminance was read in.
        uint64_t Frame;
        uint32_t Bins[RenderViewHistogramBins];
    };
    static_assert(sizeof(RenderViewHistogram) == 296, "RenderViewHistogram is mirrored in managed code");

    // What a view's texture density was measured with.
    struct RenderViewDensity
    {
        // Set by the caller (sizeof(RenderViewDensity)).
        uint32_t Size;
        // 1 for an orthographic camera.
        uint32_t Orthographic;
        // The frame it was measured in.
        uint64_t Frame;
        // The view's size in pixels.
        uint32_t Width;
        uint32_t Height;
        // Metres one pixel covers: at any distance of an orthographic camera, else at a distance of one metre.
        float MetresPerPixel;
        uint32_t Reserved;
    };
    static_assert(sizeof(RenderViewDensity) == 32, "RenderViewDensity is mirrored in managed code");

    // A scene draw a view shows, measured over the pixels it covers.
    struct RenderViewDensityItem
    {
        // The draw's slot (UpdateSceneDraws).
        uint32_t Slot;
        // Pixels counted (a quarter of the view's in each direction).
        uint32_t Samples;
        uint64_t Material;
        // The material's first texture (0: it has none) and its size.
        uint64_t Texture;
        int32_t Width;
        int32_t Height;
        // Texels of the full-size texture per metre of surface (the log average), and the mean distance along the view.
        float TexelsPerMetre;
        float Distance;
        // The part of the view it covers: left, top, right, bottom in 0..1.
        float Rect[4];
    };
    static_assert(sizeof(RenderViewDensityItem) == 56, "RenderViewDensityItem is mirrored in managed code");

    class Renderer : public UIRenderTarget {
    public:
        virtual void Render() = 0;
        virtual void* GetNativeHandle() const = 0;

        // Offscreen 3D views. The returned id is also a valid UI texture id (draw it in a panel).
        virtual uint64_t CreateRenderView(int32_t width, int32_t height) = 0;
        virtual bool ResizeRenderView(uint64_t id, int32_t width, int32_t height) = 0;
        virtual void DestroyRenderView(uint64_t id) = 0;
        virtual void SetRenderViewCamera(uint64_t id, const RenderViewCamera* camera) = 0;

        // Sampled textures with mips. The id is also a valid UI texture id; destroy it with DestroyTexture.
        // Main thread only. Returns 0 when the format isn't supported or creation fails.
        virtual bool SupportsTextureFormat(TextureFormat format) const = 0;
        virtual uint64_t CreateTexture(const TextureDesc* desc, const TextureMip* mips) = 0;
        virtual void DestroyTexture(uint64_t id) = 0;

        // Texture shown on the view's test cube (0 = untextured).
        virtual void SetRenderViewTexture(uint64_t viewId, uint64_t textureId, RenderViewTextureMode mode) = 0;

        // GPU meshes (main thread). Returns 0 for an invalid description or when creation fails.
        virtual uint64_t CreateMesh(const MeshDesc* desc) = 0;
        virtual void DestroyMesh(uint64_t id) = 0;

        // Meshes the view draws after its test cube, lit (copied; count 0 clears). Destroyed meshes are skipped.
        virtual void SetRenderViewDraws(uint64_t viewId, const RenderViewDraw* draws, uint32_t count) = 0;

        // Surface shaders and materials (main thread). Create returns 0 on failure. UpdateMaterial changes values and
        // textures in place (the shader too); a material whose shader was destroyed draws with the built-in look.
        virtual ShaderFormat GetShaderFormat() const = 0;
        virtual uint64_t CreateShader(const ShaderDesc* desc) = 0;
        virtual void DestroyShader(uint64_t id) = 0;
        virtual uint64_t CreateMaterial(const MaterialDesc* desc) = 0;
        virtual bool UpdateMaterial(uint64_t id, const MaterialDesc* desc) = 0;
        virtual void DestroyMaterial(uint64_t id) = 0;

        // The scene's draws, drawn in every render view after its own draws (copied; count 0 clears).
        virtual void SetSceneDraws(const SceneDraw* draws, uint32_t count) = 0;
        // Material draws of one view, drawn after its RenderViewDraws (copied; count 0 clears).
        virtual void SetRenderViewMaterialDraws(uint64_t viewId, const SceneDraw* draws, uint32_t count) = 0;
        virtual void SetRenderViewFlags(uint64_t viewId, RenderViewFlags flags) = 0;

        // Copies the view's last rendered color into tightly packed RGBA8 (the sRGB bytes the UI shows; alpha as
        // cleared and drawn). capacity must be at least width * height * 4. Runs its own copy and waits for the GPU, so
        // call it between frames (main thread). Returns false for an unknown view or a short buffer.
        virtual bool ReadRenderView(uint64_t viewId, void* rgba, uint64_t capacity) = 0;

        // The view's projection: orthographicSize > 0 is an orthographic projection that many units from the center to
        // the top edge (the camera's FovY is ignored); 0 is perspective (the default).
        virtual void SetRenderViewProjection(uint64_t viewId, float orthographicSize) = 0;

        // The scene's lights (copied; count 0 clears), lighting every view that draws the scene draws (not views with
        // RenderViewFlags::HideSceneDraws). Without lights, surfaces use the fixed editor light.
        virtual void SetSceneLights(const SceneLight* lights, uint32_t count) = 0;

        // Lines drawn in every view that draws the scene draws, until the next call (copied; count 0 clears).
        virtual void SubmitDebugDraw(const DebugLine* lines, uint32_t count) = 0;
        // The last rendered frame. stats->Size limits how much is written; false before the first frame.
        virtual bool GetRenderStats(RenderStats* stats) const = 0;

        // The scene's cameras (copied; count 0 clears), for views with RenderViewFlags::UseMainCamera.
        virtual void SetSceneCameras(const SceneCamera* cameras, uint32_t count) = 0;

        // CreateShader with pass tags and a shadow caster stage (destroyed with DestroyShader).
        virtual uint64_t CreateSurfaceShader(const SurfaceShaderDesc* desc) = 0;

        // The main render world's environment (copied; null clears). Without one a world is lit only by its lights.
        virtual void SetSceneEnvironment(const SceneEnvironment* environment) = 0;

        // Render worlds: world 0 is the scene (SetSceneDraws, SetSceneLights, SetSceneEnvironment); previews create their
        // own small worlds with their own draws, lights and environment, and point a view at one. A view of another world
        // draws neither the scene nor debug lines. Destroying a world moves its views back to world 0.
        virtual uint64_t CreateRenderWorld() = 0;
        virtual void DestroyRenderWorld(uint64_t world) = 0;
        virtual void SetRenderWorldDraws(uint64_t world, const SceneDraw* draws, uint32_t count) = 0;
        virtual void SetRenderWorldLights(uint64_t world, const SceneLight* lights, uint32_t count) = 0;
        virtual void SetRenderWorldEnvironment(uint64_t world, const SceneEnvironment* environment) = 0;
        virtual void SetRenderViewWorld(uint64_t viewId, uint64_t world) = 0;

        // Render feature types and instances of modules (xgRenderPass.h), main thread. owner is the module id; the
        // renderer copies descs and strings, and returns 0 for an invalid desc (logged). Unregistering a type removes
        // its instances. UnregisterRenderFeatures drops a module's types (with every instance of them) and the
        // instances it added, without calling it (the engine calls it when a module unloads).
        virtual uint64_t RegisterRenderFeatureType(uint32_t owner, const XG_RenderFeatureTypeDesc* desc) = 0;
        virtual void UnregisterRenderFeatureType(uint64_t type) = 0;
        virtual uint64_t FindRenderFeatureType(const char* id) const = 0;
        // Fills up to capacity infos (each with Size set) and returns how many types are registered.
        virtual uint32_t GetRenderFeatureTypes(XG_RenderFeatureTypeInfo* infos, uint32_t capacity) const = 0;
        virtual bool GetRenderFeatureTypeSlot(uint64_t type, uint32_t slot, XG_RenderSlotDesc* desc) const = 0;
        virtual uint64_t AddRenderFeature(uint32_t owner, uint64_t type, const XG_RenderFeatureDesc* desc) = 0;
        virtual void RemoveRenderFeature(uint64_t feature) = 0;
        virtual void SetRenderFeatureEnabled(uint64_t feature, bool enabled) = 0;
        // XG_RenderFeatureState.
        virtual int32_t GetRenderFeatureState(uint64_t feature) const = 0;
        virtual uint32_t UnregisterRenderFeatures(uint32_t owner) = 0;
        // Settings of render feature types and instances (xgRenderPass.h): a type's setting descs, an instance's type, and
        // its settings block (Get returns the block's size and copies up to size bytes; Set writes size bytes at offset and
        // clamps the settings it touches).
        virtual bool GetRenderFeatureTypeSetting(uint64_t type, uint32_t setting, XG_RenderSettingDesc* desc) const = 0;
        virtual uint64_t GetRenderFeatureType(uint64_t feature) const = 0;
        virtual uint32_t GetRenderFeatureSettings(uint64_t feature, void* data, uint32_t size) const = 0;
        virtual bool SetRenderFeatureSettings(uint64_t feature, uint32_t offset, const void* data, uint32_t size) = 0;
        // The base pipeline's features in order, the added instances of every module (both fill up to capacity entries,
        // each with Size set, and return the full count) and the quality tier (XG_RenderQualityTier).
        virtual uint32_t GetRenderPipelineLayout(XG_RenderPipelineEntry* entries, uint32_t capacity) const = 0;
        virtual uint32_t GetRenderFeatures(XG_RenderFeatureInfo* infos, uint32_t capacity) const = 0;
        virtual uint32_t GetRenderQualityTier() const = 0;
        virtual void SetRenderQualityTier(uint32_t tier) = 0;
        // Copies up to size bytes of a type's default settings into data; returns the block's size (0: no settings).
        virtual uint32_t GetRenderFeatureTypeDefaults(uint64_t type, void* data, uint32_t size) const = 0;

        // Render textures. The id is also a texture id (materials, UI); DestroyTexture destroys it. Returns 0 on failure.
        virtual uint64_t CreateRenderTarget(const RenderTargetDesc* desc) = 0;
        // The scene camera (SetSceneCameras, by actor) that renders into it; 0 = none, the texture keeps its contents.
        virtual void SetRenderTargetCamera(uint64_t id, uint64_t cameraActor) = 0;

        // Moods and zones: each scene view (world 0) runs its render features with their settings blended
        // by the zones at its camera. Returns 0 on failure.
        virtual uint64_t CreateRenderMood(const RenderMoodDesc* desc) = 0;
        virtual void DestroyRenderMood(uint64_t mood) = 0;
        virtual void SetSceneMoodZones(const SceneMoodZone* zones, uint32_t count) = 0;
        // An instance's settings as a camera at position (3 floats) would see them; returns the block's size.
        virtual uint32_t GetRenderFeatureSettingsAt(uint64_t feature, const float* position, void* data, uint32_t size) const = 0;

        // Base pipelines ("xg.Forward", "xg.Deferred"): the views of viewKinds (XG_RenderView* bits) run base from the
        // next frame; false (nothing changes) for an unknown base. GetRenderBasePipeline lists them (null past the
        // last), GetRenderBasePipelineLayout is GetRenderPipelineLayout for one of them, GetRenderBasePipelineOf the
        // base a view kind (one XG_RenderView* bit) runs.
        virtual bool SetRenderBasePipeline(uint32_t viewKinds, const char* base) = 0;
        virtual const char* GetRenderBasePipeline(uint32_t index) const = 0;
        virtual uint32_t GetRenderBasePipelineLayout(const char* base, XG_RenderPipelineEntry* entries, uint32_t capacity) const = 0;
        virtual const char* GetRenderBasePipelineOf(uint32_t viewKind) const = 0;

        // Stage preview: the view runs its render features (in run order: XG_RenderGapRunOrder, then order within the gap) only up to
        // feature, without it (mode 1, before) or with it (mode 2, after), only that feature (mode 3, solo) or every
        // feature but it (mode 4, without); mode 0 or feature 0 clears the cut. The base pipeline's own features always
        // run. A feature that isn't running leaves the full frame.
        virtual void SetRenderViewStage(uint64_t viewId, uint64_t feature, uint32_t mode) = 0;

        // The main window's frame graph a few frames back (timestamps arrive late), with GPU pass times when the device
        // has timestamps. Capture starts at the first call and stops when nobody called for 120 frames, so the first
        // calls return false. info->Size must be set.
        virtual bool GetFrameSnapshot(FrameSnapshotInfo* info, FramePassInfo* passes, uint32_t passCapacity, FrameResourceInfo* resources,
            uint32_t resourceCapacity, FrameAccessInfo* accesses, uint32_t accessCapacity) = 0;

        // The project's pipeline variant budget (0 = none): the renderer logs a warning each time its live pipelines go
        // over it. RenderStats has the counts.
        virtual void SetPipelineBudget(uint32_t budget) = 0;

        // The Frame panel's resource viewer: keep calling SetFrameInspect while it's shown (it stops 120 frames after
        // the last call, or with Resource UINT32_MAX); GetFrameInspect reports the image and the readbacks. Inspecting
        // adds a pass that reads the resource at the end of the frame, which extends a transient's lifetime.
        virtual void SetFrameInspect(const FrameInspectDesc* desc) = 0;
        virtual bool GetFrameInspect(FrameInspectInfo* info) = 0;

        // A view's debug view mode and flags (debug->Size must be set). The histogram (RenderViewDebugFlags::Histogram)
        // arrives a few frames late; GetRenderViewHistogram is false until then and after the flag is cleared.
        virtual void SetRenderViewDebug(uint64_t viewId, const RenderViewDebug* debug) = 0;
        virtual bool GetRenderViewHistogram(uint64_t viewId, RenderViewHistogram* histogram) = 0;

        // What to call this renderer on screen: its name, and whether it draws without a GPU. UTF-8, valid while it exists.
        virtual const char* GetLabel() const = 0;

        // The resolution Scene views, Game views and render textures draw at, relative to their size (0.25 to 1); they're
        // shown at full size.
        // 0 leaves it to the renderer: half without a GPU, full with one. GetRenderScale is what it comes to.
        virtual void SetRenderScale(float scale) = 0;
        virtual float GetRenderScale() const = 0;

        // Changes some of the scene's draws and keeps the others (SetSceneDraws replaces them all). total is how many slots the
        // list has now; slots[i] < total gets draws[i], and a slot listed twice keeps the last. New slots are empty until
        // set. An empty slot is a zeroed SceneDraw (Mesh 0) and draws nothing. Keep a draw in its slot while it exists: what
        // the renderer remembers from frame to frame goes with the slot.
        virtual void UpdateSceneDraws(const uint32_t* slots, const SceneDraw* draws, uint32_t count, uint32_t total) = 0;

        // CreateMesh with the mesh's meshlets (null, or data that doesn't fit the mesh: as CreateMesh). The renderer decides
        // where it uses them; the picture is the same either way.
        virtual uint64_t CreateMeshWithMeshlets(const MeshDesc* desc, const MeshletsDesc* meshlets) = 0;

        // The edge in texels of the texture that holds the shadow maps of point and spot lights (1024 to 8192, a power of
        // two; 0 = these lights cast none). 4096 until it is set.
        virtual void SetLightShadowAtlas(uint32_t size) = 0;

        // The game's UI of one render view, drawn over everything else in it until the next call (copied; null clears).
        // Texture ids that don't exist are drawn without a texture.
        // On a render texture without a camera it is all there is: cleared to nothing, and drawn again only after a change.
        virtual void SetRenderViewUI(uint64_t viewId, const UIRenderList* list) = 0;
        // The render views and the sizes they were asked for, render textures left out. Returns how many there are.
        virtual uint32_t GetRenderViews(RenderViewSize* views, uint32_t capacity) const = 0;

        // The game's UI on a flat surface in the scene, shown by every view of it. id: the caller's own. list null: what it
        // shows stays the same (its ToClip isn't used). place null: removes it.
        virtual void SetUISurface(uint64_t id, const UIRenderList* list, const UISurfacePlace* place) = 0;

        // How the shadows of lights with a size (SceneLight::Position[3]) are smoothed, a xg::SoftShadows. ByQualityTier until it is set.
        virtual void SetSoftShadows(uint32_t way) = 0;

        // The Tonemap curve the pipeline of the views of viewKinds (XG_RenderView* bits) sets, a xg::TonemapCurve; -1 = none:
        // the scene environment's, else Neutral. Moods override either.
        virtual void SetRenderViewTonemap(uint32_t viewKinds, int32_t curve) = 0;
        // The mood on top of a setting (by type id and setting name) for a camera at position (3 floats); 0 = none there.
        virtual uint64_t GetRenderMoodAt(const char* type, const char* setting, const float* position) const = 0;

        // The measured draws of a view with RenderViewDebugFlags::Density, a few frames late: fills up to capacity items by slot
        // and returns how many there are. info->Frame is 0 until the first measurement arrives.
        virtual uint32_t GetRenderViewDensity(uint64_t viewId, RenderViewDensity* info, RenderViewDensityItem* items, uint32_t capacity) = 0;

        // How the edges in the views' pictures are smoothed, a xg::AntiAliasing. ByQualityTier until it is set.
        virtual void SetAntiAliasing(uint32_t way) = 0;

        // The real time since the last frame in seconds, before each Render: what eye adaptation moves by. 0 until it is set.
        virtual void SetFrameTime(float seconds) = 0;
    };

    // The label when there is no renderer.
    inline constexpr const char* NoRendererLabel = "UI only";

    class JobSystem;

    XG_DECLARE_MODULE_FUNCTION(XG_CreateRenderer, Renderer*, Window&);
    XG_DECLARE_MODULE_FUNCTION(XG_DestroyRenderer, void, Renderer*);
    // Optional: renderer DLLs link their own xgBase, so the engine hands them its logger before XG_CreateRenderer.
    XG_DECLARE_MODULE_FUNCTION(XG_RendererSetLogger, void, Logger*);
    // Optional, before XG_CreateRenderer: the engine's job system (pipelines compile on its workers) and the folder the
    // driver's pipeline cache is kept in (UTF-8).
    XG_DECLARE_MODULE_FUNCTION(XG_RendererSetJobSystem, void, JobSystem*);
    XG_DECLARE_MODULE_FUNCTION(XG_RendererSetCacheFolder, void, const char*);
    // Optional, before XG_CreateRenderer: whether to draw with the processor when there's no graphics card.
    XG_DECLARE_MODULE_FUNCTION(XG_RendererSetSoftware, void, bool);

	XG_DECLARE_UNIQUE(Renderer)

    XG_API RendererUnique CreateRenderer(Window& window, JobSystem* jobs = nullptr, bool software = true);
    XG_API void      DestroyRenderer(RendererUnique& renderer);

}

XG_DECLARE_MODULE(xg, Renderer)
