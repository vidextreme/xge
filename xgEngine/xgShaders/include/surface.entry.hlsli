// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The entry points the engine generates around a surface shader's EvaluateSurface (see surface.common.hlsli). The
// shader build compiles a small wrapper that includes the asset, then this file, with these entry points:
//   XGForwardVS / XGForwardPS   the forward pass: EvaluateSurface lit by the scene, then fog and exposure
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
    float3 color = surface.Unlit ? surface.Albedo : surface.Albedo * (XGLightingAt(surface.Normal, input.worldPos) * surface.Diffuse);
    color += surface.Emissive;
    return float4(XGApplyEnvironment(color, input.worldPos), surface.Opacity);
}

#endif
