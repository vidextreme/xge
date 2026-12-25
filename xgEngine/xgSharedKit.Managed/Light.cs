// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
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

    // One setting for every script module: each has its own copy of this library, so it is kept with the process.
    public static class LightGizmos
    {
        private const string Key = "xge.LightRanges";

        // Every light shows what it reaches in the Scene view, not only the selected ones.
        public static bool ShowRanges
        {
            get => AppContext.GetData(Key) is true;
            set => AppContext.SetData(Key, value);
        }
    }

    // A light placed by its actor's transform: directional (a sun), point, spot or ambient. Every view that draws the scene
    // is lit by the scene's lights; without any, surfaces keep the fixed editor light.
    [ComponentIcon("Light", Color = "#F2C94C")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class Light : ComponentDataSet<LightData>, IDrawGizmos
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

        // How a point light's shadow maps look at the scene.
        public ShadowProjection ShadowProjection
        {
            get => Data1.ShadowProjection;
            set => Data1.ShadowProjection = value;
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

        // A small marker, about the same size at any distance (grey while disabled). A selected light, or
        // every light while LightGizmos.ShowRanges is on, also shows what it reaches: the sphere of a point light, the cone of a spot light, the direction of a directional one.
        // Like the lighting itself, the shapes don't scale with the actor.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform)
                return;
            LightData data = Data1;
            TransformData pose = context.World;
            Vector3 position = new(pose.PositionX, pose.PositionY, pose.PositionZ);
            Vector3 toCamera = context.CameraPosition - position;
            float distance = toCamera.Length();
            if (distance < 0.01f)
                return;
            pose.ScaleX = pose.ScaleY = 1.0f;
            pose.ScaleZ = pose.ScaleZ < 0.0f ? -1.0f : 1.0f;
            float size = MarkerSize(distance);
            Color color = Enabled ? new Color(0.9f, 0.4f, 0.01f, 1.0f) : new Color(0.2f, 0.2f, 0.2f, 1.0f);
            bool full = context.IsSelected || LightGizmos.ShowRanges;
            Color range = new(color.r, color.g, color.b, context.IsSelected ? 1.0f : 0.8f);
            Color faint = new(color.r, color.g, color.b, context.IsSelected ? 0.35f : 0.2f);
            Gizmos.Color = new Color(color.r, color.g, color.b, context.IsSelected ? 1.0f : 0.6f);
            switch (data.Type)
            {
                case LightType.Point:
                    DrawStar(position, toCamera / distance, size);
                    Gizmos.Color = range;
                    if (full)
                        Gizmos.DrawWireSphere(position, GizmoRange(data));
                    break;
                case LightType.Spot:
                    using (Gizmos.Local(pose))
                    {
                        float outer = Math.Clamp(data.SpotAngle > 0.0f ? data.SpotAngle : DefaultSpotAngle, 1.0f, 179.0f);
                        float inner = Math.Clamp(data.InnerSpotAngle, 0.0f, outer);
                        DrawCone(MathF.Min(outer, 90.0f), size * SpotMarkerLength, 24);
                        if (!full)
                            break;
                        Gizmos.Color = range;
                        DrawCone(outer, GizmoRange(data), 48);
                        DrawCap(outer, GizmoRange(data));
                        Gizmos.Color = faint;
                        if (inner > 0.0f && inner < outer)
                            DrawCone(inner, GizmoRange(data), 48);
                    }
                    break;
                case LightType.Directional:
                    using (Gizmos.Local(pose))
                        DrawSun(size, size * (full ? 8.0f : SunMarkerLength));
                    break;
                case LightType.Ambient:
                    Gizmos.DrawWireSphere(position, size, 24);
                    break;
            }
        }

        // For the editor: whether a ray (a unit direction) goes through the marker that OnDrawGizmos draws for a light at world,
        // seen from camera, and how far along the ray that is.
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static bool RaycastMarker(in LightData data, in TransformData world, Vector3 camera, Vector3 origin, Vector3 direction, out float distance)
        {
            Vector3 start = new(world.PositionX, world.PositionY, world.PositionZ);
            float size = MarkerSize((camera - start).Length());
            float length = data.Type switch
            {
                LightType.Spot => size * SpotMarkerLength,
                LightType.Directional => size * SunMarkerLength,
                _ => 0.0f,
            };
            Vector3 axis = new(
                2.0f * (world.RotationX * world.RotationZ + world.RotationW * world.RotationY),
                2.0f * (world.RotationY * world.RotationZ - world.RotationW * world.RotationX),
                1.0f - 2.0f * (world.RotationX * world.RotationX + world.RotationY * world.RotationY));
            if (world.ScaleZ < 0.0f)
                axis = -axis;
            Vector3 toStart = start - origin;
            float along = Vector3.Dot(axis, direction);
            float slope = 1.0f - along * along;
            float at = slope > 1e-6f ? (along * Vector3.Dot(toStart, direction) - Vector3.Dot(toStart, axis)) / slope : 0.0f;
            Vector3 nearest = toStart + axis * Math.Clamp(at, 0.0f, length);
            distance = Vector3.Dot(nearest, direction);
            return size > 0.0f && distance > 0.0f && (nearest - direction * distance).LengthSquared() <= size * size;
        }

        private static float MarkerSize(float distance) => MathF.Min(distance * GizmoMarkerScale, GizmoMarkerMax);

        private const float SpotMarkerLength = 2.0f;
        private const float SunMarkerLength = 3.0f;
        private const float DefaultRange = 10.0f;
        private const float DefaultSpotAngle = 45.0f;
        private const float GizmoMarkerScale = 0.035f;
        private const float GizmoMarkerMax = 1.0f;

        private static float GizmoRange(in LightData data) => data.Range > 0.0f ? data.Range : DefaultRange;

        // A circle with eight rays, facing the camera.
        private static void DrawStar(Vector3 center, Vector3 normal, float size)
        {
            Vector3 helper = MathF.Abs(normal.y) < 0.9f ? new Vector3(0.0f, 1.0f, 0.0f) : new Vector3(1.0f, 0.0f, 0.0f);
            Vector3 u = Vector3.Cross(helper, normal).Normalized();
            Vector3 v = Vector3.Cross(normal, u);
            Gizmos.DrawWireCircle(center, normal, size * 0.5f, 24);
            for (int i = 0; i < 8; i++)
            {
                (float sin, float cos) = MathF.SinCos(MathF.Tau * i / 8.0f);
                Vector3 ray = u * cos + v * sin;
                Gizmos.DrawLine(center + ray * (size * 0.7f), center + ray * size);
            }
        }

        // A cone along +Z whose sides are length long: the light ends at a distance, so its rim lies on that sphere.
        private static void DrawCone(float degrees, float length, int segments)
        {
            (float sin, float cos) = MathF.SinCos(degrees * 0.5f * MathF.PI / 180.0f);
            float radius = length * sin, z = length * cos;
            Vector3 tip = new(0.0f, 0.0f, 0.0f);
            Gizmos.DrawWireCircle(new Vector3(0.0f, 0.0f, z), new Vector3(0.0f, 0.0f, 1.0f), radius, segments);
            Gizmos.DrawLine(tip, new Vector3(radius, 0.0f, z));
            Gizmos.DrawLine(tip, new Vector3(-radius, 0.0f, z));
            Gizmos.DrawLine(tip, new Vector3(0.0f, radius, z));
            Gizmos.DrawLine(tip, new Vector3(0.0f, -radius, z));
        }

        // The round end of a cone: two arcs over its rim.
        private static void DrawCap(float degrees, float length)
        {
            const int Segments = 24;
            float half = degrees * 0.5f * MathF.PI / 180.0f;
            for (int i = 0; i < Segments; i++)
            {
                (float sinA, float cosA) = MathF.SinCos(half * (2.0f * i / Segments - 1.0f));
                (float sinB, float cosB) = MathF.SinCos(half * (2.0f * (i + 1) / Segments - 1.0f));
                Gizmos.DrawLine(new Vector3(sinA * length, 0.0f, cosA * length), new Vector3(sinB * length, 0.0f, cosB * length));
                Gizmos.DrawLine(new Vector3(0.0f, sinA * length, cosA * length), new Vector3(0.0f, sinB * length, cosB * length));
            }
        }

        // A disc with rays along +Z.
        private static void DrawSun(float size, float length)
        {
            Gizmos.DrawWireCircle(new Vector3(0.0f, 0.0f, 0.0f), new Vector3(0.0f, 0.0f, 1.0f), size, 24);
            Gizmos.DrawLine(new Vector3(0.0f, 0.0f, 0.0f), new Vector3(0.0f, 0.0f, length));
            for (int i = 0; i < 8; i++)
            {
                (float sin, float cos) = MathF.SinCos(MathF.Tau * i / 8.0f);
                Gizmos.DrawLine(new Vector3(cos * size, sin * size, 0.0f), new Vector3(cos * size, sin * size, length));
            }
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_LightStats")]
            public static partial int Stats(nint engine, uint moduleId);
        }
    }
}
