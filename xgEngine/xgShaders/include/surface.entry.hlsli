// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The entry points the engine generates around a surface shader's EvaluateSurface (see surface.common.hlsli). The
// shader build compiles a small wrapper that includes the asset, then this file, with these entry points:
//   XGForwardVS / XGForwardPS   the forward pass: EvaluateSurface lit by the scene, its ambient light darkened by
//                               the view's ambient occlusion, then fog and exposure (or the
//                               debug view mode's colour, XGDebug.x)
//   XGGBufferPS                 the deferred G-buffer: EvaluateSurface written for View.DeferredLighting
//   XGShadowVS                  the shadow caster (position only), defined in surface.common.hlsli
// SPIR-V renames them to VSMain/PSMain, so every pipeline uses the same entry names.

#ifndef XGE_SURFACE_ENTRY_HLSLI
#define XGE_SURFACE_ENTRY_HLSLI

PSInput XGForwardVS(VSInput input)
{
    return XGSurfaceVS(input);
}

float4 XGForwardPS(PSInput input) : SV_Target
{
    XGSurface surface = EvaluateSurface(XGMakeSurfaceInput(input));
    float2 occlusion = XGOcclusionAt(int2(input.pos.xy));
    if (XGDebugReplaces())
        return float4(XGDebugColor(XGDebug.x, surface.Albedo, surface.Normal, surface.Roughness,
            surface.Unlit ? float3(1.0f, 1.0f, 1.0f) : XGLightingAt(surface.Normal, input.worldPos, occlusion) * surface.Diffuse,
            surface.Unlit ? 1.0f : occlusion.x), surface.Opacity);
    float3 color = surface.Unlit ? surface.Albedo : surface.Albedo * (XGLightingAt(surface.Normal, input.worldPos, occlusion) * surface.Diffuse);
    color += surface.Emissive;
    return float4(XGApplyEnvironment(color, input.worldPos), surface.Opacity);
}

// The G-buffer of the deferred base pipeline (xg.Deferred), in its MRT order: the colour lighting adds to (emissive,
// plus the albedo of unlit surfaces; alpha = opacity), the albedo (alpha = how much diffuse light it takes), the unit
// normal (alpha 1 lit, 0.5 unlit; 0 where nothing was drawn) and the material (roughness, metallic).
struct XGGBufferOutput
{
    float4 Color : SV_Target0;
    float4 Albedo : SV_Target1;
    float4 Normal : SV_Target2;
    float4 Material : SV_Target3;
};

XGGBufferOutput XGGBufferPS(PSInput input)
{
    XGSurface surface = EvaluateSurface(XGMakeSurfaceInput(input));
    XGGBufferOutput output;
    output.Color = float4(surface.Unlit ? surface.Albedo + surface.Emissive : surface.Emissive, surface.Opacity);
    output.Albedo = float4(saturate(surface.Albedo), saturate(surface.Diffuse));
    output.Normal = float4(normalize(surface.Normal), surface.Unlit ? 0.5f : 1.0f);
    output.Material = float4(saturate(surface.Roughness), saturate(surface.Metallic), 0.0f, 1.0f);
    return output;
}

#endif
