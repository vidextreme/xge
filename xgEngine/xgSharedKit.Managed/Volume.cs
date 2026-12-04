// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields and VolumeShape are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct VolumeData
    {
        public static VolumeData Default => new()
        {
            Shape = VolumeShape.Global,
            Priority = 0,
            Weight = 1.0f,
            BlendDistance = 1.0f,
            Size = new Vector3(1.0f, 1.0f, 1.0f),
        };
    }

    // A settings volume: where its profile (.xpp) overrides render feature settings. Global applies everywhere; Box and
    // Sphere apply inside their shape (Size scaled by the actor's transform; a sphere's radius is half of Size.x),
    // fading out over BlendDistance. Volumes blend per camera in Priority order (higher last), each by Weight.
    [ComponentIcon("Lighting", Color = "#7FD1A8")]
    [RequireComponent(typeof(Transform))]
    public sealed class Volume : ComponentDataSet<VolumeData>, IDrawGizmos
    {
        private const float GlobalMarkerRadius = 0.5f;

        protected override void OnAttached()
        {
            ref VolumeData data = ref Data1;
            if (data.Weight <= 0.0f && data.Size.x == 0.0f && data.Size.y == 0.0f && data.Size.z == 0.0f && data.Profile.IsNone)
                data = VolumeData.Default;
        }

        public AssetReference Profile
        {
            get => Data1.Profile;
            set => Data1.Profile = value;
        }

        public VolumeShape Shape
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

        // The shape in the Scene view: faint for every Box or Sphere volume; the selected one at full strength with the
        // shell where it fades out (Blend Distance); a Global volume only while selected, as a small sphere at its actor.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform)
                return;
            VolumeData data = Data1;
            if (data.Shape == VolumeShape.Global && !context.IsSelected)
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
                case VolumeShape.Box:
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
                case VolumeShape.Sphere:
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
