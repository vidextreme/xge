// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using xg.math;

namespace xg
{
    public enum NavmeshState : uint
    {
        // Never baked.
        Empty = 0,
        // Paths still use the last baked navmesh, if any.
        Baking = 1,
        Ready = 2,
        // The last bake failed; the log says why.
        Failed = 3,
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NavmeshInfo
    {
        public NavmeshState State;
        public int TileCount;
        public int PolygonCount;
        // The running bake, or the last one. FailedTiles are holes in the navmesh.
        public int TilesDone;
        public int TilesTotal;
        public int FailedTiles;
        public int ColliderCount;
        // Collider Meshes left out because their collision isn't loaded (yet).
        public int MissingCollisions;
        public float BakeMs;
    }

    public enum NavPathStatus : uint
    {
        // No path: one of the points isn't on a navmesh.
        None = 0,
        Complete = 1,
        // The target can't be reached; the path ends as near to it as agents get.
        Partial = 2,
    }

    // A path over the navmesh. Reuse one to find paths without allocating.
    public sealed class NavPath
    {
        internal Vector3[] _points = new Vector3[16];

        public NavPathStatus Status { get; internal set; }
        public bool ReachesTarget => Status == NavPathStatus.Complete;
        // The corners from start to end, both included.
        public ReadOnlySpan<Vector3> Points => _points.AsSpan(0, Count);
        public int Count { get; internal set; }
        public float Length { get; internal set; }
        // Length times the cost of the areas it crosses.
        public float Cost { get; internal set; }
        // Nav Links it uses.
        public int LinkCount { get; internal set; }

        public void Clear()
        {
            Status = NavPathStatus.None;
            Count = LinkCount = 0;
            Length = Cost = 0.0f;
        }
    }

    public struct NavHit
    {
        // Where the line stops, on the navmesh.
        public Vector3 Point;
        // Of the edge it stops at.
        public Vector3 Normal;
        public float Distance;
    }

    public enum NavAgentStatus : uint
    {
        // No target.
        Idle = 0,
        Moving = 1,
        // Within the stopping distance of its target.
        Arrived = 2,
        // It stands as near to its target as it gets.
        Unreachable = 3,
        // It isn't on a navmesh of its agent type, so it can't move. It keeps its target until it is.
        OffNavmesh = 4,
    }

    // One tile of a navmesh, for drawing.
    public sealed class NavmeshTile
    {
        // Three corners for each triangle, and its area.
        public Vector3[] Triangles = [];
        public uint[] Areas = [];
        // Pairs of points: the navmesh's outline.
        public Vector3[] Edges = [];
        public Vector3 Min;
        public Vector3 Max;
    }

    // Pathfinding over the navmeshes of the scene's Nav Surfaces (EngineConfig.NavigationModule). Points count as on a navmesh
    // within maxDistance of it. ignoredAreas has one bit per area that doesn't count as ground (AreaMask). Without a backend
    // IsAvailable is false and nothing is found. Main thread only.
    public static unsafe partial class Navigation
    {
        public const int AreaCount = 16;
        public const uint Walkable = 0;
        public const uint NotWalkable = 1;
        public const uint Jump = 2;
        public const int MaxAgentTypes = 32;

        // Milliseconds a frame spent on FindPathAsync.
        public static float PathBudgetMs { get; set; } = 1.0f;

        private static readonly Queue<(Operation<NavPath> Operation, Vector3 From, Vector3 To, uint AgentType, float MaxDistance, uint IgnoredAreas)> _requests = new();

        public static bool IsAvailable => Engine != 0 && Native.IsAvailable(Engine, Module) != 0;
        public static string BackendName => Engine != 0 ? Marshal.PtrToStringUTF8(Native.BackendName(Engine, Module)) ?? string.Empty : string.Empty;

        private static nint Engine => ScriptRuntime._enginePtr;
        private static uint Module => ScriptRuntime.ModuleID;

        // The bits of these areas, for ignoredAreas.
        public static uint AreaMask(params ReadOnlySpan<uint> areas)
        {
            uint mask = 0;
            foreach (uint area in areas)
                mask |= area < AreaCount ? 1u << (int)area : 0u;
            return mask;
        }

        // The point of the ground nearest to point.
        public static bool Sample(Vector3 point, out Vector3 nearest, float maxDistance = 1.0f, uint agentType = 0, uint ignoredAreas = 0)
        {
            uint navmesh = FindNavmesh(point, maxDistance, agentType);
            return SampleOn(navmesh, point, out nearest, maxDistance, ignoredAreas);
        }

        // True when path leads all the way. Partial paths are filled in too (path.Status).
        public static bool FindPath(Vector3 from, Vector3 to, NavPath path, uint agentType = 0, float maxDistance = 2.0f, uint ignoredAreas = 0)
        {
            path.Clear();
            uint navmesh = FindNavmesh(from, maxDistance, agentType);
            if (navmesh == 0)
                return false;
            float* a = stackalloc float[3] { from.x, from.y, from.z };
            float* b = stackalloc float[3] { to.x, to.y, to.z };
            int capacity = path._points.Length;
            PathAbi result = default;
            float[]? rented = null;
            while (true)
            {
                int floats = capacity * 3;
                rented = System.Buffers.ArrayPool<float>.Shared.Rent(floats);
                fixed (float* points = rented)
                    Native.FindPath(Engine, Module, navmesh, a, b, maxDistance, ignoredAreas, points, capacity, &result);
                if (result.PointCount <= capacity)
                    break;
                System.Buffers.ArrayPool<float>.Shared.Return(rented);
                capacity = result.PointCount;
            }
            if (path._points.Length < result.PointCount)
                path._points = new Vector3[result.PointCount];
            for (int i = 0; i < result.PointCount; i++)
                path._points[i] = new Vector3(rented[i * 3], rented[i * 3 + 1], rented[i * 3 + 2]);
            System.Buffers.ArrayPool<float>.Shared.Return(rented);
            path.Status = result.Status;
            path.Count = result.PointCount;
            path.Length = result.Length;
            path.Cost = result.Cost;
            path.LinkCount = result.LinkCount;
            return path.ReachesTarget;
        }

        // Finds the path in a later frame, at most PathBudgetMs of them a frame. For many agents that ask at once.
        public static Operation<NavPath> FindPathAsync(Vector3 from, Vector3 to, uint agentType = 0, float maxDistance = 2.0f, uint ignoredAreas = 0)
        {
            Operation<NavPath> operation = new();
            _requests.Enqueue((operation, from, to, agentType, maxDistance, ignoredAreas));
            return operation;
        }

        internal static void PumpPaths()
        {
            if (_requests.Count == 0)
                return;
            long deadline = Stopwatch.GetTimestamp() + (long)(Math.Max(PathBudgetMs, 0.0f) * Stopwatch.Frequency / 1000.0);
            do
            {
                var request = _requests.Dequeue();
                if (request.Operation.IsDone)
                    continue;
                NavPath path = new();
                FindPath(request.From, request.To, path, request.AgentType, request.MaxDistance, request.IgnoredAreas);
                request.Operation.Succeed(path);
            }
            while (_requests.Count > 0 && Stopwatch.GetTimestamp() < deadline);
        }

        // Walks straight from from towards to. True when an edge of the navmesh is in the way.
        public static bool Raycast(Vector3 from, Vector3 to, out NavHit hit, uint agentType = 0, float maxDistance = 1.0f, uint ignoredAreas = 0)
        {
            hit = default;
            uint navmesh = FindNavmesh(from, maxDistance, agentType);
            if (navmesh == 0)
                return true;
            float* a = stackalloc float[3] { from.x, from.y, from.z };
            float* b = stackalloc float[3] { to.x, to.y, to.z };
            HitAbi abi = default;
            bool clear = Native.Raycast(Engine, Module, navmesh, a, b, maxDistance, ignoredAreas, &abi) != 0;
            hit = new NavHit { Point = V(abi.Point), Normal = V(abi.Normal), Distance = abi.Distance };
            return !clear;
        }

        // Reads the colliders in this box again and rebuilds the navmesh there, while the game runs. For ground the game moved,
        // added or removed; Nav Obstacles do it on their own.
        public static void Rebuild(Vector3 min, Vector3 max)
        {
            float* a = stackalloc float[3] { min.x, min.y, min.z };
            float* b = stackalloc float[3] { max.x, max.y, max.z };
            if (Engine != 0)
                Native.Rebuild(Engine, Module, a, b);
        }

        // Parts of the navmesh wait to be rebuilt.
        public static bool IsRebuilding => Engine != 0 && Native.PendingTiles(Engine, Module) > 0;

        public static NavigationSettings GetSettings()
        {
            NavigationSettings settings = default;
            if (Engine != 0)
                Native.GetSettings(Engine, Module, &settings);
            return settings;
        }

        public static void ApplySettings(in NavigationSettings settings)
        {
            fixed (NavigationSettings* p = &settings)
                if (Engine != 0)
                    Native.SetSettings(Engine, Module, p);
        }

        // Play has stopped: agents forget their targets, and navmeshes go back to how they were baked.
        public static void ResetPlay()
        {
            while (_requests.TryDequeue(out var request))
                request.Operation.Cancel();
            if (Engine != 0)
                Native.ResetPlay(Engine, Module);
        }

        // The navmesh under point, 0 without one.
        public static uint FindNavmesh(Vector3 point, float maxDistance = 1.0f, uint agentType = 0)
        {
            float* p = stackalloc float[3] { point.x, point.y, point.z };
            return Engine != 0 ? Native.Find(Engine, Module, agentType, p, maxDistance) : 0;
        }

        // The point of one navmesh nearest to point.
        public static bool SampleNavmesh(uint navmesh, Vector3 point, out Vector3 nearest, float maxDistance = 1.0f, uint ignoredAreas = 0) =>
            SampleOn(navmesh, point, out nearest, maxDistance, ignoredAreas);

        // What the actor's Nav Agent does.
        public static NavAgentStatus StatusOf(ActorID actor) => AgentOf(actor).Status;

        private static bool SampleOn(uint navmesh, Vector3 point, out Vector3 nearest, float maxDistance, uint ignoredAreas)
        {
            nearest = point;
            if (navmesh == 0 || Engine == 0)
                return false;
            float* p = stackalloc float[3] { point.x, point.y, point.z };
            float* found = stackalloc float[3];
            if (Native.Sample(Engine, Module, navmesh, p, maxDistance, ignoredAreas, found) == 0)
                return false;
            nearest = V(found);
            return true;
        }

        public static NavmeshInfo GetInfo(uint navmesh)
        {
            NavmeshInfo info = default;
            if (Engine != 0)
                Native.GetInfo(Engine, Module, navmesh, &info);
            return info;
        }

        // Goes up whenever the navmesh changes.
        public static uint GetVersion(uint navmesh) => Engine != 0 ? Native.GetVersion(Engine, Module, navmesh) : 0;

        // Null past the last tile (NavmeshInfo.TileCount).
        public static NavmeshTile? GetTile(uint navmesh, int index)
        {
            TileAbi abi = default;
            if (Engine == 0 || Native.GetTile(Engine, Module, navmesh, index, &abi) == 0)
                return null;
            float[] triangles = new float[abi.TriangleCount * 9];
            float[] edges = new float[abi.EdgeCount * 6];
            NavmeshTile tile = new() { Areas = new uint[abi.TriangleCount] };
            fixed (float* t = triangles, e = edges)
            fixed (uint* a = tile.Areas)
            {
                abi.Triangles = t;
                abi.Areas = a;
                abi.TriangleCapacity = abi.TriangleCount;
                abi.Edges = e;
                abi.EdgeCapacity = abi.EdgeCount;
                Native.GetTile(Engine, Module, navmesh, index, &abi);
            }
            tile.Triangles = Points(triangles);
            tile.Edges = Points(edges);
            tile.Min = V(abi.Min);
            tile.Max = V(abi.Max);
            return tile;
        }

        // Nav Surfaces by actor, for tools. The components have the same.
        public static uint SurfaceNavmesh(ActorID actor) => Engine != 0 ? Native.GetSurface(Engine, Module, actor.Value) : 0;
        public static bool BakeSurface(ActorID actor) => Engine != 0 && Native.BakeSurface(Engine, Module, actor.Value) != 0;
        public static void ClearSurface(ActorID actor)
        {
            if (Engine != 0)
                Native.ClearSurface(Engine, Module, actor.Value);
        }

        public static void CancelBake(uint navmesh)
        {
            if (Engine != 0)
                Native.CancelBake(Engine, Module, navmesh);
        }

        // What a bake would read now, and what the navmesh was baked from. It is out of date when they differ.
        public static bool GetInputs(ActorID actor, out NavigationInputs now, out NavigationInputs baked)
        {
            now = baked = default;
            if (Engine == 0)
                return false;
            fixed (NavigationInputs* n = &now, b = &baked)
                return Native.GetSurfaceInputs(Engine, Module, actor.Value, n) != 0 && Native.GetBakedInputs(Engine, Module, actor.Value, b) != 0;
        }

        // The baked navmesh as the bytes of its file; empty without one.
        public static byte[] SaveSurface(ActorID actor)
        {
            ulong size = Engine != 0 ? Native.SaveSurface(Engine, Module, actor.Value, null, 0) : 0;
            byte[] bytes = new byte[size];
            fixed (byte* p = bytes)
                if (size > 0)
                    Native.SaveSurface(Engine, Module, actor.Value, p, size);
            return bytes;
        }

        internal static bool MoveAgent(ActorID actor, Vector3 target)
        {
            float* t = stackalloc float[3] { target.x, target.y, target.z };
            return Engine != 0 && Native.MoveAgent(Engine, Module, actor.Value, t) != 0;
        }

        internal static void StopAgent(ActorID actor)
        {
            if (Engine != 0)
                Native.StopAgent(Engine, Module, actor.Value);
        }

        internal static AgentAbi AgentOf(ActorID actor)
        {
            AgentAbi info = default;
            if (Engine != 0)
                Native.GetAgent(Engine, Module, actor.Value, &info);
            return info;
        }

        internal static Vector3 V(float* p) => new(p[0], p[1], p[2]);

        private static Vector3[] Points(float[] floats)
        {
            Vector3[] points = new Vector3[floats.Length / 3];
            for (int i = 0; i < points.Length; i++)
                points[i] = new Vector3(floats[i * 3], floats[i * 3 + 1], floats[i * 3 + 2]);
            return points;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathAbi
        {
            public NavPathStatus Status;
            public int PointCount;
            public int LinkCount;
            public float Length;
            public float Cost;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HitAbi
        {
            public fixed float Point[3];
            public fixed float Normal[3];
            public float Distance;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TileAbi
        {
            public float* Triangles;
            public uint* Areas;
            public int TriangleCapacity;
            public int TriangleCount;
            public float* Edges;
            public int EdgeCapacity;
            public int EdgeCount;
            public fixed float Min[3];
            public fixed float Max[3];
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct AgentAbi
        {
            public NavAgentStatus Status;
            public uint IsOnLink;
            public fixed float Target[3];
            public fixed float Velocity[3];
            public float Distance;
        }

        private static partial class Native
        {
            private const string Library = "xgScriptNative";

            [LibraryImport(Library, EntryPoint = "XG_NavigationIsAvailable")]
            public static partial int IsAvailable(nint engine, uint moduleId);

            [LibraryImport(Library, EntryPoint = "XG_NavigationBackendName")]
            public static partial nint BackendName(nint engine, uint moduleId);

            [LibraryImport(Library, EntryPoint = "XG_NavigationSetSettings")]
            public static partial void SetSettings(nint engine, uint moduleId, NavigationSettings* settings);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetSettings")]
            public static partial void GetSettings(nint engine, uint moduleId, NavigationSettings* settings);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetInfo")]
            public static partial int GetInfo(nint engine, uint moduleId, uint navmesh, NavmeshInfo* info);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetVersion")]
            public static partial uint GetVersion(nint engine, uint moduleId, uint navmesh);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetTile")]
            public static partial int GetTile(nint engine, uint moduleId, uint navmesh, int index, TileAbi* tile);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetSurface")]
            public static partial uint GetSurface(nint engine, uint moduleId, ulong actor);

            [LibraryImport(Library, EntryPoint = "XG_NavigationBakeSurface")]
            public static partial int BakeSurface(nint engine, uint moduleId, ulong actor);

            [LibraryImport(Library, EntryPoint = "XG_NavigationCancelBake")]
            public static partial void CancelBake(nint engine, uint moduleId, uint navmesh);

            [LibraryImport(Library, EntryPoint = "XG_NavigationClearSurface")]
            public static partial void ClearSurface(nint engine, uint moduleId, ulong actor);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetSurfaceInputs")]
            public static partial int GetSurfaceInputs(nint engine, uint moduleId, ulong actor, NavigationInputs* inputs);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetBakedInputs")]
            public static partial int GetBakedInputs(nint engine, uint moduleId, ulong actor, NavigationInputs* inputs);

            [LibraryImport(Library, EntryPoint = "XG_NavigationSaveSurface")]
            public static partial ulong SaveSurface(nint engine, uint moduleId, ulong actor, byte* bytes, ulong capacity);

            [LibraryImport(Library, EntryPoint = "XG_NavigationFind")]
            public static partial uint Find(nint engine, uint moduleId, uint agentType, float* point, float maxDistance);

            [LibraryImport(Library, EntryPoint = "XG_NavigationSample")]
            public static partial int Sample(nint engine, uint moduleId, uint navmesh, float* point, float maxDistance, uint ignoredAreas, float* nearest);

            [LibraryImport(Library, EntryPoint = "XG_NavigationFindPath")]
            public static partial uint FindPath(nint engine, uint moduleId, uint navmesh, float* from, float* to, float maxDistance, uint ignoredAreas, float* points, int capacity, PathAbi* result);

            [LibraryImport(Library, EntryPoint = "XG_NavigationRaycast")]
            public static partial int Raycast(nint engine, uint moduleId, uint navmesh, float* from, float* to, float maxDistance, uint ignoredAreas, HitAbi* hit);

            [LibraryImport(Library, EntryPoint = "XG_NavigationMoveAgent")]
            public static partial int MoveAgent(nint engine, uint moduleId, ulong actor, float* target);

            [LibraryImport(Library, EntryPoint = "XG_NavigationStopAgent")]
            public static partial void StopAgent(nint engine, uint moduleId, ulong actor);

            [LibraryImport(Library, EntryPoint = "XG_NavigationGetAgent")]
            public static partial int GetAgent(nint engine, uint moduleId, ulong actor, AgentAbi* info);

            [LibraryImport(Library, EntryPoint = "XG_NavigationRebuild")]
            public static partial void Rebuild(nint engine, uint moduleId, float* min, float* max);

            [LibraryImport(Library, EntryPoint = "XG_NavigationPendingTiles")]
            public static partial int PendingTiles(nint engine, uint moduleId);

            [LibraryImport(Library, EntryPoint = "XG_NavigationResetPlay")]
            public static partial void ResetPlay(nint engine, uint moduleId);
        }
    }
}
