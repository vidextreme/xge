using xg;
using xg.math;

namespace SampleGame
{
    // A render feature with settings. A [RenderFeature] class derives from RenderFeature<TSettings>; the public fields
    // of TSettings (float, int, bool, Vector2-4, Color) are its settings, [Setting] gives each a range and a display
    // name, and the struct's constructor gives the defaults. Setup reads Settings each frame and adds a fullscreen
    // pass that reads the view colour into a new texture, then copies it back. The types register when the scripts
    // load; PostEffects.cs adds the instances. Shader: Shaders/pass.coloradjust.hlsl.
    public struct ColorAdjustSettings
    {
        [Setting(Min = -10.0f, Max = 10.0f, DisplayName = "Post Exposure", InMood = true)]
        public float Exposure;

        [Setting(Min = -1.0f, Max = 1.0f, InMood = true)]
        public float Contrast;

        [Setting(Min = -1.0f, Max = 1.0f, InMood = true)]
        public float Saturation;

        [Setting(InMood = true)]
        public Color ColorFilter;

        public ColorAdjustSettings()
        {
            ColorFilter = new Color(1.0f, 1.0f, 1.0f, 1.0f);
        }

        public readonly bool IsIdentity =>
            Exposure == 0.0f && Contrast == 0.0f && Saturation == 0.0f && ColorFilter.r == 1.0f && ColorFilter.g == 1.0f && ColorFilter.b == 1.0f;
    }

    [RenderFeature("sample.ColorAdjust", DisplayName = "Color Adjustments", Default = RenderGap.AfterPost, Allowed = RenderGaps.BeforePost | RenderGaps.AfterPost,
        Icon = "Lighting", IconColor = "#E8B04A")]
    public sealed class ColorAdjust : RenderFeature<ColorAdjustSettings>
    {
        public static readonly PassShader Shader = new("3256c93d1946465cb518cd21d4b94652");

        [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
        public RenderSlot Target { get; private set; }

        protected override void Setup(RenderFeatureBuilder builder)
        {
            ColorAdjustSettings settings = Settings;
            ulong shader = Shader.Handle;
            if (shader == 0 || settings.IsIdentity)
                return;
            Vector4 parameters = new(settings.Exposure, settings.Contrast, settings.Saturation, 0.0f);
            Vector4 filter = new(settings.ColorFilter.r, settings.ColorFilter.g, settings.ColorFilter.b, 1.0f);
            builder.Set(Target, FullscreenPass.Add(builder, builder.Get(Target), "Color Adjust", shader, parameters, filter));
        }
    }
}
