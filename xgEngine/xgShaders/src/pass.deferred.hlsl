// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The deferred lighting pass (View.DeferredLighting): lights the G-buffer the surface shaders wrote (XGGBufferPS in
// surface.entry.hlsli) with the view's lights, shadow and fog, the same way the forward pass does, into the HDR colour.
// Inputs: 0 the G-buffer colour (emissive, or the unlit colour; alpha = opacity), 1 albedo (alpha = diffuse), 2 the
// normal (alpha: 0 nothing drawn, 0.5 unlit, 1 lit), 3 depth. XGParams[0..3]: the inverse view-projection. In the
// roughness debug view mode (XGDebug.x 4) input 0 is the G-buffer material instead. The view's ambient occlusion, when a feature
// made one (XGOcclusion), darkens the ambient light.
#include "../include/pass.common.hlsli"
#include "../include/lighting.common.hlsli"

XGFullscreenOutput VSMain(uint id : SV_VertexID)
{
    return XGFullscreenVS(id);
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    float4 color = XGLoadInput(0, pixel);
    float4 normal = XGLoadInput(2, pixel);
    if (normal.a <= 0.0f)
        return color;
    float depth = XGTextures[NonUniformResourceIndex(XGInputIndex(3))].Load(int3(pixel, 0)).r;
    float2 ndc = float2(input.uv.x * 2.0f - 1.0f, 1.0f - input.uv.y * 2.0f);
    float4x4 inverseViewProjection = float4x4(XGParams[0], XGParams[1], XGParams[2], XGParams[3]);
    float4 world = mul(float4(ndc, depth, 1.0f), inverseViewProjection);
    float3 worldPosition = world.xyz / world.w;
    if (XGDebugReplaces())
    {
        float4 surface = XGLoadInput(1, pixel);
        float3 lighting = normal.a > 0.75f ? XGLightingAt(normal.xyz, worldPosition, XGOcclusionAt(pixel)) * surface.a : float3(1.0f, 1.0f, 1.0f);
        return float4(XGDebugColor(XGDebug.x, surface.rgb, normal.xyz, color.r, lighting, normal.a > 0.75f ? XGOcclusionAt(pixel).x : 1.0f), 1.0f);
    }
    float3 result = color.rgb;
    if (normal.a > 0.75f)
    {
        float4 albedo = XGLoadInput(1, pixel);
        result += albedo.rgb * (XGLightingAt(normal.xyz, worldPosition, XGOcclusionAt(pixel)) * albedo.a);
    }
    return float4(XGApplyEnvironment(result, worldPosition), color.a);
}
