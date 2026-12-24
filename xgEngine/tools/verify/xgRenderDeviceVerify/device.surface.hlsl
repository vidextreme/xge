// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// The surface shader of xgRenderDeviceVerify's pictures, with the engine's entry points around it.
#include "surface.common.hlsli"

XGSurface EvaluateSurface(XGSurfaceInput input)
{
    XGSurface surface = XGDefaultSurface(input);
    surface.Albedo = Params[0].rgb * input.Color.rgb;
    return surface;
}

#include "surface.entry.hlsli"
