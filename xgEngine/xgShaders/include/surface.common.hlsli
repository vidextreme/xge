// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The surface shader contract for project shaders (.hlsl assets compiled to .xds). The dialect is HLSL 2021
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
// XGSurfaceVS(input)) still compile; they light themselves and get no fog or exposure.
//
// Passes: //@tags lists the passes a shader takes part in (default "Forward DepthOnly ShadowCaster"; also DepthNormal,
// Outline, Picking).
//
// Bindings:
//   b0 (push constants)  engine constants: world-view-projection, world rows (w = translation), mode
//                        (xg::shaders::SceneLitConstants)
//   b1 (set 1)           XGMaterial: float4 Params[4], filled from the material by the //@param annotations, and the
//                        bindless indices of the material textures
//   b2 (set 1 binding 1) XGPass: the view's lights and camera (xg::shaders::PassConstants)
//   t0.. space1 (set 0)  the global texture array; Texture0..3 are the material textures, by the //@texture
//                        annotations (white when a material leaves one empty)
//   s0..s1 space1        linear clamp and linear wrap; Sampler0 is linear wrap
// Shaders use the names Texture0..3 and Sampler0 only, so one source compiles for DXIL and SPIR-V.
//
// Lighting: XGLightingAt(normal, worldPosition) is the diffuse light of the scene's lights (directional, point, spot,
// ambient, with the sun's shadow) as a linear colour; XGLighting(normal) is its brightness from the ambient and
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

struct XGSurfaceConstants
{
    row_major float4x4 WorldViewProjection;
    float4 WorldRows[3];
    uint Mode;
    uint3 Padding;
};

[[vk::push_constant]] ConstantBuffer<XGSurfaceConstants> XGEngine : register(b0);

[[vk::binding(0, 1)]] cbuffer XGMaterial : register(b1)
{
    float4 Params[4];
    uint4 XGTextureIndices;
};

[[vk::binding(0, 0)]] Texture2D XGTextures[] : register(t0, space1);
[[vk::binding(1, 0)]] SamplerState XGSamplers[2] : register(s0, space1);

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
};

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
    output.pos = mul(float4(input.pos, 1.0f), XGEngine.WorldViewProjection);
    output.normal = input.normal.x * XGEngine.WorldRows[0].xyz + input.normal.y * XGEngine.WorldRows[1].xyz + input.normal.z * XGEngine.WorldRows[2].xyz;
    output.uv = input.uv;
    output.col = float4(XGToLinear(input.col.rgb), input.col.a);
    output.worldPos = input.pos.x * XGEngine.WorldRows[0].xyz + input.pos.y * XGEngine.WorldRows[1].xyz + input.pos.z * XGEngine.WorldRows[2].xyz
        + float3(XGEngine.WorldRows[0].w, XGEngine.WorldRows[1].w, XGEngine.WorldRows[2].w);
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

// The shadow caster's vertex stage: only the position.
float4 XGShadowVS(VSInput input) : SV_POSITION
{
    return mul(float4(input.pos, 1.0f), XGEngine.WorldViewProjection);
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
