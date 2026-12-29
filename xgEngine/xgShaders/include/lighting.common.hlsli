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
#include "softshadow.common.hlsli"

#define XG_MAX_LIGHTS 8
#define XG_MAX_CASCADES 4

[[vk::binding(1, 1)]] cbuffer XGPass : register(b2)
{
    float4 XGAmbient;
    float4 XGCameraPosition;
    float4 XGLightPosition[XG_MAX_LIGHTS];
    float4 XGLightColor[XG_MAX_LIGHTS];
    float4 XGLightDirection[XG_MAX_LIGHTS];
    float4 XGLightSpot[XG_MAX_LIGHTS];
    float4 XGShadowRight;
    float4 XGShadowUp;
    float4 XGShadowForward;
    float4 XGShadowCenter;
    uint4 XGShadowInfo;
    float4 XGShadowParams;
    float4 XGFog;
    float4 XGFogParams;
    // x the debug view mode surfaces show (RenderViewDebugMode 1 lighting, 2 albedo, 3 normals, 4 roughness, 8 shadow
    // cascades; 0 none).
    // y the light shadow atlas, z the buffer and w the byte offset of its tiles.
    uint4 XGDebug;
    float4 XGShadowCascades[XG_MAX_CASCADES];
    uint4 XGSoft;
    // x the view's ambient occlusion (~0: none), y how much it also darkens lights (a float's bits).
    uint4 XGOcclusion;
};

static const uint XGDebugShadowCascades = 8;
static const uint XGDebugAmbientOcclusion = 9;

// True for the debug view modes that show XGDebugColor in place of the lit surface.
bool XGDebugReplaces()
{
    return XGDebug.x != 0 && XGDebug.x != XGDebugShadowCascades;
}

// The colour of a surface debug view mode (XGDebug.x): the light it takes, its albedo, its normal as 0..1, its
// roughness as grey or the ambient light its surroundings leave it.
float3 XGDebugColor(uint mode, float3 albedo, float3 normal, float roughness, float3 lighting, float occlusion = 1.0f)
{
    if (mode == XGDebugAmbientOcclusion)
        return occlusion.xxx;
    if (mode == 1)
        return lighting;
    if (mode == 2)
        return saturate(albedo);
    if (mode == 3)
        return normalize(normal) * 0.5f + 0.5f;
    return saturate(roughness).xxx;
}

// How much ambient light (x) and other light (y) reaches the surface at a pixel past what is close to it.
float2 XGOcclusionAt(int2 pixel)
{
    if (XGOcclusion.x == ~0u)
        return float2(1.0f, 1.0f);
    float light = XGTextures[XGOcclusion.x].Load(int3(pixel, 0)).r;
    return float2(light, lerp(1.0f, light, asfloat(XGOcclusion.y)));
}

// The editor's light: a fixed directional light plus ambient, as in the built-in lit shader.
float XGEditorLighting(float3 normal, float2 occlusion = float2(1.0f, 1.0f))
{
    float3 n = normalize(normal);
    float3 l = normalize(float3(-0.4f, 0.8f, -0.45f));
    return 0.3f * occlusion.x + 0.7f * saturate(dot(n, l)) * occlusion.y;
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

// How much each texel of a row of three counts for a place f (0..1) in the middle one. In both directions this is the mean of
// four bilinear comparisons half a texel away, so shadow edges move smoothly from texel to texel.
float3 XGShadowWeights(float f)
{
    return float3(1.0f - f, 1.0f, f) * 0.5f;
}

// One cascade of the sun's shadow (1 = lit): 3x3 weighted comparisons, or a soft shadow for a sun with a size. Texel t of its grid lies at t modulo the tile's size.
float XGCascadeShadow(uint index, float3 worldPosition, float3 n)
{
    float4 cascade = XGShadowCascades[index];
    float3 offset = worldPosition + n * (XGShadowParams.y + cascade.x * 1.5f);
    int size = (int)XGShadowInfo.z;
    int2 corner = int2(index & 1, index >> 1) * size;
    float2 at = float2(dot(offset, XGShadowRight.xyz), -dot(offset, XGShadowUp.xyz)) / cascade.x;
    int2 texel = int2(floor(at));
    float3 across = XGShadowWeights(at.x - floor(at.x));
    float3 down = XGShadowWeights(at.y - floor(at.y));
    float depth = (dot(offset, XGShadowForward.xyz) - XGShadowParams.x * cascade.y - cascade.z) * cascade.w;
    float sunSize = XGLightSpot[XGShadowInfo.y].z;
    [branch] if (sunSize > 0.0f)
    {
        uint count = (uint)XGShadowCenter.w;
        XGSoftPlace place;
        place.Map = XGShadowInfo.x;
        place.Corner = corner;
        place.Size = size;
        place.Wraps = true;
        place.At = at;
        place.Depth = depth;
        place.Slope = float2(-dot(n, XGShadowRight.xyz), dot(n, XGShadowUp.xyz)) * (cascade.x * cascade.w / min(dot(n, XGShadowForward.xyz), -0.08f));
        place.Scale = sunSize / (cascade.w * cascade.x);
        place.Most = 16.0f;
        place.CurveStart = 0.0f;
        place.Blocks = XGSoft.y;
        place.Extent = uint2(count > 1 ? 2 : 1, count > 2 ? 2 : 1) * (uint)size;
        return XGSoftShadow(place, XGSoft.x);
    }
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += depth <= XGTextures[XGShadowInfo.x].Load(int3(corner + ((texel + int2(x, y)) & (size - 1)), 0)).r ? across[x + 1] * down[y + 1] : 0.0f;
    return lit;
}

uint XGCascadeCount()
{
    return min((uint)XGShadowCenter.w, (uint)XG_MAX_CASCADES);
}

// The nearest cascade that reaches worldPosition (XGCascadeCount() when none does) and how far it has faded into the next one,
// over the last tenth of its reach.
uint XGCascadeAt(float3 worldPosition, out float fade)
{
    float distance = length(worldPosition - XGShadowCenter.xyz);
    uint count = XGCascadeCount();
    uint index = 0;
    fade = 0.0f;
    [loop] while (index < count && distance >= XGShadowCascades[index].y)
        ++index;
    if (index < count)
        fade = saturate((distance / XGShadowCascades[index].y - 0.9f) * 10.0f);
    return index;
}

// How much of the sun reaches worldPosition (1 = lit): its cascade, fading into the next one, and the last one into light.
float XGShadow(float3 worldPosition, float3 n)
{
    uint count = XGCascadeCount();
    float fade;
    uint index = XGCascadeAt(worldPosition, fade);
    if (index >= count)
        return 1.0f;
    float lit = XGCascadeShadow(index, worldPosition, n);
    [branch] if (fade > 0.0f)
    {
        float next = 1.0f;
        [branch] if (index + 1 < count)
            next = XGCascadeShadow(index + 1, worldPosition, n);
        lit = lerp(lit, next, fade);
    }
    return lerp(1.0f, lit, XGShadowParams.w);
}

// The Inspector's cascade colours (ShadowCascadeDrawers.cs), linear and as bright as they go; white past the last cascade.
static const float3 XGCascadeTints[XG_MAX_CASCADES + 1] =
{
    float3(0.471f, 1.000f, 0.432f),
    float3(0.336f, 0.550f, 1.000f),
    float3(1.000f, 0.796f, 0.208f),
    float3(1.000f, 0.358f, 0.270f),
    float3(1.0f, 1.0f, 1.0f),
};

// The tint of the shadow cascades debug view mode.
float3 XGCascadeTint(float3 worldPosition)
{
    uint count = XGCascadeCount();
    float fade;
    uint index = XGCascadeAt(worldPosition, fade);
    uint last = XG_MAX_CASCADES;
    return lerp(XGCascadeTints[index < count ? index : last], XGCascadeTints[index + 1 < count ? index + 1 : last], fade);
}

static const uint XGShadowTileStride = 96;
static const int XGCurvedShadowTiles = 65536;

// Where offset lies on a light's shadow tile: xy in texels, z the depth.
float3 XGLightShadowPlace(float4 rows[4], bool curved, float size, float3 offset)
{
    float4 clip = offset.x * rows[0] + offset.y * rows[1] + offset.z * rows[2] + rows[3];
    float3 ndc = curved ? XGCurvedShadowPlace(clip.xyz, float4(rows[0].w, rows[1].w, rows[2].w, rows[3].w)) : clip.xyz / clip.w;
    return float3(float2(ndc.x * 0.5f + 0.5f, 0.5f - ndc.y * 0.5f) * size, ndc.z);
}

// How the depth of the plane through offset with normal n changes per texel of the tile. texel: what one covers a metre away from the light.
float2 XGLightShadowSlope(float4 rows[4], bool curved, float size, float3 offset, float3 fromLight, float3 n, float texel, float depthScale, float3 at)
{
    float distance = length(fromLight);
    if (!curved)
    {
        float facing = min(dot(n, fromLight), -0.08f * distance);
        float covered = texel * size * 0.5f;
        float2 across = float2(dot(n, float3(rows[0].x, rows[1].x, rows[2].x)), dot(n, float3(rows[0].y, rows[1].y, rows[2].y))) * covered;
        return float2(-across.x, across.y) * (depthScale * texel / facing);
    }
    float3 side = normalize(abs(n.y) < 0.9f ? cross(n, float3(0.0f, 1.0f, 0.0f)) : cross(n, float3(1.0f, 0.0f, 0.0f)));
    float reach = texel * distance;
    float3 a = XGLightShadowPlace(rows, true, size, offset + side * reach) - at;
    float3 b = XGLightShadowPlace(rows, true, size, offset + cross(n, side) * reach) - at;
    float area = a.x * b.y - a.y * b.x;
    if (abs(area) < 0.02f)
        return float2(0.0f, 0.0f);
    return float2(a.z * b.y - b.z * a.y, b.z * a.x - a.z * b.x) / area;
}

// How much of light i reaches worldPosition (1 = lit): 3x3 weighted comparisons, or a soft shadow for a light with a size, in its tile of the light shadow atlas. tiles is the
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
    if (!curved)
    {
        float2 ahead = offset.x * rows[0].zw + offset.y * rows[1].zw + offset.z * rows[2].zw + rows[3].zw;
        if (ahead.x <= 0.0f || ahead.y <= 0.0f)
            return 1.0f;
    }
    float3 found = XGLightShadowPlace(rows, curved, place.z, offset);
    int2 corner = int2(place.xy);
    float4 soft = asfloat(records.Load4(base + 80));
    [branch] if (soft.x > 0.0f)
    {
        XGSoftPlace spot;
        spot.Map = XGDebug.y;
        spot.Corner = corner;
        spot.Size = (int)place.z;
        spot.Wraps = false;
        spot.At = found.xy;
        spot.Depth = found.z;
        spot.Slope = XGLightShadowSlope(rows, curved, place.z, offset, offset - XGLightPosition[i].xyz, n, place.w / 1.5f, soft.w, found);
        float2 bent = (found.xy / place.z * 2.0f - 1.0f) / rows[3].w;
        spot.Scale = curved ? soft.x * (1.0f + dot(bent, bent)) : soft.x;
        spot.Most = soft.y;
        spot.CurveStart = soft.z;
        spot.Blocks = curved ? XGNoBlocks : XGSoft.z;
        spot.Extent = XGSoft.ww;
        return lerp(1.0f, XGSoftShadow(spot, XGSoft.x), XGShadowParams.w);
    }
    float2 at = clamp(found.xy, 1.0f, place.z - 1.001f);
    int2 center = corner + int2(at);
    float3 across = XGShadowWeights(frac(at.x));
    float3 down = XGShadowWeights(frac(at.y));
    float lit = 0.0f;
    [unroll] for (int y = -1; y <= 1; ++y)
        [unroll] for (int x = -1; x <= 1; ++x)
            lit += found.z <= XGTextures[XGDebug.y].Load(int3(center + int2(x, y), 0)).r ? across[x + 1] * down[y + 1] : 0.0f;
    return lerp(1.0f, lit, XGShadowParams.w);
}

// occlusion: XGOcclusionAt of the pixel.
float3 XGLightingAt(float3 normal, float3 worldPosition, float2 occlusion = float2(1.0f, 1.0f))
{
    if (!XGSceneLit())
        return XGEditorLighting(normal, occlusion).xxx;
    uint count = XGLightCount();
    float3 n = normalize(normal);
    float3 result = XGAmbient.rgb * occlusion.x;
    [loop] for (uint i = 0; i < count; ++i)
    {
        float3 light = XGLightColor[i].rgb * XGLightFactor(i, n, worldPosition, false);
        if (i == XGShadowInfo.y && any(light != 0.0f))
            light *= XGShadow(worldPosition, n);
        int tiles = (int)XGLightDirection[i].w;
        if (tiles != 0 && any(light != 0.0f))
            light *= XGLightShadow(i, tiles, worldPosition, n);
        result += light * occlusion.y;
    }
    return result;
}

// Fog towards the camera and the exposure, and the shadow cascades debug view mode's tint.
float3 XGApplyEnvironment(float3 color, float3 worldPosition)
{
    [branch] if (XGDebug.x == XGDebugShadowCascades)
        color = dot(color, float3(0.2126f, 0.7152f, 0.0722f)) * XGCascadeTint(worldPosition);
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
