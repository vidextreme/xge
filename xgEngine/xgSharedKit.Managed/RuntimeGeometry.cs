// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    // A vertex of a runtime mesh (xg::RuntimeMeshVertexSize, the scene.lit layout, 52 bytes): position, normal, tangent
    // with the bitangent sign in w, texture coordinates and an sRGB vertex colour. Packed floats, because Vector3 is
    // 16 bytes.
    [StructLayout(LayoutKind.Sequential, Size = 52)]
    public struct MeshVertex
    {
        public float X, Y, Z;
        public float NX, NY, NZ;
        public float TX, TY, TZ, TW;
        public float U, V;
        public Color32 Color;

        public MeshVertex(Vector3 position, Vector3 normal, Vector2 uv)
        {
            X = position.x;
            Y = position.y;
            Z = position.z;
            NX = normal.x;
            NY = normal.y;
            NZ = normal.z;
            TX = 1.0f;
            TY = 0.0f;
            TZ = 0.0f;
            TW = 1.0f;
            U = uv.x;
            V = uv.y;
            Color = new Color32(255, 255, 255, 255);
        }

        public Vector3 Position
        {
            readonly get => new(X, Y, Z);
            set => (X, Y, Z) = (value.x, value.y, value.z);
        }

        public Vector3 Normal
        {
            readonly get => new(NX, NY, NZ);
            set => (NX, NY, NZ) = (value.x, value.y, value.z);
        }

        public Vector4 Tangent
        {
            readonly get => new(TX, TY, TZ, TW);
            set => (TX, TY, TZ, TW) = (value.x, value.y, value.z, value.w);
        }

        public Vector2 UV
        {
            readonly get => new(U, V);
            set => (U, V) = (value.x, value.y);
        }

        public MeshVertex(Vector3 position, Vector3 normal, Vector2 uv, Color32 color) : this(position, normal, uv)
        {
            Color = color;
        }
    }

    // Geometry made from data at run time: Mesh.Create(vertices, indices). It belongs to the module that made it and goes
    // away with Destroy, with the module, or when the renderer changes; draw it each frame with Graphics.DrawMesh.
    public readonly struct Mesh : IEquatable<Mesh>
    {
        public readonly ulong Id;

        internal Mesh(ulong id) => Id = id;

        public bool IsValid => Id != 0;

        // A triangle list (three 32-bit indices a triangle, each below the vertex count); an invalid mesh when the data
        // is wrong or there is no renderer.
        public static unsafe Mesh Create(ReadOnlySpan<MeshVertex> vertices, ReadOnlySpan<uint> indices)
        {
            if (ScriptRuntime._enginePtr == 0 || vertices.IsEmpty || indices.IsEmpty)
                return default;
            fixed (MeshVertex* vertexData = vertices)
            fixed (uint* indexData = indices)
            {
                RuntimeMeshDescAbi desc = new()
                {
                    Size = (uint)sizeof(RuntimeMeshDescAbi),
                    VertexCount = (uint)vertices.Length,
                    Vertices = vertexData,
                    IndexCount = (uint)indices.Length,
                    Indices = indexData,
                };
                return new Mesh(RuntimeObjects.XG_RuntimeMeshCreate(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &desc));
            }
        }

        public bool Destroy() => RuntimeObjects.Destroy(RuntimeObjects.MeshKind, Id);

        public bool Equals(Mesh other) => Id == other.Id;
        public override bool Equals(object? obj) => obj is Mesh other && Equals(other);
        public override int GetHashCode() => Id.GetHashCode();
        public static bool operator ==(Mesh a, Mesh b) => a.Id == b.Id;
        public static bool operator !=(Mesh a, Mesh b) => a.Id != b.Id;

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct RuntimeMeshDescAbi
        {
            public uint Size;
            public uint VertexCount;
            public MeshVertex* Vertices;
            public uint IndexCount;
            public uint Reserved;
            public uint* Indices;
        }
    }

    // An RGBA8 texture made from pixels at run time, for runtime materials and ImUI images (Id is also an ImUI texture
    // id). Owned like Mesh.
    public readonly struct RuntimeTexture : IEquatable<RuntimeTexture>
    {
        public readonly ulong Id;
        public readonly int Width;
        public readonly int Height;

        internal RuntimeTexture(ulong id, int width, int height)
        {
            Id = id;
            Width = width;
            Height = height;
        }

        public bool IsValid => Id != 0;

        // width x height pixels, rows top to bottom; srgb for colour (sampled as linear), false for data such as masks.
        public static unsafe RuntimeTexture Create(int width, int height, ReadOnlySpan<Color32> pixels, bool srgb = true)
        {
            if (ScriptRuntime._enginePtr == 0 || width <= 0 || height <= 0 || pixels.Length < (long)width * height)
                return default;
            fixed (Color32* data = pixels)
            {
                RuntimeTextureDescAbi desc = new()
                {
                    Size = (uint)sizeof(RuntimeTextureDescAbi),
                    Width = (uint)width,
                    Height = (uint)height,
                    Flags = srgb ? 1u : 0u,
                    Pixels = data,
                };
                ulong id = RuntimeObjects.XG_RuntimeTextureCreate(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &desc);
                return id == 0 ? default : new RuntimeTexture(id, width, height);
            }
        }

        public bool Destroy() => RuntimeObjects.Destroy(RuntimeObjects.TextureKind, Id);

        public bool Equals(RuntimeTexture other) => Id == other.Id;
        public override bool Equals(object? obj) => obj is RuntimeTexture other && Equals(other);
        public override int GetHashCode() => Id.GetHashCode();

        [StructLayout(LayoutKind.Sequential)]
        internal unsafe struct RuntimeTextureDescAbi
        {
            public uint Size;
            public uint Width;
            public uint Height;
            public uint Flags;
            public Color32* Pixels;
        }
    }

    // A material made at run time from a surface shader (its renderer shader: Resources.GetShader of a "shader" resource),
    // its XGMaterial values (Params[0..3], in the shader's //@param order) and textures t0..t3 (runtime textures or a
    // texture resource's TextureId; 0 = white). Changes apply at once. Owned like Mesh.
    public sealed unsafe class RuntimeMaterial
    {
        private ulong _shader;
        private readonly ulong[] _textures = new ulong[4];
        private readonly Vector4[] _params = new Vector4[4];

        private RuntimeMaterial(ulong shader) => _shader = shader;

        public ulong Id { get; private set; }

        public bool IsValid => Id != 0;

        public static RuntimeMaterial? Create(ulong shader)
        {
            if (shader == 0 || ScriptRuntime._enginePtr == 0)
                return null;
            RuntimeMaterial material = new(shader);
            RuntimeMaterialDescAbi desc = material.Desc();
            material.Id = RuntimeObjects.XG_RuntimeMaterialCreate(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, &desc);
            return material.Id == 0 ? null : material;
        }

        public ulong Shader
        {
            get => _shader;
            set
            {
                if (value == 0)
                    return;
                _shader = value;
                Update();
            }
        }

        public Vector4 GetParam(int index) => _params[index];

        public void SetParam(int index, Vector4 value)
        {
            _params[index] = value;
            Update();
        }

        public void SetParam(int index, Color value) => SetParam(index, new Vector4(value.r, value.g, value.b, value.a));

        public ulong GetTexture(int slot) => _textures[slot];

        public void SetTexture(int slot, ulong texture)
        {
            _textures[slot] = texture;
            Update();
        }

        public void SetTexture(int slot, RuntimeTexture texture) => SetTexture(slot, texture.Id);

        public bool Destroy()
        {
            bool destroyed = RuntimeObjects.Destroy(RuntimeObjects.MaterialKind, Id);
            Id = 0;
            return destroyed;
        }

        private void Update()
        {
            if (Id == 0 || ScriptRuntime._enginePtr == 0)
                return;
            RuntimeMaterialDescAbi desc = Desc();
            RuntimeObjects.XG_RuntimeMaterialUpdate(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, Id, &desc);
        }

        private RuntimeMaterialDescAbi Desc()
        {
            RuntimeMaterialDescAbi desc = new() { Size = (uint)sizeof(RuntimeMaterialDescAbi), Shader = _shader };
            for (int i = 0; i < 4; i++)
            {
                desc.Textures[i] = _textures[i];
                desc.Params[i * 4 + 0] = _params[i].x;
                desc.Params[i * 4 + 1] = _params[i].y;
                desc.Params[i * 4 + 2] = _params[i].z;
                desc.Params[i * 4 + 3] = _params[i].w;
            }
            return desc;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct RuntimeMaterialDescAbi
        {
            public uint Size;
            public uint Reserved;
            public ulong Shader;
            public fixed ulong Textures[4];
            public fixed float Params[16];
        }
    }

    // Immediate scene draws of runtime meshes: call DrawMesh every frame the mesh should show (edit mode too).
    public static unsafe class Graphics
    {
        // world is row-major for row vectors (Transform.World's matrix); material is a RuntimeMaterial's Id,
        // Resources.ResolveMaterial of a material resource, or 0 for the default look.
        public static bool DrawMesh(Mesh mesh, in Matrix4x4 world, ulong material = 0)
        {
            if (ScriptRuntime._enginePtr == 0 || !mesh.IsValid)
                return false;
            fixed (Matrix4x4* matrix = &world)
                return RuntimeObjects.XG_RuntimeMeshDraw(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, mesh.Id, material, (float*)matrix) != 0;
        }

        public static bool DrawMesh(Mesh mesh, in Matrix4x4 world, RuntimeMaterial? material) => DrawMesh(mesh, world, material?.Id ?? 0);

        // Runtime meshes, textures and materials this module holds.
        public static int RuntimeObjectCount => ScriptRuntime._enginePtr == 0 ? 0 : (int)RuntimeObjects.XG_RuntimeObjectCount(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
    }

    internal static unsafe partial class RuntimeObjects
    {
        private const string NativeLib = "xgScriptNative";
        internal const uint MeshKind = 1;
        internal const uint TextureKind = 2;
        internal const uint MaterialKind = 3;

        internal static bool Destroy(uint kind, ulong id) =>
            id != 0 && ScriptRuntime._enginePtr != 0 && XG_RuntimeObjectDestroy(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, kind, id) != 0;

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeMeshCreate")]
        internal static partial ulong XG_RuntimeMeshCreate(nint engine, uint module, Mesh.RuntimeMeshDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeTextureCreate")]
        internal static partial ulong XG_RuntimeTextureCreate(nint engine, uint module, RuntimeTexture.RuntimeTextureDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeMaterialCreate")]
        internal static partial ulong XG_RuntimeMaterialCreate(nint engine, uint module, RuntimeMaterial.RuntimeMaterialDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeMaterialUpdate")]
        internal static partial int XG_RuntimeMaterialUpdate(nint engine, uint module, ulong material, RuntimeMaterial.RuntimeMaterialDescAbi* desc);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeObjectDestroy")]
        internal static partial int XG_RuntimeObjectDestroy(nint engine, uint module, uint kind, ulong id);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeObjectCount")]
        internal static partial uint XG_RuntimeObjectCount(nint engine, uint module);

        [LibraryImport(NativeLib, EntryPoint = "XG_RuntimeMeshDraw")]
        internal static partial int XG_RuntimeMeshDraw(nint engine, uint moduleId, ulong mesh, ulong material, float* world);
    }
}
