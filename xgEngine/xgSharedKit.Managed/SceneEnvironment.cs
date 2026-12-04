// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields and EnvironmentFlags are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct EnvironmentData
    {
        public static EnvironmentData Default => new()
        {
            Flags = EnvironmentFlags.SunShadows,
            Exposure = 1.0f,
            Ambient = new Color(0.55f, 0.62f, 0.75f, 1.0f),
            AmbientIntensity = 0.25f,
            FogStart = 10.0f,
            FogDensity = 0.02f,
            ShadowDistance = 50.0f,
            FogColor = new Color(0.62f, 0.7f, 0.8f, 1.0f),
            SkyColor = new Color(0.45f, 0.6f, 0.8f, 1.0f),
            ShadowBias = 0.0005f,
            ShadowNormalBias = 0.02f,
            ShadowStrength = 1.0f,
            ShadowResolution = 2048,
            Tonemap = TonemapCurve.Neutral,
        };
    }

    // The scene's environment: ambient light, sky colour (cameras that clear to the skybox), fog, exposure and the sun's
    // shadow. One per scene; with several, the first one added counts.
    [ComponentIcon("Light", Color = "#7FB8E6")]
    public sealed partial class SceneEnvironment : ComponentDataSet<EnvironmentData>
    {
        protected override void OnAttached()
        {
            ref EnvironmentData data = ref Data1;
            if (data.Exposure == 0.0f && data.ShadowDistance == 0.0f && data.SkyColor.a == 0.0f)
                data = EnvironmentData.Default;
        }

        // The directional light that casts the sun shadow (null: the first one with CastShadows).
        public Light? Sun
        {
            set => Data1.Sun = value != null ? (ulong)value.ActorID : 0;
        }

        public bool Fog
        {
            get => (Data1.Flags & EnvironmentFlags.Fog) != 0;
            set => Data1.Flags = value ? Data1.Flags | EnvironmentFlags.Fog : Data1.Flags & ~EnvironmentFlags.Fog;
        }

        public bool SunShadows
        {
            get => (Data1.Flags & EnvironmentFlags.SunShadows) != 0;
            set => Data1.Flags = value ? Data1.Flags | EnvironmentFlags.SunShadows : Data1.Flags & ~EnvironmentFlags.SunShadows;
        }

        // Multiplies the view's HDR colour before the tonemap curve.
        public float Exposure
        {
            get => Data1.Exposure;
            set => Data1.Exposure = MathF.Max(value, 0.0f);
        }

        // The output transform's curve from HDR to the display.
        public TonemapCurve Tonemap
        {
            get => Data1.Tonemap;
            set => Data1.Tonemap = value;
        }

        public Color Ambient
        {
            get => Data1.Ambient;
            set => Data1.Ambient = value;
        }

        public float AmbientIntensity
        {
            get => Data1.AmbientIntensity;
            set => Data1.AmbientIntensity = MathF.Max(value, 0.0f);
        }

        public Color SkyColor
        {
            get => Data1.SkyColor;
            set => Data1.SkyColor = value;
        }

        public Color FogColor
        {
            get => Data1.FogColor;
            set => Data1.FogColor = value;
        }

        public float FogStart
        {
            get => Data1.FogStart;
            set => Data1.FogStart = MathF.Max(value, 0.0f);
        }

        public float FogDensity
        {
            get => Data1.FogDensity;
            set => Data1.FogDensity = MathF.Max(value, 0.0f);
        }

        public float ShadowDistance
        {
            get => Data1.ShadowDistance;
            set => Data1.ShadowDistance = MathF.Max(value, 0.0f);
        }

        public float ShadowStrength
        {
            get => Data1.ShadowStrength;
            set => Data1.ShadowStrength = Math.Clamp(value, 0.0f, 1.0f);
        }
    }
}
