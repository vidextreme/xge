// The editor's selection outline (editor.SelectionOutline): input 0 is the view colour, input 1 the selection mask (a
// float texture, non-zero where selected objects drew). Pixels outside the mask within XGParams[1].x pixels of it take
// the colour XGParams[0] (linear rgb, a = opacity); pixels inside it take it at XGParams[1].y of that opacity.

//@pass fullscreen

#include "pass.common.hlsli"

float XGMaskAt(int2 pixel, int2 size)
{
    float4 mask = XGLoadInput(1, clamp(pixel, int2(0, 0), size - 1));
    return max(max(mask.r, mask.g), max(mask.b, mask.a)) > 0.0f ? 1.0f : 0.0f;
}

float4 PSMain(XGFullscreenOutput input) : SV_Target
{
    int2 pixel = int2(input.pos.xy);
    uint width, height;
    XGTextures[NonUniformResourceIndex(XGInputIndex(1))].GetDimensions(width, height);
    int2 size = int2(width, height);
    float4 color = XGLoadInput(0, pixel);
    float inside = XGMaskAt(pixel, size);
    int radius = clamp((int)XGParams[1].x, 1, 4);
    float edge = 0.0f;
    if (inside == 0.0f)
    {
        for (int y = -radius; y <= radius; ++y)
            for (int x = -radius; x <= radius; ++x)
                if (x * x + y * y <= radius * radius + radius)
                    edge = max(edge, XGMaskAt(pixel + int2(x, y), size));
    }
    float amount = inside > 0.0f ? saturate(XGParams[1].y) : edge;
    return float4(lerp(color.rgb, XGParams[0].rgb, amount * saturate(XGParams[0].a)), color.a);
}
