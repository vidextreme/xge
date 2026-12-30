using xg;
using xg.math;

namespace SampleGame
{
    // A glow around bright parts of the image, written with the engine's built-in filters. It runs before the output
    // transform, on the HDR view colour, so "bright" means above Threshold in scene light, not clipped white:
    //  1. a prefilter pass of its own (Shaders/pass.bloom.hlsl) keeps what's above Threshold at half size,
    //  2. builder.Downsample halves it again Iterations - 1 times (a mip chain, 13-tap filter),
    //  3. builder.Blur widens the smallest level when Softness is above 0,
    //  4. builder.Upsample walks back up, adding each level onto the next larger one (times Scatter),
    //  5. a last Upsample adds the glow onto the view colour (times Intensity), which is copied back.
    // PostEffects.cs adds the instance. Its settings blend through volumes like any feature's: the Noir profile makes
    // it stronger.
    public struct BloomSettings
    {
        [Setting(Min = 0.0f, Max = 10.0f, InMood = true)]
        public float Threshold;

        [Setting(Min = 0.0f, Max = 1.0f, DisplayName = "Soft Knee", InMood = true)]
        public float Knee;

        [Setting(Min = 0.0f, Max = 10.0f, InMood = true)]
        public float Intensity;

        [Setting(Min = 0.0f, Max = 1.0f, InMood = true)]
        public float Scatter;

        [Setting(Min = 1.0f, Max = 1000.0f, DisplayName = "Max Brightness", InMood = true)]
        public float Clamp;

        [Setting(Min = 1, Max = 8)]
        public int Iterations;

        [Setting(Min = 0.0f, Max = 16.0f, InMood = true)]
        public float Softness;

        [Setting(InMood = true)]
        public Color Tint;

        public BloomSettings()
        {
            Threshold = 1.0f;
            Knee = 0.5f;
            Intensity = 0.5f;
            Scatter = 0.7f;
            Clamp = 50.0f;
            Iterations = 6;
            Tint = new Color(1.0f, 1.0f, 1.0f, 1.0f);
        }
    }

    [RenderFeature("sample.Bloom", DisplayName = "Bloom", Default = RenderGap.BeforePost, Allowed = RenderGaps.AfterOpaque | RenderGaps.BeforePost,
        Views = RenderViewKinds.Scene | RenderViewKinds.Game, Icon = "Lighting", IconColor = "#F2D16B")]
    public sealed class Bloom : RenderFeature<BloomSettings>
    {
        public static readonly PassShader Shader = new("056df583df524198810ff5e1522e81ee");

        private const int MaxLevels = 8;
        private static readonly string[] _downNames = ["Bloom Down 1", "Bloom Down 2", "Bloom Down 3", "Bloom Down 4", "Bloom Down 5", "Bloom Down 6", "Bloom Down 7"];
        private static readonly string[] _upNames = ["Bloom Up 0", "Bloom Up 1", "Bloom Up 2", "Bloom Up 3", "Bloom Up 4", "Bloom Up 5", "Bloom Up 6"];

        private readonly struct Constants(uint input, uint exposure, Vector4 params0, Vector4 params1)
        {
            public readonly uint Input0 = input, Input1 = exposure, Input2 = 0, Input3 = 0;
            public readonly Vector4 Params0 = params0, Params1 = params1;
        }

        [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.HDR)]
        public RenderSlot Target { get; private set; }

        // How far Eye Adaptation has moved the exposure, so what glows is what looks bright. Without it nothing is bound.
        [Slot(RenderSlotAccess.Read, Default = "xg.View.Exposure", Optional = true)]
        public RenderSlot Exposure { get; private set; }

        protected override void Setup(RenderFeatureBuilder builder)
        {
            BloomSettings settings = Settings;
            ulong shader = Shader.Handle;
            if (shader == 0 || settings.Intensity <= 0.0f)
                return;
            RenderTexture color = builder.Get(Target);
            RenderViewInfo view = builder.View;
            Span<RenderTexture> levels = stackalloc RenderTexture[MaxLevels];
            levels[0] = Prefilter(builder, color, builder.Get(Exposure), shader, settings);
            if (!levels[0].IsValid)
                return;
            int count = 1;
            uint width = (view.Width + 1) / 2, height = (view.Height + 1) / 2;
            int wanted = Math.Clamp(settings.Iterations, 1, MaxLevels);
            while (count < wanted && Math.Min(width, height) >= 8)
            {
                levels[count] = builder.Downsample(_downNames[count - 1], levels[count - 1]);
                if (!levels[count].IsValid)
                    return;
                width = (width + 1) / 2;
                height = (height + 1) / 2;
                count++;
            }
            if (settings.Softness > 0.0f)
                levels[count - 1] = builder.Blur("Bloom Blur", levels[count - 1], settings.Softness);
            for (int i = count - 2; i >= 0; i--)
                levels[i] = builder.Upsample(_upNames[i], levels[i + 1], levels[i], settings.Scatter);
            RenderTexture glow = builder.Upsample("Bloom Composite", levels[0], color, settings.Intensity);
            if (glow.IsValid)
                builder.Set(Target, builder.Copy("Bloom Copy", glow, color));
        }

        private static RenderTexture Prefilter(RenderFeatureBuilder builder, RenderTexture color, RenderTexture exposure, ulong shader, in BloomSettings settings)
        {
            RenderTexture result = builder.CreateTexture("Bloom Prefilter", 0.5f);
            RenderPassBuilder pass = builder.AddPass("Bloom Prefilter");
            pass.Read(color);
            if (exposure.IsValid)
                pass.Read(exposure);
            result = pass.WriteColor(result, RenderLoad.DontCare);
            Vector4 parameters = new(settings.Threshold, settings.Knee, settings.Clamp, exposure.IsValid ? 1.0f : 0.0f);
            Vector4 tint = new(settings.Tint.r, settings.Tint.g, settings.Tint.b, 1.0f);
            pass.SetExecute(commands =>
            {
                commands.BindShader(shader);
                commands.PushConstants(new Constants(commands.TextureIndex(color), exposure.IsValid ? commands.TextureIndex(exposure) : 0, parameters, tint));
                commands.DrawFullscreen();
            });
            return result;
        }
    }
}
