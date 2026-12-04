using xg;
using xg.math;

namespace SampleGame
{
    // The fullscreen pass both post effects share: draws a pass shader that reads the source texture (input 0) with two
    // float4 parameters (XGParams[0] and [1]) into a new texture, then copies the result back into the source, and
    // returns the new version of the source for the feature's slot.
    public static class FullscreenPass
    {
        private readonly struct Constants(uint input, Vector4 params0, Vector4 params1)
        {
            public readonly uint Input0 = input, Input1 = 0, Input2 = 0, Input3 = 0;
            public readonly Vector4 Params0 = params0, Params1 = params1;
        }

        public static RenderTexture Add(RenderFeatureBuilder builder, RenderTexture source, string name, ulong shader, Vector4 params0, Vector4 params1)
        {
            RenderTexture result = builder.CreateTexture(name);
            RenderPassBuilder pass = builder.AddPass(name);
            pass.Read(source);
            result = pass.WriteColor(result, RenderLoad.DontCare);
            pass.SetExecute(commands =>
            {
                commands.BindShader(shader);
                commands.PushConstants(new Constants(commands.TextureIndex(source), params0, params1));
                commands.DrawFullscreen();
            });
            return builder.Copy(name + " Copy", result, source);
        }
    }
}
