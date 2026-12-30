// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The grade of the output transform (features/ColorGrading.h): white balance in linear colour, then the ASC CDL on ACEScct values.
#ifndef XG_GRADING_COMMON_HLSLI
#define XG_GRADING_COMMON_HLSLI

static const float3x3 XGAp1ToRec709 = {
    1.7050509927f, -0.6217921207f, -0.0832588720f,
    -0.1302564175f, 1.1408047366f, -0.0105483191f,
    -0.0240033568f, -0.1289689761f, 1.1529723329f };

float3 XGToAcesCct(float3 c)
{
    return select(c <= 0.0078125f, c * 10.5402377416545f + 0.0729055341958355f, (log2(max(c, 0.0078125f)) + 9.72f) / 17.52f);
}

float3 XGFromAcesCct(float3 c)
{
    return select(c <= 0.155251141552511f, (c - 0.0729055341958355f) / 10.5402377416545f, exp2(min(c, 1.4679964f) * 17.52f - 9.72f));
}

// Linear Rec.709 in and out. rows.xyz: to AP1 with the white balance, rows.w: slope. The CDL doesn't clamp, so highlights stay;
// values below 0 keep their value where it takes the power.
float3 XGGrade(float3 color, float4 rows[3], float3 offset, float3 power, float saturation)
{
    float3 graded = float3(dot(rows[0].xyz, color), dot(rows[1].xyz, color), dot(rows[2].xyz, color));
    graded = XGToAcesCct(graded) * float3(rows[0].w, rows[1].w, rows[2].w) + offset;
    graded = select(graded > 0.0f, pow(max(graded, 1e-8f), power), graded);
    graded = lerp(dot(graded, float3(0.2126f, 0.7152f, 0.0722f)).xxx, graded, saturation);
    return max(mul(XGAp1ToRec709, XGFromAcesCct(graded)), 0.0f);
}

#endif
