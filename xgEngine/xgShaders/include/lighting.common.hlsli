// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The scene lighting shared by surface shaders (surface.common.hlsli) and the deferred lighting pass: the XGPass
// constants (the view's lights, camera, sun shadow, light shadows, fog), XGLightingAt, XGLighting and XGApplyEnvironment.
// Include it after XGTextures is declared.

#ifndef XGE_LIGHTING_COMMON_HLSLI
#define XGE_LIGHTING_COMMON_HLSLI

#include "buffer.common.hlsli"
#include "shadow.common.hlsli"

#define XG_MAX_LIGHTS 8

[[vk::binding(1, 1)]] cbuffer XGPass : register(b2)
{
    float4 XGAmbient;
    float4 XGCameraPosition;
    float4 XGLightPosition[XG_MAX_LIGHTS];
    float4 XGLightColor[XG_MAX_LIGHTS];
    float4 XGLightDirection[XG_MAX_LIGHTS];
    float4 XGLightSpot[XG_MAX_LIGHTS];
    row_major float4x4 XGShadowMatrix;
    uint4 XGShadowInfo;
    float4 XGShadowParams;
    float4 XGFog;
    float4 XGFogParams;
    // x the debug view mode surfaces show (RenderViewDebugMode 1 lighting, 2 albedo, 3 normals, 4 roughness; 0 none).
    // y the light shadow atlas, z the buffer and w the byte offset of its tiles.
    uint4 XGDebug;
};

// The colour of a surface debug view mode (XGDebug.x): the light it takes, its albedo, its normal as 0..1 or its
// roughness as grey.
float3 XGDebugColor(uint mode, float3 albedo, float3 normal, float roughness, float3 lighting)
{
    if (mode == 1)
        return lighting;
    if (mode == 2)
        return saturate(albedo);
    if (mode == 3)
        return normalize(normal) * 0.5f + 0.5f;
    return saturate(roughness).xxx;
}

// The editor's light: a fixed directional light plus ambient, as in the built-in lit shader.
float XGEditorLighting(float3 normal)
{
    float3 n = normalize(normal);
    float3 l = normalize(float3(-0.4f, 0.8f, -0.45f));
    return 0.3f + 0.7f * saturate(dot(n, l));
}

bool XGSceneLit()
{
    return XGCameraPosition.w != 0.0f;
}

uint XGLightCount()
{
    return min((uint)XGAmbient.w, (uint)XG_MAX_LIGHTS);
}

// How much of light i reaches a surface at worldPosition with unit normal n: the cosine term times distance and cone falloff.
float XGLightFactor(uint i, float3 n, float3 worldPosition, bool directionalOnly)
{
    float type = XGLightColor[i].w;
    if (type < 0.5f)
        return saturate(dot(n, -XGLightDirection[i].xyz));
    if (directionalOnly)
        return 0.0f;
    float3 toLight = XGLightPosition[i].xyz - worldPosition;
    float distance = length(toLight);
    float3 l = toLight / max(distance, 1e-4f);
    float range = max(XGLightPosition[i].w, 1e-4f);
    float ratio = distance / range;
    float window = saturate(1.0f - ratio * ratio * ratio * ratio);
    float factor = saturate(dot(n, l)) * window * window / (distance * distance + 1.0f);
    if (type > 1.5f)
    {
        float cone = saturate((dot(-l, XGLightDirection[i].xyz) - XGLightSpot[i].x) * XGLightSpot[i].y);
        factor *= cone * cone;
    }
    return factor;
}

// How much of the shadow-casting light reaches worldPosition (1 = lit): 3x3 comparisons in the sun's shadow map.
float XGShadow(float3 worldPosition, float3 n)
{
    float3 offset = worldPosition + n * XGShadowParams.y;
    float4 clip = mul(float4(offset, 1.0f), XGShadowMatrix);
    float3 ndc = clip.xyz / clip.w;
    float2 uv = float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f);
    if (any(uv < 0.0f) || any(uv > 1.0f) || ndc.z > 1.0f)
        return 1.0f;
    int size = (int)XGShadowInfo.z;
    int2 center = int2(uv * size);
    float depth = ndc.z - XGShadowParams.x;
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
        {
            int2 texel = clamp(center + int2(x, y), int2(0, 0), int2(size - 1, size - 1));
            lit += depth <= XGTextures[XGShadowInfo.x].Load(int3(texel, 0)).r ? 1.0f : 0.0f;
        }
    return lerp(1.0f, lit / 9.0f, XGShadowParams.w);
}

static const uint XGShadowTileStride = 96;
static const int XGCurvedShadowTiles = 65536;

// How much of light i reaches worldPosition (1 = lit): 3x3 comparisons in its tile of the light shadow atlas. tiles is the
// light's tile + 1, negative for the first of six along the world axes; XGCurvedShadowTiles more for the first of two curved
// ones, up and down.
float XGLightShadow(uint i, int tiles, float3 worldPosition, float3 n)
{
    bool curved = tiles > XGCurvedShadowTiles;
    if (curved)
        tiles -= XGCurvedShadowTiles;
    ByteAddressBuffer records = XGBuffers[XGDebug.z];
    uint base = XGDebug.w + (uint)(abs(tiles) - 1) * XGShadowTileStride;
    float4 place = asfloat(records.Load4(base + 64));
    float3 away = worldPosition - XGLightPosition[i].xyz;
    float3 lengths = abs(away);
    float reach = curved ? length(away) : tiles < 0 ? max(lengths.x, max(lengths.y, lengths.z)) : dot(away, XGLightDirection[i].xyz);
    float3 offset = worldPosition + n * (XGShadowParams.y + reach * place.w) - normalize(away) * (XGShadowParams.x * XGLightPosition[i].w);
    if (tiles < 0)
    {
        float3 from = offset - XGLightPosition[i].xyz;
        float3 size = abs(from);
        uint axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
        base += (axis * 2 + (from[axis] < 0.0f ? 1 : 0)) * XGShadowTileStride;
        place = asfloat(records.Load4(base + 64));
        if (place.z == 0.0f)
            return 1.0f;
    }
    if (curved && offset.y < XGLightPosition[i].y)
    {
        base += XGShadowTileStride;
        place = asfloat(records.Load4(base + 64));
    }
    float4 rows[4] = { asfloat(records.Load4(base)), asfloat(records.Load4(base + 16)), asfloat(records.Load4(base + 32)), asfloat(records.Load4(base + 48)) };
    float4 clip = offset.x * rows[0] + offset.y * rows[1] + offset.z * rows[2] + rows[3];
    float3 ndc;
    if (curved)
        ndc = XGCurvedShadowPlace(clip.xyz, float4(rows[0].w, rows[1].w, rows[2].w, rows[3].w));
    else
    {
        if (clip.w <= 0.0f || clip.z <= 0.0f)
            return 1.0f;
        ndc = clip.xyz / clip.w;
    }
    int2 corner = int2(place.xy);
    int2 center = corner + clamp(int2(float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f) * place.z), 1, (int)place.z - 2);
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += ndc.z <= XGTextures[XGDebug.y].Load(int3(center + int2(x, y), 0)).r ? 1.0f : 0.0f;
    return lerp(1.0f, lit / 9.0f, XGShadowParams.w);
}

float3 XGLightingAt(float3 normal, float3 worldPosition)
{
    if (!XGSceneLit())
        return XGEditorLighting(normal).xxx;
    uint count = XGLightCount();
    float3 n = normalize(normal);
    float3 result = XGAmbient.rgb;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 light = XGLightColor[i].rgb * XGLightFactor(i, n, worldPosition, false);
        if (i == XGShadowInfo.y)
            light *= XGShadow(worldPosition, n);
        int tiles = (int)XGLightDirection[i].w;
        if (tiles != 0 && any(light != 0.0f))
            light *= XGLightShadow(i, tiles, worldPosition, n);
        result += light;
    }
    return result;
}

// Fog towards the camera and the exposure, for the generated forward pass.
float3 XGApplyEnvironment(float3 color, float3 worldPosition)
{
    if (XGFogParams.z != 0.0f)
    {
        float distance = length(worldPosition - XGCameraPosition.xyz);
        float fog = 1.0f - exp(-XGFog.a * max(distance - XGFogParams.x, 0.0f));
        color = lerp(color, XGFog.rgb, saturate(fog));
    }
    if (XGFogParams.y != 0.0f)
        color *= XGFogParams.y;
    return color;
}

float XGLighting(float3 normal)
{
    if (!XGSceneLit())
        return XGEditorLighting(normal);
    uint count = XGLightCount();
    float3 n = normalize(normal);
    float3 result = XGAmbient.rgb;
    [loop] for (uint i = 0; i < count; ++i)
        result += XGLightColor[i].rgb * XGLightFactor(i, n, float3(0.0f, 0.0f, 0.0f), true);
    return dot(result, float3(0.2126f, 0.7152f, 0.0722f));
}

#endif
