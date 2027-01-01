// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// CPU-side layouts that match the built-in shaders in xgShaders/src. Shared by every renderer.
#pragma once
#include <cstdint>
#include "xgColor.h"

namespace xg::shaders {

    // The push constants of src/scene.lines.hlsl. HalfSize: half the view in pixels. Nearer: what brings a line nearer in clip
    // space. Width in pixels. Buffer and Offset: where the lines are (xg::DebugLine).
    struct LineConstants
    {
        float ViewProjection[16];
        float HalfSize[2];
        float Nearer;
        float Width;
        uint32_t Buffer;
        uint32_t Offset;
    };
    static_assert(sizeof(LineConstants) == 88, "LineConstants must match scene.lines.hlsl");

    // src/scene.textured.hlsl VSInput: POSITION (float3), TEXCOORD0 (float2), COLOR0 (RGBA8 unorm).
    struct SceneTexturedVertex
    {
        float X, Y, Z;
        float U, V;
        Color32 Color;
    };
    static_assert(sizeof(SceneTexturedVertex) == 24, "SceneTexturedVertex must match the scene.textured.hlsl input layout");

    // src/scene.textured.hlsl SceneConstants: the view-projection, then the texture mode, padded to 16 bytes.
    struct SceneTexturedConstants
    {
        float ViewProjection[16];
        uint32_t Mode;
        uint32_t Padding[3];
    };
    static_assert(sizeof(SceneTexturedConstants) == 80, "SceneTexturedConstants must match scene.textured.hlsl");

    // src/scene.lit.hlsl VSInput, the .xdv vertex layout: POSITION, NORMAL (float3), TANGENT (float4, w = handedness),
    // TEXCOORD0 (float2), COLOR0 (RGBA8 unorm).
    struct SceneLitVertex
    {
        float X, Y, Z;
        float NX, NY, NZ;
        float TX, TY, TZ, TW;
        float U, V;
        Color32 Color;
    };
    static_assert(sizeof(SceneLitVertex) == 52, "SceneLitVertex must match scene.lit.hlsl and the .xdv stride");

    // include/draw.common.hlsli XGDrawConstants (128 bytes, Vulkan's guaranteed push constant size), the push constants
    // of scene mesh draws (surface shaders, scene.lit, scene.overdraw): the view-projection, then either the world
    // matrix's first three rows with the translation in w (InstanceBuffer = DirectDraw) or the instance list: one uint
    // instance index per instance at ListOffset bytes in the raw buffer ListBuffer, selecting GpuInstances in
    // InstanceBuffer. Texture is scene.lit's bindless texture index.
    inline constexpr uint32_t DirectDraw = 0xFFFFFFFFu;
    struct DrawConstants
    {
        float ViewProjection[16];
        float WorldRows[12];
        uint32_t InstanceBuffer;
        uint32_t ListBuffer;
        uint32_t ListOffset;
        uint32_t Texture;
    };
    static_assert(sizeof(DrawConstants) == 128, "DrawConstants must match draw.common.hlsli");

    // include/cull.common.hlsli XGCullConstants: the view's clip planes, the bindless indices of the GPU scene's buffers
    // and of the two buffers written, and the layers the view skips (one bit each). Instances carries CullSkipHidden when the view
    // also skips what is hidden in the editor.
    inline constexpr uint32_t CullSkipHidden = 1u << 31;
    struct CullConstants
    {
        float Planes[6][4];
        uint32_t Instances;
        uint32_t Slots;
        uint32_t Bins;
        uint32_t Work;
        uint32_t Arguments;
        uint32_t SlotCount;
        uint32_t BinCount;
        uint32_t SkipLayers;
    };
    static_assert(sizeof(CullConstants) == 128, "CullConstants must match cull.common.hlsli");

    // include/occlusion.common.hlsli XGOcclusionConstants (SetConstants): the view-projection's rows, the bindless indices of the
    // visibility history (one uint per instance) and the depth pyramid, the step (Late: after the pyramid; TakeAll: no
    // history yet, so everything in view is drawn early), the view's size and the pyramid levels' byte offsets.
    inline constexpr uint32_t MaxPyramidLevels = 16;
    struct OcclusionConstants
    {
        float ViewProjection[16];
        uint32_t History;
        uint32_t Pyramid;
        uint32_t Late;
        uint32_t TakeAll;
        uint32_t Width;
        uint32_t Height;
        uint32_t LevelCount;
        uint32_t Reserved;
        uint32_t Levels[MaxPyramidLevels];
        // Only for the meshlet steps: the index list written, the arguments of the list's instances, the triangles that fit in
        // the index list, and the fewest in view for which meshes are drawn by meshlet.
        uint32_t MeshletIndices;
        uint32_t InstanceArguments;
        uint32_t MeshletCapacity;
        uint32_t MeshletMinTriangles;
    };
    static_assert(sizeof(OcclusionConstants) == 176, "OcclusionConstants must match occlusion.common.hlsli");

    // src/surface.meshlet.hlsl MeshletDraw, in place of the first WorldRows of an instanced draw's DrawConstants: the bindless
    // indices of the mesh's meshlet and vertex buffers, where the meshlets' vertices start (bytes) and the mesh's meshlets.
    struct MeshletDrawConstants
    {
        uint32_t Meshlets;
        uint32_t VertexOffset;
        uint32_t Vertices;
        uint32_t MeshletCount;
    };
    static_assert(sizeof(MeshletDrawConstants) == 16, "MeshletDrawConstants must match surface.meshlet.hlsl");

    // src/cull.pyramid.hlsl XGPyramidConstants: one level, from the depth texture (bindless index Depth) or the level at
    // SourceOffset bytes of the pyramid buffer.
    struct PyramidConstants
    {
        uint32_t Pyramid;
        uint32_t Depth;
        uint32_t FromDepth;
        uint32_t SourceOffset;
        uint32_t TargetOffset;
        uint32_t SourceWidth;
        uint32_t SourceHeight;
        uint32_t Reserved;
    };
    static_assert(sizeof(PyramidConstants) == 32, "PyramidConstants must match cull.pyramid.hlsl");

    // shadow.blocks.hlsl: one level of a part of a shadow map's blocks.
    struct ShadowBlocksConstants
    {
        uint32_t Map;
        uint32_t Blocks;
        uint32_t Source;
        uint32_t Target;
        uint32_t Origin[2];
        uint32_t Size[2];
        uint32_t Row;
        uint32_t FromDepth;
    };
    static_assert(sizeof(ShadowBlocksConstants) == 40, "ShadowBlocksConstants must match shadow.blocks.hlsl");

    // include/surface.common.hlsli XGPass (b2, set 1 binding 1): the lights and camera of the view being drawn. Ambient.w
    // is the light count (ambient lights excluded); CameraPosition.w is 1 when the view is lit by scene lights, 0 when
    // surfaces use the fixed editor light.
    inline constexpr uint32_t MaxPassLights = 8;
    inline constexpr uint32_t MaxPassCascades = 4;
    inline constexpr int32_t CurvedShadowTiles = 65536;
    struct PassConstants
    {
        float Ambient[4];
        float CameraPosition[4];
        // xyz world position (point, spot), w range.
        float LightPosition[MaxPassLights][4];
        // rgb linear colour times intensity, w the type (0 directional, 1 point, 2 spot).
        float LightColor[MaxPassLights][4];
        // xyz the direction the light shines in (unit), w its shadow tile + 1 (0: it casts none), negative for the
        // first of six tiles along the world axes (+X, -X, +Y, -Y, +Z, -Z); CurvedShadowTiles more for the first of two
        // curved tiles (+Y, -Y).
        float LightDirection[MaxPassLights][4];
        // x cosine of the outer cone half-angle, y 1 / (cos inner - cos outer) (spot), z the size that softens its shadow: the
        // tangent of half the angle it is seen at (directional) or its radius (point, spot), 0 without soft shadows.
        float LightSpot[MaxPassLights][4];
        // The axes the sun's cascades lie on (xyz, unit) and the point they surround, w the number of cascades.
        float ShadowRight[4];
        float ShadowUp[4];
        float ShadowForward[4];
        float ShadowCenter[4];
        // x the shadow texture's bindless index, y the pass light it shadows (~0: none), z the edge of a cascade's tile in texels.
        uint32_t ShadowInfo[4];
        // x depth bias (a share of the light's range or the cascade's reach), y normal offset (world units), w strength (0..1).
        float ShadowParams[4];
        // rgb linear fog colour, w density.
        float Fog[4];
        // x fog start distance, y exposure (0: none), z 1 when fog is on.
        float FogParams[4];
        // x the debug view mode surfaces show (RenderViewDebugMode 1..4, 8 or 9, 0 none). The light shadows: y the atlas' bindless
        // index, z the buffer index and w the byte offset of the frame's LightShadowTile records.
        uint32_t Debug[4];
        // Per cascade: the size of a texel, how far from ShadowCenter it reaches, where its depths start and one over their range.
        float ShadowCascades[MaxPassCascades][4];
        // Soft shadows: x how they are read (softshadow.common.hlsli), y the buffer with the blocks of the sun's shadow map and z of the
        // light shadow atlas (~0: none), w the atlas' edge in texels.
        uint32_t Soft[4];
        // x the bindless index of the view's ambient occlusion (~0: none), y how much it also darkens lights (a float's bits).
        uint32_t Occlusion[4];
    };
    static_assert(sizeof(PassConstants) == 784, "PassConstants must match lighting.common.hlsli");

    // One tile of the light shadow atlas, as lighting.common.hlsli reads it.
    struct LightShadowTile
    {
        // World to the tile's clip space (row vectors), or a curved tile's matrix (shadow.common.hlsli).
        float Matrix[16];
        // x, y its corner and z its edge in the atlas, in texels (0: not drawn, everything is lit); w the offset along the normal per metre from the light.
        float Place[4];
        // Soft shadows: x the penumbra's radius in texels per unit of depth (0: not soft), y the widest it is drawn, z where a curved
        // tile starts as a share of the range (0: flat), w how much the depth changes with one over the distance (flat).
        float Soft[4];
    };
    static_assert(sizeof(LightShadowTile) == 96, "LightShadowTile must match lighting.common.hlsli");

}
