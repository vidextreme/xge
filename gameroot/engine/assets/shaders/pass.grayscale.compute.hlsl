// The built-in compute grayscale pass of render features (the compute twin of pass.grayscale.hlsl): input 0 mixed
// towards its luminance by XGParams[0].x (0..1), written to output 1.

//@pass compute

#include "compute.common.hlsli"

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint2 size = XGOutputSize(1);
    if (any(id.xy >= size))
        return;
    float4 color = XGLoadInput(0, int2(id.xy));
    float luminance = dot(color.rgb, float3(0.2126f, 0.7152f, 0.0722f));
    XGStoreOutput(1, int2(id.xy), float4(lerp(color.rgb, luminance.xxx, saturate(XGParams[0].x)), color.a));
}
