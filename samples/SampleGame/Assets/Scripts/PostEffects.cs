using xg;

namespace SampleGame
{
    // Adds the sample's post effects to the Scene and Game panels when the scripts load: a light colour adjustment and
    // a soft vignette. Instances of a project's feature types go away with the scripts, so a hot reload adds them again
    // ([GameReload]). Settings can change at any time through feature.Settings, or by name from any module with
    // RenderFeatures.SetSetting(handle, "Intensity", 0.5f).
    public static class PostEffects
    {
        public static ColorAdjust? Adjust { get; private set; }
        public static Vignette? Vignetting { get; private set; }

        [GameInit]
        [GameReload]
        public static void Init()
        {
            ColorAdjust.Shader.Load();
            Vignette.Shader.Load();
            RenderFeatureOptions options = new() { Views = RenderViewKinds.Scene | RenderViewKinds.Game };
            Adjust = new ColorAdjust { Settings = new ColorAdjustSettings { Contrast = 0.1f, Saturation = 0.1f } };
            Vignetting = new Vignette { Settings = new VignetteSettings { Intensity = 0.35f } };
            if (!RenderFeatures.Add(Adjust, options))
                Adjust = null;
            if (!RenderFeatures.Add(Vignetting, options))
                Vignetting = null;
        }

        [GameShutdown]
        [GameUnload]
        public static void Shutdown()
        {
            if (Adjust is not null)
                RenderFeatures.Remove(Adjust);
            if (Vignetting is not null)
                RenderFeatures.Remove(Vignetting);
            Adjust = null;
            Vignetting = null;
            ColorAdjust.Shader.Release();
            Vignette.Shader.Release();
        }
    }
}
