// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg.ui
{
    // Where a document is shown.
    public enum UISpace
    {
        // Over the Game view.
        Screen,
        // On a flat surface in the scene.
        World,
        // In a render texture that any material can show.
        Texture,
    }

    // Where a World or Texture document is, for UIView.Place.
    public struct UISurface
    {
        public UISurface() { }

        // World: its middle, with x to the right and y up. It is read from the side its z points away from.
        public Matrix4x4 ToWorld = Matrix4x4.Identity();
        // World: in metres.
        public Vector2 Size = new(1.92f, 1.08f);
        public float PixelsPerMetre = 1000.0f;
        // Texture: the render texture.
        public AssetReference Texture;
        // How far away the pointer reaches it, in metres; 0 = any distance.
        public float MaxDistance;
        // The physics layers whose bodies stop the pointer; 0 = none.
        public uint BlockedBy;
        // Its own body doesn't stop the pointer.
        public ActorID Actor;
    }

    // What UI.Raycast found.
    public struct UIHit
    {
        public UIView Document;
        // Null where nothing is at that point of the document.
        public UIElement? Element;
        public Vector3 Point;
        public float Distance;
        // In UI pixels of the document.
        public Vector2 Position;
    }

    public enum UIAreaShape
    {
        Rectangle,
        // The triangles of a model, by their texture coordinates: curved screens.
        Mesh,
    }

    // Lets the pointer reach the UI in a render texture through the object that shows it.
    [ScriptHosted]
    [ComponentDescription("Lets the pointer use the UI in a render texture through the object that shows it: a flat rectangle, or the object's own mesh for a curved screen.")]
    [ComponentIcon("Cursor")]
    public sealed unsafe class UIInteractionArea : Component, IDrawGizmos
    {
        [AssetType("rendertexture"), Tooltip("The render texture a UI Document draws into")]
        public AssetReference Texture;
        [Tooltip("Rectangle for a flat screen, Mesh for a curved one")]
        public UIAreaShape Shape;
        [ShowIf(nameof(Shape), UIAreaShape.Rectangle), Tooltip("In metres, before the actor's scale")]
        public Vector2 Size = new(1.0f, 1.0f);
        [ShowIf(nameof(Shape), UIAreaShape.Rectangle), Tooltip("Where its middle is from the actor")]
        public Vector3 Center;
        [ShowIf(nameof(Shape), UIAreaShape.Rectangle), Tooltip("How it is turned from the actor, in degrees. It is read from the side its Z points away from")]
        public Vector3 Rotation;
        [ShowIf(nameof(Shape), UIAreaShape.Rectangle), Tooltip("The pointer reaches it from behind too")]
        public bool DoubleSided;
        [ShowIf(nameof(Shape), UIAreaShape.Mesh), AssetType("mesh"), Tooltip("The model that shows the texture. None = the one of the actor's Mesh Renderer")]
        public AssetReference Mesh;
        [ShowIf(nameof(Shape), UIAreaShape.Mesh), Tooltip("Which of the model's parts shows the texture, from 0. -1 = all of them")]
        public int Part = -1;

        private uint _native;
        private bool _sent;
        private AssetReference _loading;
        private int _part;
        private ResourceHandle _model;
        private float[] _vertices = [];
        private uint[] _indices = [];

        protected override void OnAttached()
        {
            if (!UIRuntime.Areas.Contains(this))
                UIRuntime.Areas.Add(this);
        }

        protected override void OnDetached()
        {
            UIRuntime.Areas.Remove(this);
            Drop();
        }

        protected override void OnDeactivated() => Drop();

        internal void Drop()
        {
            if (_native != 0)
                UINative.XG_UISetArea(UINative.Engine, UINative.Module, _native, null);
            _native = 0;
            _sent = false;
            ForgetModel();
        }

        private void ForgetModel()
        {
            if (_model.Value != 0)
                Resources.Release(_model);
            _model = default;
            _loading = default;
            _vertices = [];
            _indices = [];
            _sent = false;
        }

        private Matrix4x4 Placed()
        {
            Matrix4x4 world = Actor.Transform is { } place ? place.LocalToWorld : Matrix4x4.Identity();
            return Shape == UIAreaShape.Mesh ? world : Matrix4x4.TRS(Center, Quaternion.Euler(Rotation), new Vector3(1.0f, 1.0f, 1.0f)) * world;
        }

        internal void Sync()
        {
            if (!IsAttached || !Actor.ActiveInHierarchy || Texture.IsNone)
            {
                Drop();
                return;
            }
            bool mesh = Shape == UIAreaShape.Mesh;
            if (mesh && !LoadMesh())
                return;
            UIAreaDescAbi desc = new()
            {
                Size = (uint)sizeof(UIAreaDescAbi),
                DoubleSided = DoubleSided ? 1u : 0u,
                Actor = Actor.ID.Value,
                Texture = Texture.Guid,
                Width = Size.x,
                Height = Size.y,
                VertexCount = mesh ? (uint)_vertices.Length / 5 : 0,
                IndexCount = mesh ? (uint)_indices.Length : 0,
                ToWorld = Placed(),
            };
            fixed (float* vertices = _vertices)
            fixed (uint* indices = _indices)
            {
                if (mesh && !_sent)
                {
                    desc.Vertices = vertices;
                    desc.Indices = indices;
                }
                _native = UINative.XG_UISetArea(UINative.Engine, UINative.Module, _native, &desc);
            }
            _sent = mesh;
        }

        // The triangles with their texture coordinates; false until the model is loaded.
        private bool LoadMesh()
        {
            AssetReference wanted = Mesh;
            if (wanted.IsNone && ComponentData.TryGet(Actor.ID, out MeshRendererData renderer))
                wanted = renderer.Model;
            if (!wanted.Equals(_loading) || _part != Part || _model.Value != 0 && Resources.IsStale(_model))
            {
                ForgetModel();
                _loading = wanted;
                _part = Part;
            }
            if (wanted.IsNone)
                return false;
            if (_indices.Length > 0)
                return true;
            if (_model.Value == 0)
                _model = Resources.Acquire(Resources.FindType(Resources.ModelType), new ResourceID(wanted.Guid));
            if (Resources.GetState(_model) != ResourceState.Ready || !Resources.GetModel(_model, out ModelInfo info) || Resources.ReadFile(wanted.Guid, "xdv") is not { } file
                || Resources.ValidateChunkFile(file) != ChunkFileStatus.Valid)
                return false;
            List<float> vertices = new();
            List<uint> indices = new();
            for (int i = 0; i < info.PartCount; i++)
                if ((Part < 0 || Part == i) && Resources.GetModelPart(_model, i, out ModelPartInfo part) && Resources.GetModelPartItem(_model, i, out ResourceGUID item))
                    Read(file, item, *(Matrix4x4*)part.World, vertices, indices);
            _vertices = vertices.ToArray();
            _indices = indices.ToArray();
            return _indices.Length > 0;
        }

        private static uint Tag(string name) => (uint)(name[0] | name[1] << 8 | name[2] << 16 | name[3] << 24);

        private static void Read(byte[] file, in ResourceGUID item, in Matrix4x4 place, List<float> vertices, List<uint> indices)
        {
            const int stride = 52;
            const int uv = 40;
            if (!Resources.FindChunk(file, item, Tag("VTXS"), out ulong offset, out ulong size))
                return;
            uint first = (uint)vertices.Count / 5;
            ReadOnlySpan<byte> data = file.AsSpan((int)offset, (int)size);
            for (int at = 0; at + stride <= data.Length; at += stride)
            {
                ReadOnlySpan<float> values = MemoryMarshal.Cast<byte, float>(data.Slice(at, stride));
                Vector3 point = place.TransformPoint(new Vector3(values[0], values[1], values[2]));
                vertices.AddRange([point.x, point.y, point.z, values[uv / 4], values[uv / 4 + 1]]);
            }
            if (Resources.FindChunk(file, item, Tag("IX16"), out offset, out size))
                foreach (ushort index in MemoryMarshal.Cast<byte, ushort>(file.AsSpan((int)offset, (int)size)))
                    indices.Add(first + index);
            else if (Resources.FindChunk(file, item, Tag("IX32"), out offset, out size))
                foreach (uint index in MemoryMarshal.Cast<byte, uint>(file.AsSpan((int)offset, (int)size)))
                    indices.Add(first + index);
        }

        public void OnDrawGizmos(in GizmoContext context)
        {
            if (!context.HasTransform || !context.IsSelected || Shape != UIAreaShape.Rectangle)
                return;
            UIGizmos.Rectangle(Placed(), Size);
        }
    }

    internal static class UIGizmos
    {
        private static readonly Color _color = new(0.24f, 0.55f, 0.9f, 1.0f);

        // Its edges, and a short line to the side it is read from.
        public static void Rectangle(in Matrix4x4 world, Vector2 size)
        {
            Vector3 right = new(world.m00 * size.x * 0.5f, world.m01 * size.x * 0.5f, world.m02 * size.x * 0.5f);
            Vector3 up = new(world.m10 * size.y * 0.5f, world.m11 * size.y * 0.5f, world.m12 * size.y * 0.5f);
            Vector3 middle = new(world.m30, world.m31, world.m32);
            Vector3 ahead = new(world.m20, world.m21, world.m22);
            Gizmos.Color = _color;
            Gizmos.DrawLine(middle - right - up, middle + right - up);
            Gizmos.DrawLine(middle + right - up, middle + right + up);
            Gizmos.DrawLine(middle + right + up, middle - right + up);
            Gizmos.DrawLine(middle - right + up, middle - right - up);
            Gizmos.DrawLine(middle, middle - ahead * (MathF.Min(size.x, size.y) * 0.2f));
        }
    }
}
