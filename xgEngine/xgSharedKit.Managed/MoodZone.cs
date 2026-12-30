// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields and MoodZoneShape are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct MoodZoneData
    {
        public static MoodZoneData Default => new()
        {
            Shape = MoodZoneShape.Global,
            Priority = 0,
            Weight = 1.0f,
            BlendDistance = 1.0f,
            Size = new Vector3(1.0f, 1.0f, 1.0f),
        };
    }

    // A mood zone: where its mood (.xcl) overrides render feature settings. Global applies everywhere; Box and
    // Sphere apply inside their shape (Size scaled by the actor's transform; a sphere's radius is half of Size.x),
    // fading out over BlendDistance. Zones blend per camera in Priority order (higher last), each by Weight.
    [ComponentIcon("Lighting", Color = "#7FD1A8")]
    [RequireComponent(typeof(Transform))]
    [FormerlyNamed("xg.Volume")]
    public sealed class MoodZone : ComponentDataSet<MoodZoneData>, IDrawGizmos
    {
        private const float GlobalMarkerRadius = 0.5f;

        protected override void OnAttached()
        {
            ref MoodZoneData data = ref Data1;
            if (data.Weight <= 0.0f && data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f && data.Mood.IsNone)
                data = MoodZoneData.Default;
        }

        public AssetReference Mood
        {
            get => Data1.Mood;
            set => Data1.Mood = value;
        }

        public MoodZoneShape Shape
        {
            get => Data1.Shape;
            set => Data1.Shape = value;
        }

        public int Priority
        {
            get => Data1.Priority;
            set => Data1.Priority = value;
        }

        public float Weight
        {
            get => Data1.Weight;
            set => Data1.Weight = Math.Clamp(value, 0.0f, 1.0f);
        }

        public float BlendDistance
        {
            get => Data1.BlendDistance;
            set => Data1.BlendDistance = Math.Clamp(value, 0.0f, 100.0f);
        }

        public Vector3 Size
        {
            get => Data1.Size;
            set => Data1.Size = value;
        }

        // The shape in the Scene view: faint for every Box or Sphere zone; the selected one at full strength with the
        // shell where it fades out (Blend Distance); a Global zone only while selected, as a small sphere at its actor.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform)
                return;
            MoodZoneData data = Data1;
            if (data.Shape == MoodZoneShape.Global && !context.IsSelected)
                return;
            TransformData world = context.World;
            TransformData unscaled = world;
            unscaled.ScaleX = unscaled.ScaleY = unscaled.ScaleZ = 1.0f;
            Color color = new(0.21f, 0.64f, 0.39f, context.IsSelected ? 1.0f : 0.4f);
            Color shell = new(color.r, color.g, color.b, 0.35f);
            float blend = MathF.Max(data.BlendDistance, 0.0f);
            Vector3 zero = new(0.0f, 0.0f, 0.0f);
            switch (data.Shape)
            {
                case MoodZoneShape.Box:
                {
                    Vector3 extents = new(MathF.Abs(data.Size.x * 0.5f * world.ScaleX), MathF.Abs(data.Size.y * 0.5f * world.ScaleY), MathF.Abs(data.Size.z * 0.5f * world.ScaleZ));
                    using (Gizmos.Local(unscaled))
                    {
                        Gizmos.Color = color;
                        Gizmos.DrawWireCube(zero, new Vector3(extents.x * 2.0f, extents.y * 2.0f, extents.z * 2.0f));
                        if (context.IsSelected && blend > 0.0f)
                        {
                            Gizmos.Color = shell;
                            Gizmos.DrawWireCube(zero, new Vector3((extents.x + blend) * 2.0f, (extents.y + blend) * 2.0f, (extents.z + blend) * 2.0f));
                        }
                    }
                    break;
                }
                case MoodZoneShape.Sphere:
                {
                    float scale = MathF.Max(MathF.Abs(world.ScaleX), MathF.Max(MathF.Abs(world.ScaleY), MathF.Abs(world.ScaleZ)));
                    float radius = MathF.Abs(data.Size.x) * 0.5f * scale;
                    using (Gizmos.Local(unscaled))
                    {
                        Gizmos.Color = color;
                        Gizmos.DrawWireSphere(zero, radius);
                        if (context.IsSelected && blend > 0.0f)
                        {
                            Gizmos.Color = shell;
                            Gizmos.DrawWireSphere(zero, radius + blend);
                        }
                    }
                    break;
                }
                default:
                    using (Gizmos.Local(unscaled))
                    {
                        Gizmos.Color = color;
                        Gizmos.DrawWireSphere(zero, GlobalMarkerRadius, 32);
                    }
                    break;
            }
        }
    }
}
