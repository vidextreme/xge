// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The surface shader contract for project shaders (.hlsl assets compiled to .xdb). The dialect is HLSL 2021
// (every compile passes -HV 2021). Include it, then write one pure function:
//
//   XGSurface EvaluateSurface(XGSurfaceInput input)
//   {
//       XGSurface surface = XGDefaultSurface(input);
//       surface.Albedo = Texture0.Sample(Sampler0, input.UV).rgb * input.Color.rgb;
//       return surface;
//   }
//
// The engine generates the entry points around it (surface.entry.hlsli): the forward pass (lighting, shadows, fog and
// exposure) and the shadow caster. Older shaders that write VSMain/PSMain themselves (VSMain returning
// XGSurfaceVS(input)) still compile; they light themselves and get no fog, exposure or ambient occlusion.
//
// Passes: //@tags lists the passes a shader takes part in (default "Forward DepthOnly ShadowCaster"; also DepthNormal,
// Outline, Picking). A shader that cuts pixels out (discard, clip) is taken out of DepthOnly by the shader build. In the
// forward pipeline, surfaces outside DepthOnly get no ambient occlusion and cause none.
//
// Bindings:
//   b0 (push constants)  draw constants: view-projection, then the world transform, directly or through the instance
//                        list (draw.common.hlsli, xg::shaders::DrawConstants)
//   b1 (set 1)           XGMaterial: float4 Params[4], filled from the material by the //@param annotations, and the
//                        bindless indices of the material textures
//   b2 (set 1 binding 1) XGPass: the view's lights and camera (xg::shaders::PassConstants)
//   t0.. space1 (set 0)  the global texture array; Texture0..3 are the material textures, by the //@texture
//                        annotations (white when a material leaves one empty)
//   s0..s1 space1        linear clamp and linear wrap; Sampler0 is linear wrap
//   t0.. space3 (set 0 binding 3) the global raw buffer array (instances and instance lists)
// Shaders use the names Texture0..3 and Sampler0 only, so one source compiles for DXIL and SPIR-V.
//
// Lighting: XGLightingAt(normal, worldPosition) is the diffuse light of the scene's lights (directional, point, spot,
// ambient, with the shadows of those that cast) as a linear colour; XGLighting(normal) is its brightness from the ambient and
// directional lights only. A view without scene lights or an environment (material previews) uses the fixed editor
// light in both.
//
// Annotations (one per line, in declaration order; at most 4 params and 4 textures):
//   //@group Surface                  following params and textures go in this group (default "General")
//   //@param Roughness float 0.5      float, float2, float3, float4 or color; the default fills the slot's xyzw
//   //@param Tiling float2 2,2 notchtags=u,v range=0,16
//                                     editor-only options: notchtags= (one notch tag per component, quoted when it has
//                                     spaces; "near=#c8a040, far=#a060c8" sets colours) and range=<min>,<max> (clamps and
//                                     draws a range line); colour params default to notchtags=r,g,b,a range=0,1
//   //@texture Albedo color           color, normal or luminance
// Write spaces in names as underscores (Tint_color); the editor shows them as spaces.

#ifndef XGE_SURFACE_COMMON_HLSLI
#define XGE_SURFACE_COMMON_HLSLI

#include "draw.common.hlsli"

[[vk::binding(0, 1)]] cbuffer XGMaterial : register(b1)
{
    float4 Params[4];
    uint4 XGTextureIndices;
};

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

#include "lighting.common.hlsli"

#define Texture0 XGTextures[XGTextureIndices.x]
#define Texture1 XGTextures[XGTextureIndices.y]
#define Texture2 XGTextures[XGTextureIndices.z]
#define Texture3 XGTextures[XGTextureIndices.w]
#define Sampler0 XGSamplers[1]

struct VSInput
{
    [[vk::location(0)]] float3 pos     : POSITION;
    [[vk::location(1)]] float3 normal  : NORMAL;
    [[vk::location(2)]] float4 tangent : TANGENT;
    [[vk::location(3)]] float2 uv      : TEXCOORD0;
    [[vk::location(4)]] float4 col     : COLOR0;
    uint instance : SV_InstanceID;
};

struct PSInput
{
    float4 pos : SV_POSITION;
    [[vk::location(0)]] float3 normal : NORMAL;
    [[vk::location(1)]] float2 uv     : TEXCOORD0;
    [[vk::location(2)]] float4 col    : COLOR0;
    [[vk::location(3)]] float3 worldPos : TEXCOORD1;
};

// What EvaluateSurface gets: the interpolated vertex data in world space and the pixel's position.
struct XGSurfaceInput
{
    float3 Normal;
    float2 UV;
    float4 Color;
    float3 WorldPosition;
    float4 Position;
};

// What EvaluateSurface returns. Albedo and Emissive are linear; Diffuse scales the diffuse light (1 = all of it); Unlit
// writes Albedo as it is. Roughness and Metallic are for the engine's later lighting.
struct XGSurface
{
    float3 Albedo;
    float Opacity;
    float3 Normal;
    float Diffuse;
    float3 Emissive;
    float Roughness;
    float Metallic;
    bool Unlit;
};

XGSurface XGDefaultSurface(XGSurfaceInput input)
{
    XGSurface surface;
    surface.Albedo = float3(1.0f, 1.0f, 1.0f);
    surface.Opacity = 1.0f;
    surface.Normal = input.Normal;
    surface.Diffuse = 1.0f;
    surface.Emissive = float3(0.0f, 0.0f, 0.0f);
    surface.Roughness = 0.5f;
    surface.Metallic = 0.0f;
    surface.Unlit = false;
    return surface;
}

float3 XGToLinear(float3 c)
{
    return select(c <= 0.04045f, c / 12.92f, pow((c + 0.055f) / 1.055f, 2.4f));
}

PSInput XGSurfaceVS(VSInput input)
{
    PSInput output;
    XGDrawTransform transform = XGLoadTransform(input.instance);
    output.worldPos = XGTransformPoint(transform, input.pos);
    output.pos = XGClipPosition(output.worldPos);
    output.normal = XGTransformVector(transform, input.normal);
    output.uv = input.uv;
    output.col = float4(XGToLinear(input.col.rgb), input.col.a);
    return output;
}

XGSurfaceInput XGMakeSurfaceInput(PSInput input)
{
    XGSurfaceInput surface;
    surface.Normal = input.normal;
    surface.UV = input.uv;
    surface.Color = input.col;
    surface.WorldPosition = input.worldPos;
    surface.Position = input.pos;
    return surface;
}

// The shadow caster's vertex stage: only the position, for flat views and curved light shadow tiles.
XGShadowPosition XGShadowVS(VSInput input)
{
    return XGShadowClipPosition(XGTransformPoint(XGLoadTransform(input.instance), input.pos));
}

#endif
