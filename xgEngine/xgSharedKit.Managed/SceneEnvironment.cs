// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields and EnvironmentFlags are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct EnvironmentData
    {
        public const int MaxShadowCascades = 4;
        // The least a cascade takes of the Shadow Distance, as a share.
        public const float MinCascadeStep = 0.02f;
        // Spreads for CascadeSplits.
        public const float EvenCascades = 0.0f;
        public const float BalancedCascades = 0.5f;
        public const float NearCascades = 0.9f;

        // The ends of all cascades but the last as shares of the Shadow Distance: evenly spread for 0, growing by a constant
        // factor (small ones close to the camera) for 1. The ones after them are 1.
        public static Vector3 CascadeSplits(int count, float spread = BalancedCascades)
        {
            const float start = 0.002f;
            count = Math.Clamp(count, 1, MaxShadowCascades);
            Span<float> splits = [1.0f, 1.0f, 1.0f];
            for (int i = 0; i < count - 1; i++)
            {
                float share = (i + 1) / (float)count;
                splits[i] = share + (start * MathF.Pow(1.0f / start, share) - share) * Math.Clamp(spread, 0.0f, 1.0f);
            }
            return CascadeSplits(count, new Vector3(splits[0], splits[1], splits[2]));
        }

        // The splits as the renderer uses them: rising, MinCascadeStep apart, the balanced ones when the first is 0.
        public static Vector3 CascadeSplits(int count, Vector3 stored)
        {
            count = Math.Clamp(count, 1, MaxShadowCascades);
            if (!(stored.x > 0.0f))
                return CascadeSplits(count);
            Span<float> splits = [stored.x, stored.y, stored.z];
            float previous = 0.0f;
            for (int i = 0; i < splits.Length; i++)
            {
                float most = 1.0f - MinCascadeStep * (count - 1 - i);
                splits[i] = previous = i < count - 1 ? MathF.Min(MathF.Max(float.IsNaN(splits[i]) ? 0.0f : splits[i], previous + MinCascadeStep), most) : 1.0f;
            }
            return new Vector3(splits[0], splits[1], splits[2]);
        }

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
            ShadowCascades = 4,
            ShadowCascadeSplits = CascadeSplits(4),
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

        // How many shadow maps the sun has around the camera, 1 to 4: more are sharper up close. Another number goes back to
        // the balanced ShadowCascadeSplits.
        public int ShadowCascades
        {
            get => Data1.ShadowCascades == 0 ? (int)EnvironmentData.Default.ShadowCascades : (int)Data1.ShadowCascades;
            set
            {
                int count = Math.Clamp(value, 1, EnvironmentData.MaxShadowCascades);
                if (count == ShadowCascades && Data1.ShadowCascades != 0)
                    return;
                Data1.ShadowCascades = (uint)count;
                Data1.ShadowCascadeSplits = EnvironmentData.CascadeSplits(count);
            }
        }

        // Where all cascades but the last end, as rising shares of ShadowDistance (EnvironmentData.CascadeSplits makes some).
        public Vector3 ShadowCascadeSplits
        {
            get => EnvironmentData.CascadeSplits(ShadowCascades, Data1.ShadowCascadeSplits);
            set => Data1.ShadowCascadeSplits = EnvironmentData.CascadeSplits(ShadowCascades, value);
        }

        public float ShadowStrength
        {
            get => Data1.ShadowStrength;
            set => Data1.ShadowStrength = Math.Clamp(value, 0.0f, 1.0f);
        }
    }
}
