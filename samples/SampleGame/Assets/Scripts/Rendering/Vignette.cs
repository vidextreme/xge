using xg;
using xg.math;

namespace SampleGame
{
    // A second render feature with settings: Vector2 and Color fields, and an Intensity that the renderer clamps to
    // 0..1 whoever sets it. An Intensity of 0 adds no pass. Shader: Shaders/pass.vignette.hlsl.
    public struct VignetteSettings
    {
        [Setting(Min = 0.0f, Max = 1.0f, InMood = true)]
        public float Intensity;

        [Setting(Min = 0.01f, Max = 1.0f, InMood = true)]
        public float Smoothness;

        [Setting(Min = 0.0f, Max = 1.0f, InMood = true)]
        public Vector2 Center;

        [Setting(InMood = true)]
        public Color Color;

        public VignetteSettings()
        {
            Smoothness = 0.2f;
            Center = new Vector2(0.5f, 0.5f);
            Color = new Color(0.0f, 0.0f, 0.0f, 1.0f);
        }
    }

    [RenderFeature("sample.Vignette", DisplayName = "Vignette", Default = RenderGap.AfterPost, Allowed = RenderGaps.BeforePost | RenderGaps.AfterPost,
        Icon = "Camera", IconColor = "#9A8CE6")]
    public sealed class Vignette : RenderFeature<VignetteSettings>
    {
        public static readonly PassShader Shader = new("365b79c5648a4b6289b4040545c15ab3");

        [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
        public RenderSlot Target { get; private set; }

        protected override void Setup(RenderFeatureBuilder builder)
        {
            VignetteSettings settings = Settings;
            ulong shader = Shader.Handle;
            if (shader == 0 || settings.Intensity <= 0.0f)
                return;
            Vector4 parameters = new(settings.Intensity, settings.Smoothness, settings.Center.x, settings.Center.y);
            Vector4 color = new(settings.Color.r, settings.Color.g, settings.Color.b, 1.0f);
            builder.Set(Target, FullscreenPass.Add(builder, builder.Get(Target), "Vignette", shader, parameters, color));
        }
    }
}
