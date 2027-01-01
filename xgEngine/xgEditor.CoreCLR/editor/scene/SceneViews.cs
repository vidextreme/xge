// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.InteropServices;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Editor-only bindings to xgEditorKernel's render view exports (EditorSceneViewExports.h).
    internal static unsafe partial class SceneViews
    {
        private const string DLL = "xgEditorKernel";

        // Mirrors xg::RenderViewCamera (xgCore/public/xgRenderer.h).
        [StructLayout(LayoutKind.Explicit, Size = 80)]
        public struct Camera
        {
            [FieldOffset(0)] public Vector3 Eye;
            [FieldOffset(16)] public Vector3 Target;
            [FieldOffset(32)] public Vector3 Up;
            [FieldOffset(48)] public float FovY;
            [FieldOffset(52)] public float NearZ;
            [FieldOffset(56)] public float FarZ;
            [FieldOffset(60)] public uint IgnoredLayers;
            [FieldOffset(64)] public Color ClearColor;
        }

        [LibraryImport(DLL, EntryPoint = "XG_EditorHasSceneRenderer")]
        public static partial int HasRenderer();

        [LibraryImport(DLL, EntryPoint = "XG_EditorCreateSceneView")]
        public static partial ulong Create(int width, int height);

        [LibraryImport(DLL, EntryPoint = "XG_EditorResizeSceneView")]
        public static partial int Resize(ulong id, int width, int height);

        [LibraryImport(DLL, EntryPoint = "XG_EditorDestroySceneView")]
        public static partial void Destroy(ulong id);

        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewCamera")]
        public static partial void SetCamera(ulong id, Camera* camera);

        // Mirrors xg::RenderViewDraw: a GPU mesh drawn lit with a texture (0 = white) at a world matrix (row-major, row vectors).
        [StructLayout(LayoutKind.Sequential)]
        public struct Draw
        {
            public ulong Mesh;
            public ulong Texture;
            public fixed float World[16];
        }

        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewDraws")]
        public static partial void SetDraws(ulong id, Draw* draws, uint count);

        // Mirrors xg::SceneDraw: a GPU mesh drawn with a renderer material (0 = the built-in look).
        [StructLayout(LayoutKind.Sequential)]
        public struct MaterialDraw
        {
            public ulong Mesh;
            public ulong Material;
            public fixed float World[16];
            public uint Flags;
            public uint Reserved;
        }

        // Mirrors xg::MeshDesc: Stride 52 (xg::shaders::SceneLitVertex), Format 0 = 16-bit indices, 1 = 32-bit.
        [StructLayout(LayoutKind.Sequential)]
        public struct MeshDesc
        {
            public int VertexCount;
            public int Stride;
            public void* Vertices;
            public int IndexCount;
            public uint Format;
            public void* Indices;
        }

        // Mirrors xg::MaterialDesc.
        [StructLayout(LayoutKind.Sequential)]
        public struct MaterialDesc
        {
            public ulong Shader;
            public fixed ulong Textures[4];
            public fixed float Params[16];
        }

        public const uint FlagHideTestScene = 1;
        public const uint FlagHideSceneDraws = 2;
        public const uint FlagHideEditorHidden = 4;
        public const uint FlagNoClear = 8;
        // Renders through the engine's main scene camera while there is one (the view's own camera otherwise).
        public const uint FlagUseMainCamera = 16;
        // Shows its last picture again while nothing it draws changed, where drawing is expensive (no GPU).
        public const uint FlagKeepUnchanged = 64;
        // Mood Zones don't change the view.
        public const uint FlagNoMoodZones = 128;
        // Only the grid; the view stays a Scene view.
        public const uint FlagHideGrid = 256;

        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewMaterialDraws")]
        public static partial void SetMaterialDraws(ulong id, MaterialDraw* draws, uint count);

        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewFlags")]
        public static partial void SetFlags(ulong id, uint flags);

        // Orthographic size (half-height in world units); 0 = perspective.
        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewProjection")]
        public static partial void SetProjection(ulong id, float orthographicSize);

        public const uint StageNone = 0;
        public const uint StageBefore = 1;
        public const uint StageAfter = 2;
        public const uint StageSolo = 3;
        public const uint StageWithout = 4;

        // Stage preview: the view runs its render features only up to feature (an instance handle), without it
        // (StageBefore) or with it (StageAfter), only that one (StageSolo) or all but it (StageWithout); StageNone or
        // feature 0 shows the full frame.
        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewStage")]
        public static partial void SetStage(ulong id, ulong feature, uint mode);

        public const uint DebugHistogram = 1;
        public const uint DebugDensity = 2;

        // Mirrors xg::RenderViewDebug.
        [StructLayout(LayoutKind.Sequential)]
        public struct DebugDesc
        {
            public uint Size;
            public uint Mode;
            public uint Flags;
            public uint Reserved;
            public ulong Texture;
        }

        public const int HistogramBins = 64;

        // Mirrors xg::RenderViewHistogram.
        [StructLayout(LayoutKind.Sequential)]
        public struct Histogram
        {
            public uint Size;
            public uint Valid;
            public uint BinCount;
            public uint Samples;
            public float MinEV;
            public float MaxEV;
            public float AverageEV;
            // How far the view has adapted to the light, in stops.
            public float AdaptationEV;
            public ulong Frame;
            public fixed uint Bins[HistogramBins];
        }

        // Mirrors xg::RenderViewDensity.
        [StructLayout(LayoutKind.Sequential)]
        public struct DensityInfo
        {
            public uint Size;
            public uint Orthographic;
            public ulong Frame;
            public uint Width;
            public uint Height;
            public float MetresPerPixel;
            public uint Reserved;
        }

        // Mirrors xg::RenderViewDensityItem.
        [StructLayout(LayoutKind.Sequential)]
        public struct DensityItem
        {
            public uint Slot;
            public uint Samples;
            public ulong Material;
            public ulong Texture;
            public int Width;
            public int Height;
            public float TexelsPerMetre;
            public float Distance;
            public float Left;
            public float Top;
            public float Right;
            public float Bottom;
        }

        // The view's debug view mode (ViewDebugMode), DebugHistogram and DebugDensity.
        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewDebug")]
        public static partial void SetDebug(ulong id, DebugDesc* debug);

        // The luminance histogram of a view with DebugHistogram (a few frames late); 0 until it arrives.
        [LibraryImport(DLL, EntryPoint = "XG_EditorGetSceneViewHistogram")]
        public static partial int GetHistogram(ulong id, Histogram* histogram);

        // The measured scene draws of a view with DebugDensity (a few frames late): returns how many there are and fills up to
        // capacity items; info's Frame is 0 until they arrive.
        [LibraryImport(DLL, EntryPoint = "XG_EditorGetSceneViewDensity")]
        public static partial uint GetDensity(ulong id, DensityInfo* info, DensityItem* items, uint capacity);

        [LibraryImport(DLL, EntryPoint = "XG_EditorCreateMesh")]
        public static partial ulong CreateMesh(MeshDesc* desc);

        [LibraryImport(DLL, EntryPoint = "XG_EditorDestroyMesh")]
        public static partial void DestroyMesh(ulong id);

        [LibraryImport(DLL, EntryPoint = "XG_EditorCreateMaterial")]
        public static partial ulong CreateMaterial(MaterialDesc* desc);

        [LibraryImport(DLL, EntryPoint = "XG_EditorUpdateMaterial")]
        public static partial int UpdateMaterial(ulong id, MaterialDesc* desc);

        [LibraryImport(DLL, EntryPoint = "XG_EditorDestroyMaterial")]
        public static partial void DestroyMaterial(ulong id);

        // The view's last rendered color as RGBA8 (width * height * 4 bytes); between frames only.
        [LibraryImport(DLL, EntryPoint = "XG_EditorReadSceneView")]
        public static partial int Read(ulong id, byte* rgba, ulong capacity);

        // mode: 0 color, 1 tangent-space normal (BC5), 2 luminance (BC4). textureId 0 = untextured.
        [LibraryImport(DLL, EntryPoint = "XG_EditorSetSceneViewTexture")]
        public static partial void SetTexture(ulong id, ulong textureId, int mode);
    }
}
