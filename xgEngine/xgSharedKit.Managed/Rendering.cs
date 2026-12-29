// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using xg.math;

namespace xg
{
    // The fields and DebugLineFlags are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct DebugLine
    {
        public DebugLine(Vector3 from, Vector3 to, Color32 color, DebugLineFlags flags = DebugLineFlags.None)
        {
            FromX = from.x; FromY = from.y; FromZ = from.z;
            ToX = to.x; ToY = to.y; ToZ = to.z;
            Color = color;
            Flags = flags;
        }
    }

    // Lines drawn for one frame in every view that draws the scene (Scene and Game panels, not previews), from any module,
    // in edit mode too. Call it every frame the lines should show. Colours are linear, like Color everywhere else.
    // Main thread only.
    public static partial class DebugDraw
    {
        public static void Line(Vector3 from, Vector3 to, Color color, bool overlay = false)
        {
            Span<DebugLine> line = stackalloc DebugLine[1];
            line[0] = new DebugLine(from, to, ToSRGB32(color), FlagsOf(overlay));
            Submit(line);
        }

        public static void Ray(Vector3 origin, Vector3 direction, float length, Color color, bool overlay = false) =>
            Line(origin, new Vector3(origin.x + direction.x * length, origin.y + direction.y * length, origin.z + direction.z * length), color, overlay);

        // Three axis-aligned lines through point, size long.
        public static void Cross(Vector3 point, float size, Color color, bool overlay = false)
        {
            float h = size * 0.5f;
            Color32 c = ToSRGB32(color);
            DebugLineFlags flags = FlagsOf(overlay);
            Span<DebugLine> lines = stackalloc DebugLine[3];
            lines[0] = new DebugLine(new Vector3(point.x - h, point.y, point.z), new Vector3(point.x + h, point.y, point.z), c, flags);
            lines[1] = new DebugLine(new Vector3(point.x, point.y - h, point.z), new Vector3(point.x, point.y + h, point.z), c, flags);
            lines[2] = new DebugLine(new Vector3(point.x, point.y, point.z - h), new Vector3(point.x, point.y, point.z + h), c, flags);
            Submit(lines);
        }

        // The 12 edges of an axis-aligned box.
        public static void Box(Vector3 center, Vector3 size, Color color, bool overlay = false)
        {
            Span<Vector3> corners = stackalloc Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3(
                    center.x + ((i & 1) != 0 ? 0.5f : -0.5f) * size.x,
                    center.y + ((i & 2) != 0 ? 0.5f : -0.5f) * size.y,
                    center.z + ((i & 4) != 0 ? 0.5f : -0.5f) * size.z);
            Color32 c = ToSRGB32(color);
            DebugLineFlags flags = FlagsOf(overlay);
            Span<DebugLine> lines = stackalloc DebugLine[12];
            int n = 0;
            for (int i = 0; i < 8; i++)
                for (int bit = 1; bit < 8; bit <<= 1)
                    if ((i & bit) == 0)
                        lines[n++] = new DebugLine(corners[i], corners[i | bit], c, flags);
            Submit(lines);
        }

        // Three circles (XY, XZ, YZ) of radius around center.
        public static void WireSphere(Vector3 center, float radius, Color color, int segments = 24, bool overlay = false)
        {
            segments = Math.Clamp(segments, 4, 128);
            Color32 c = ToSRGB32(color);
            DebugLineFlags flags = FlagsOf(overlay);
            Span<DebugLine> lines = stackalloc DebugLine[segments * 3];
            for (int i = 0; i < segments; i++)
            {
                float a0 = MathF.Tau * i / segments;
                float a1 = MathF.Tau * (i + 1) / segments;
                float c0 = MathF.Cos(a0) * radius, s0 = MathF.Sin(a0) * radius;
                float c1 = MathF.Cos(a1) * radius, s1 = MathF.Sin(a1) * radius;
                lines[i] = new DebugLine(new Vector3(center.x + c0, center.y + s0, center.z), new Vector3(center.x + c1, center.y + s1, center.z), c, flags);
                lines[segments + i] = new DebugLine(new Vector3(center.x + c0, center.y, center.z + s0), new Vector3(center.x + c1, center.y, center.z + s1), c, flags);
                lines[segments * 2 + i] = new DebugLine(new Vector3(center.x, center.y + c0, center.z + s0), new Vector3(center.x, center.y + c1, center.z + s1), c, flags);
            }
            Submit(lines);
        }

        // Raw lines, already in sRGB RGBA8. Returns false past the engine's per-frame limit or without an engine.
        public static unsafe bool Submit(ReadOnlySpan<DebugLine> lines)
        {
            ScriptThread.CheckMain("DebugDraw");
            if (ScriptRuntime._enginePtr == 0 || lines.IsEmpty)
                return lines.IsEmpty;
            fixed (DebugLine* p = lines)
                return Native.DrawLines(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, p, (uint)lines.Length) != 0;
        }

        private static DebugLineFlags FlagsOf(bool overlay) => overlay ? DebugLineFlags.NoDepthTest : DebugLineFlags.None;

        private static Color32 ToSRGB32(Color color) => color.ToSRGB().ToColor32();

        private static unsafe partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderDrawLines")]
            public static partial uint DrawLines(nint engine, uint moduleId, DebugLine* lines, uint count);
        }
    }

    // The fields are generated from xgRenderScene.h (Generated/xgRenderScene.generated.cs).
    public partial struct RenderStats
    {
        // The last frame's statistics; false without an engine or a renderer, or before the first frame.
        public static unsafe bool TryGet(out RenderStats stats)
        {
            stats = default;
            stats.Size = (uint)sizeof(RenderStats);
            if (ScriptRuntime._enginePtr == 0)
                return false;
            fixed (RenderStats* p = &stats)
                return Native.GetStats(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, p) != 0;
        }

        public override readonly string ToString() =>
            $"frame {Frame}: {Views} view(s), {Passes} passes, {RenderPasses} render passes, {Barriers} barriers, {Draws} draws, {Culled} culled ({Occluded} hidden behind others), {Lights} light(s), {DebugLines} debug line(s), {RenderTargets} render texture(s) ({RenderTargetsSkipped} skipped), CPU {CpuMs:F2} ms, GPU {GpuMs:F2} ms, {CulledPasses} culled pass(es), {TransientTextures} transient(s) {PlacedBytes / 1048576.0:F1} of {TransientBytes / 1048576.0:F1} MB, graph cache {CacheHits} hit(s) {CacheMisses} miss(es), {PipelineVariants} pipeline variant(s) (surface {SurfacePipelines}, pass {PassPipelines}, built-in {BuiltinPipelines}, budget {PipelineBudget}), {PipelinesCompiling} compiling, pipeline cache {PipelineCacheHits} hit(s) {PipelineCacheMisses} miss(es), recorded in {RecordChunks} chunk(s) on {RecordThreads} thread(s) ({EncodedPasses} encoded, {RecordMs:F2} ms), {DrawCalls} draw call(s) for {DrawInstances} mesh(es), {GpuCulledLists} list(s) culled on the GPU ({GpuTested} tested), {MeshletTrianglesDrawn} of {MeshletTriangles} triangle(s) of detailed meshes drawn by meshlet";

        // Every live pipeline variant.
        public readonly uint PipelineVariants => SurfacePipelines + PassPipelines + BuiltinPipelines;

        private static unsafe partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderGetStats")]
            public static partial uint GetStats(nint engine, uint moduleId, RenderStats* stats);
        }
    }

    // Startup check of the render scene structs mirrored from native code and of the XG_Render* API version.
    public static partial class RenderLayout
    {
        // The XG_Render* exports this assembly was written against.
        public const int ApiVersion = 22;

        public static (RenderTypeId Id, string Name, int ManagedSize)[] ManagedSizes() =>
        [
            (RenderTypeId.CameraData, nameof(CameraData), Unsafe.SizeOf<CameraData>()),
            (RenderTypeId.LightData, nameof(LightData), Unsafe.SizeOf<LightData>()),
            (RenderTypeId.DebugLine, nameof(DebugLine), Unsafe.SizeOf<DebugLine>()),
            (RenderTypeId.RenderStats, nameof(RenderStats), Unsafe.SizeOf<RenderStats>()),
            (RenderTypeId.MeshRendererData, nameof(MeshRendererData), Unsafe.SizeOf<MeshRendererData>()),
            (RenderTypeId.EnvironmentData, nameof(EnvironmentData), Unsafe.SizeOf<EnvironmentData>()),
            (RenderTypeId.MoodZoneData, nameof(MoodZoneData), Unsafe.SizeOf<MoodZoneData>()),
        ];

        // Throws InvalidOperationException naming every mismatch.
        public static void Validate()
        {
            var errors = new List<string>();
            int version = Native.GetApiVersion();
            if (version != ApiVersion)
                errors.Add($"XG_Render API version: managed {ApiVersion}, native {version}");
            foreach (var (id, name, managed) in ManagedSizes().Concat(RenderFeatures.ManagedSizes()))
            {
                int native = Native.SizeOf((int)id);
                if (native != managed)
                    errors.Add($"{name}: managed {managed} bytes, native {native} bytes");
            }
            if (errors.Count > 0)
                throw new InvalidOperationException("Render interop layout mismatch: " + string.Join("; ", errors));
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderGetApiVersion")]
            public static partial int GetApiVersion();

            [LibraryImport("xgScriptNative", EntryPoint = "XG_RenderSizeOf")]
            public static partial int SizeOf(int typeId);
        }
    }
}
