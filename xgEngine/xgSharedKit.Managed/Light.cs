// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields, LightType and LightFlags are generated from xgLights.h (Generated/xgLights.generated.cs).
    public partial struct LightData
    {
        public static LightData Default => new()
        {
            Type = LightType.Point,
            Intensity = 1.0f,
            Range = 10.0f,
            Color = new Color(1.0f, 1.0f, 1.0f, 1.0f),
            SpotAngle = 45.0f,
            InnerSpotAngle = 30.0f,
        };
    }

    // A light placed by its actor's transform: directional (a sun), point, spot or ambient. Every view that draws the scene
    // is lit by the scene's lights; without any, surfaces keep the fixed editor light.
    [ComponentIcon("Light", Color = "#F2C94C")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class Light : ComponentDataSet<LightData>
    {
        protected override void OnAttached()
        {
            ref LightData data = ref Data1;
            if (data.Intensity == 0.0f && data.Range == 0.0f && data.Color.a == 0.0f)
                data = LightData.Default;
        }

        public LightType Type
        {
            get => Data1.Type;
            set => Data1.Type = value;
        }

        // Directional lights cast the sun shadow (see SceneEnvironment), point and spot lights their own.
        public bool CastShadows
        {
            get => (Data1.Flags & LightFlags.CastShadows) != 0;
            set => Data1.Flags = value ? Data1.Flags | LightFlags.CastShadows : Data1.Flags & ~LightFlags.CastShadows;
        }

        public bool Enabled
        {
            get => (Data1.Flags & LightFlags.Disabled) == 0;
            set => Data1.Flags = value ? Data1.Flags & ~LightFlags.Disabled : Data1.Flags | LightFlags.Disabled;
        }

        public float Intensity
        {
            get => Data1.Intensity;
            set => Data1.Intensity = MathF.Max(value, 0.0f);
        }

        public float Range
        {
            get => Data1.Range;
            set => Data1.Range = MathF.Max(value, 0.0f);
        }

        public Color Color
        {
            get => Data1.Color;
            set => Data1.Color = value;
        }

        public float SpotAngle
        {
            get => Data1.SpotAngle;
            set => Data1.SpotAngle = Math.Clamp(value, 1.0f, 179.0f);
        }

        public float InnerSpotAngle
        {
            get => Data1.InnerSpotAngle;
            set => Data1.InnerSpotAngle = Math.Clamp(value, 0.0f, 179.0f);
        }

        // Lights the engine handed to the renderer last frame, from every module (ambient lights included).
        public static int Count => ScriptRuntime._enginePtr != 0 ? Native.Stats(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID) : 0;

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_LightStats")]
            public static partial int Stats(nint engine, uint moduleId);
        }
    }
}
