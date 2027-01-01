// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using xg.math;

namespace xg
{
    // The fields and the Camera* enums are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct CameraData
    {
        public static CameraData Default => new()
        {
            Flags = CameraFlags.Main | CameraFlags.ShowFrustum,
            Projection = CameraProjection.Perspective,
            FieldOfView = 60.0f,
            OrthographicSize = 5.0f,
            Near = 0.1f,
            Far = 1000.0f,
            Clear = CameraClear.Color,
            Background = new Color(0.16f, 0.24f, 0.32f, 1.0f),
            Viewport = new Vector4(0.0f, 0.0f, 1.0f, 1.0f),
        };

        // The vertical field of view in radians for a target of this aspect ratio (width / height).
        public readonly float VerticalFovRadians(float aspect)
        {
            float degrees = Math.Clamp(FieldOfView, 1.0f, 179.0f);
            float radians = degrees * MathF.PI / 180.0f;
            if (FovAxis == CameraFovAxis.Horizontal && aspect > 0.0f)
                radians = 2.0f * MathF.Atan(MathF.Tan(radians * 0.5f) / aspect);
            return radians;
        }
    }

    // A camera: projection, clipping, background, viewport and priority, placed by its actor's transform. The Game view
    // renders through Camera.Main (the Main camera with the highest Priority).
    [ComponentIcon("Camera", Color = "#6FB3E8")]
    [RequireComponent(typeof(Transform))]
    public sealed class Camera : ComponentDataSet<CameraData>, IDrawGizmos
    {
        protected override void OnAttached()
        {
            ref CameraData data = ref Data1;
            if (data.Far <= 0.0f && data.FieldOfView <= 0.0f)
                data = CameraData.Default;
        }

        public bool IsMain
        {
            get => (Data1.Flags & CameraFlags.Main) != 0;
            set => Data1.Flags = value ? Data1.Flags | CameraFlags.Main : Data1.Flags & ~CameraFlags.Main;
        }

        public int Priority
        {
            get => Data1.Priority;
            set => Data1.Priority = value;
        }

        public CameraProjection Projection
        {
            get => Data1.Projection;
            set => Data1.Projection = value;
        }

        public float FieldOfView
        {
            get => Data1.FieldOfView;
            set => Data1.FieldOfView = Math.Clamp(value, 1.0f, 179.0f);
        }

        public float OrthographicSize
        {
            get => Data1.OrthographicSize;
            set => Data1.OrthographicSize = MathF.Max(value, 0.001f);
        }

        public float Near
        {
            get => Data1.Near;
            set => Data1.Near = value;
        }

        public float Far
        {
            get => Data1.Far;
            set => Data1.Far = value;
        }

        // The layers it draws, one bit each: all to start with. Lights still shine and shadows still fall from the others.
        public uint Layers
        {
            get => ~Data1.IgnoredLayers;
            set => Data1.IgnoredLayers = ~value;
        }

        public bool Draws(int layer) => (Data1.IgnoredLayers & (1u << layer)) == 0;

        public Color Background
        {
            get => Data1.Background;
            set => Data1.Background = value;
        }

        // Where a camera at this world pose looks: forward is the rotated +Z, up the rotated +Y.
        public static void ViewBasis(in TransformData world, out Vector3 forward, out Vector3 up)
        {
            float x = world.RotationX, y = world.RotationY, z = world.RotationZ, w = world.RotationW;
            forward = new Vector3(2.0f * (x * z + w * y), 2.0f * (y * z - w * x), 1.0f - 2.0f * (x * x + y * y));
            up = new Vector3(2.0f * (x * y - w * z), 1.0f - 2.0f * (x * x + z * z), 2.0f * (y * z + w * x));
        }

        // A small film camera that looks along the actor's +Z, about the same size at any distance. The editor draws the
        // frustum. Like the view itself, the marker doesn't scale with the actor.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform)
                return;
            TransformData pose = context.World;
            float distance = (context.CameraPosition - new Vector3(pose.PositionX, pose.PositionY, pose.PositionZ)).Length();
            if (distance < MarkerMinDistance)
                return;
            pose.ScaleX = pose.ScaleY = pose.ScaleZ = 1.0f;
            float size = Gizmos.MarkerSize(distance);
            Gizmos.Color = new Color(0.159f, 0.451f, 0.807f, context.IsSelected ? 1.0f : 0.6f);
            using Gizmos.SpaceScope space = Gizmos.Local(pose);
            Gizmos.DrawWireCube(new Vector3(0.0f, 0.0f, -BodyDepth * 0.5f) * size, new Vector3(BodyWidth, BodyHeight, BodyDepth) * size);
            Vector3 side = new(1.0f, 0.0f, 0.0f);
            float reelY = BodyHeight * 0.5f + ReelRadius;
            Gizmos.DrawWireCircle(new Vector3(0.0f, reelY, ReelRadius - BodyDepth) * size, side, ReelRadius * size, 24);
            Gizmos.DrawWireCircle(new Vector3(0.0f, reelY, -ReelRadius) * size, side, ReelRadius * size, 24);
            for (int i = 0; i < 4; i++)
            {
                Vector3 back = LensCorner(i, LensBack, 0.0f) * size, front = LensCorner(i, LensFront, LensLength) * size;
                Gizmos.DrawLine(back, front);
                Gizmos.DrawLine(back, LensCorner(i + 1, LensBack, 0.0f) * size);
                Gizmos.DrawLine(front, LensCorner(i + 1, LensFront, LensLength) * size);
            }
        }

        // For the editor: whether a ray (a unit direction) goes through the marker that OnDrawGizmos draws for a camera at
        // world, seen from camera, and how far along the ray that is.
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static bool RaycastMarker(in TransformData world, Vector3 camera, Vector3 origin, Vector3 direction, out float distance)
        {
            distance = 0.0f;
            Vector3 position = new(world.PositionX, world.PositionY, world.PositionZ);
            float toCamera = (camera - position).Length();
            if (toCamera < MarkerMinDistance)
                return false;
            float size = Gizmos.MarkerSize(toCamera);
            ViewBasis(world, out Vector3 forward, out Vector3 up);
            Vector3 right = Vector3.Cross(up, forward);
            Vector3 start = origin - position;
            float half = BodyHeight * 0.5f;
            float near = 0.0f, far = float.MaxValue;
            if (!Slab(Vector3.Dot(start, right), Vector3.Dot(direction, right), -LensFront * size, LensFront * size, ref near, ref far)
                || !Slab(Vector3.Dot(start, up), Vector3.Dot(direction, up), -half * size, (half + 2.0f * ReelRadius) * size, ref near, ref far)
                || !Slab(Vector3.Dot(start, forward), Vector3.Dot(direction, forward), -BodyDepth * size, LensLength * size, ref near, ref far))
                return false;
            distance = near;
            return near > 0.0f;
        }

        private static bool Slab(float start, float direction, float min, float max, ref float near, ref float far)
        {
            if (MathF.Abs(direction) < 1e-7f)
                return start >= min && start <= max;
            float a = (min - start) / direction, b = (max - start) / direction;
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            return near <= far;
        }

        private static Vector3 LensCorner(int corner, float half, float z) =>
            new((corner & 3) is 1 or 2 ? half : -half, (corner & 3) >= 2 ? half : -half, z);

        // The marker's parts, in marker sizes.
        private const float BodyWidth = 0.7f;
        private const float BodyHeight = 0.9f;
        private const float BodyDepth = 1.6f;
        private const float ReelRadius = 0.4f;
        private const float LensBack = 0.2f;
        private const float LensFront = 0.45f;
        private const float LensLength = 0.6f;
        private const float MarkerMinDistance = 0.01f;

        // The actor of the Main camera with the highest Priority, from any module; ActorID.InvalidID when there is none.
        // Cameras that render into a render texture never count.
        public static ActorID Main
        {
            get
            {
                if (ScriptRuntime.EnginePtr == 0)
                    return ActorID.InvalidID;
                Span<CameraData> cameras = ComponentData.All<CameraData>(out ReadOnlySpan<ActorID> owners);
                ActorID best = ActorID.InvalidID;
                int priority = int.MinValue;
                for (int i = 0; i < cameras.Length; i++)
                {
                    if ((cameras[i].Flags & CameraFlags.Main) == 0 || cameras[i].Target == CameraTarget.RenderTexture || cameras[i].Priority < priority)
                        continue;
                    if (cameras[i].Priority == priority && best.Value != 0)
                        continue;
                    best = owners[i];
                    priority = cameras[i].Priority;
                }
                return best;
            }
        }
    }
}
