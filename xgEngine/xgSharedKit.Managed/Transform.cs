// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    // The fields are generated from xgTransforms.h (Generated/xgTransforms.generated.cs).
    public partial struct TransformData
    {
        public static TransformData Identity => new() { RotationW = 1, ScaleX = 1, ScaleY = 1, ScaleZ = 1 };

        public Vector3 Position
        {
            readonly get => new(PositionX, PositionY, PositionZ);
            set { PositionX = value.x; PositionY = value.y; PositionZ = value.z; }
        }

        public Quaternion Rotation
        {
            readonly get => new(RotationX, RotationY, RotationZ, RotationW);
            set { RotationX = value.x; RotationY = value.y; RotationZ = value.z; RotationW = value.w; }
        }

        public Vector3 Scale
        {
            readonly get => new(ScaleX, ScaleY, ScaleZ);
            set { ScaleX = value.x; ScaleY = value.y; ScaleZ = value.z; }
        }
    }

    // An actor's native transform (xg::TransformSystem). The proxy holds only the actor id: every access reads or writes
    // the native store, so all modules see the same values. Accessing an actor without a transform throws.
    [ComponentIcon("Transform")]
    public sealed unsafe partial class Transform : IComponent, IEquatable<Transform>
    {
        public ActorID ActorID { get; }

        internal Transform(ActorID id) => ActorID = id;

        // A proxy for any actor (including other modules' actors); check IsValid before use.
        public static Transform Of(ActorID id) => new(id);

        public static bool Exists(ActorID id) => ReadPtr != 0 && XG_TransformHas(ReadPtr, id, ScriptRuntime.ModuleID) != 0;

        public bool IsValid => Exists(ActorID);

        // Data updates may read local transforms on workers.
        private static nint ReadPtr => ScriptThread.Current is { IsData: true } ? ScriptRuntime._enginePtr : ScriptRuntime.EnginePtr;

        public TransformData Local
        {
            get { TransformData t; Check(XG_TransformGetLocal(ReadPtr, ActorID, &t, ScriptRuntime.ModuleID)); return t; }
            set { ScriptThread.CheckMain("Transform.Local"); Check(XG_TransformSetLocal(ScriptRuntime.EnginePtr, ActorID, &value, ScriptRuntime.ModuleID)); }
        }

        public TransformData World
        {
            get { ScriptThread.CheckMain("Transform.World"); TransformData t; Check(XG_TransformGetWorld(ScriptRuntime.EnginePtr, ActorID, &t, ScriptRuntime.ModuleID)); return t; }
            set { ScriptThread.CheckMain("Transform.World"); Check(XG_TransformSetWorld(ScriptRuntime.EnginePtr, ActorID, &value, ScriptRuntime.ModuleID)); }
        }

        public Vector3 LocalPosition
        {
            get => Local.Position;
            set { TransformData t = Local; t.Position = value; Local = t; }
        }

        public Quaternion LocalRotation
        {
            get => Local.Rotation;
            set { TransformData t = Local; t.Rotation = value; Local = t; }
        }

        public Vector3 LocalScale
        {
            get => Local.Scale;
            set { TransformData t = Local; t.Scale = value; Local = t; }
        }

        public Vector3 Position
        {
            get => World.Position;
            set { TransformData t = World; t.Position = value; World = t; }
        }

        public Quaternion Rotation
        {
            get => World.Rotation;
            set { TransformData t = World; t.Rotation = value; World = t; }
        }

        // Euler angles in degrees (x = pitch, y = yaw, z = roll; roll, then pitch, then yaw).
        public Vector3 LocalEulerAngles
        {
            get => ToEuler(LocalRotation);
            set => LocalRotation = FromEuler(value);
        }

        // Row-major for row vectors (v * M).
        public Matrix4x4 LocalToWorld
        {
            get { Matrix4x4 m; Check(XG_TransformGetWorldMatrix(ScriptRuntime.EnginePtr, ActorID, (float*)&m, ScriptRuntime.ModuleID)); return m; }
        }

        public void GetLocal(out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            TransformData t = Local;
            position = t.Position;
            rotation = t.Rotation;
            scale = t.Scale;
        }

        public void SetLocal(Vector3 position, Quaternion rotation, Vector3 scale)
        {
            Local = new TransformData { Position = position, Rotation = rotation, Scale = scale };
        }

        // The nearest ancestor that has a transform, or null.
        public Transform? Parent
        {
            get
            {
                for (ActorID? id = ActorTree.GetParent(ActorID); id is ActorID parent; id = ActorTree.GetParent(parent))
                {
                    if (Exists(parent))
                        return new Transform(parent);
                }
                return null;
            }
        }

        // Reparents the actor in the hierarchy; keepWorld keeps its world pose.
        public bool SetParent(Transform? parent, bool keepWorld = true) => ActorTree.SetParent(ActorID, parent?.ActorID, keepWorld);

        public static int GetLocals(ReadOnlySpan<ActorID> actors, Span<TransformData> output)
        {
            if (output.Length < actors.Length)
                throw new ArgumentException("output is shorter than actors", nameof(output));
            fixed (ActorID* ids = actors)
            fixed (TransformData* o = output)
                return XG_TransformGetLocals(ScriptRuntime.EnginePtr, (ulong*)ids, actors.Length, o, ScriptRuntime.ModuleID);
        }

        public static int SetLocals(ReadOnlySpan<ActorID> actors, ReadOnlySpan<TransformData> values)
        {
            if (values.Length < actors.Length)
                throw new ArgumentException("values is shorter than actors", nameof(values));
            fixed (ActorID* ids = actors)
            fixed (TransformData* v = values)
                return XG_TransformSetLocals(ScriptRuntime.EnginePtr, (ulong*)ids, actors.Length, v, ScriptRuntime.ModuleID);
        }

        public static int GetWorlds(ReadOnlySpan<ActorID> actors, Span<TransformData> output)
        {
            if (output.Length < actors.Length)
                throw new ArgumentException("output is shorter than actors", nameof(output));
            fixed (ActorID* ids = actors)
            fixed (TransformData* o = output)
                return XG_TransformGetWorlds(ScriptRuntime.EnginePtr, (ulong*)ids, actors.Length, o, ScriptRuntime.ModuleID);
        }

        public static int SetWorlds(ReadOnlySpan<ActorID> actors, ReadOnlySpan<TransformData> values)
        {
            if (values.Length < actors.Length)
                throw new ArgumentException("values is shorter than actors", nameof(values));
            fixed (ActorID* ids = actors)
            fixed (TransformData* v = values)
                return XG_TransformSetWorlds(ScriptRuntime.EnginePtr, (ulong*)ids, actors.Length, v, ScriptRuntime.ModuleID);
        }

        public static ulong CurrentVersion => ScriptRuntime.EnginePtr == 0 ? 0 : XG_TransformGetVersion(ScriptRuntime.EnginePtr, ScriptRuntime.ModuleID);

        // Actors whose transform changed after since (see CurrentVersion).
        public static void CollectChanged(ulong since, List<ActorID> result)
        {
            result.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            int count = XG_TransformCollectChanged(engine, since, null, 0, ScriptRuntime.ModuleID);
            if (count == 0)
                return;
            ulong[] ids = new ulong[count];
            fixed (ulong* p = ids)
                count = Math.Min(XG_TransformCollectChanged(engine, since, p, count, ScriptRuntime.ModuleID), count);
            for (int i = 0; i < count; i++)
                result.Add(new ActorID(ids[i]));
        }

        // Every actor that has a transform (any module).
        public static void GetActors(List<ActorID> result)
        {
            result.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            int count = XG_TransformGetActors(engine, null, 0, ScriptRuntime.ModuleID);
            if (count == 0)
                return;
            ulong[] ids = new ulong[count];
            fixed (ulong* p = ids)
                count = Math.Min(XG_TransformGetActors(engine, p, count, ScriptRuntime.ModuleID), count);
            for (int i = 0; i < count; i++)
                result.Add(new ActorID(ids[i]));
        }

        // Quaternion from Euler degrees (x = pitch, y = yaw, z = roll), the convention of XMQuaternionRotationRollPitchYaw.
        public static Quaternion FromEuler(Vector3 degrees) => Quaternion.Euler(degrees);

        public static Vector3 ToEuler(Quaternion q)
        {
            Vector3 e = q.ToEuler() * MathX.Rad2Deg;
            static float Clean(float v) => MathF.Abs(v) < 1e-4f ? 0.0f : v;
            return new Vector3(Clean(e.x), Clean(e.y), Clean(e.z));
        }

        // Local poses of every actor that has a transform; Restore puts them back (play mode).
        public sealed class Snapshot
        {
            private readonly ActorID[] _actors;
            private readonly TransformData[] _locals;

            private Snapshot(ActorID[] actors, TransformData[] locals)
            {
                _actors = actors;
                _locals = locals;
            }

            public int Count => _actors.Length;

            public static Snapshot Capture()
            {
                List<ActorID> actors = new();
                GetActors(actors);
                ActorID[] ids = actors.ToArray();
                TransformData[] locals = new TransformData[ids.Length];
                GetLocals(ids, locals);
                return new Snapshot(ids, locals);
            }

            // Re-adds transforms removed since the capture, restores the local poses and removes transforms added since.
            // Actors destroyed meanwhile are skipped.
            public (int Restored, int Readded, int Removed) Restore()
            {
                HashSet<ulong> captured = new();
                int readded = 0;
                foreach (ActorID id in _actors)
                {
                    captured.Add(id);
                    if (!Exists(id) && ActorTree.GetName(id).Length > 0 && Add(id))
                        readded++;
                }
                int restored = SetLocals(_actors, _locals);
                List<ActorID> current = new();
                GetActors(current);
                int removed = 0;
                foreach (ActorID id in current)
                    if (!captured.Contains(id) && Remove(id))
                        removed++;
                return (restored, readded, removed);
            }
        }

        internal static bool Add(ActorID id) => ScriptRuntime.EnginePtr != 0 && XG_TransformAdd(ScriptRuntime.EnginePtr, id, ScriptRuntime.ModuleID) != 0;
        internal static bool Remove(ActorID id) => ScriptRuntime.EnginePtr != 0 && XG_TransformRemove(ScriptRuntime.EnginePtr, id, ScriptRuntime.ModuleID) != 0;

        public bool Equals(Transform? other) => other is not null && (ulong)other.ActorID == (ulong)ActorID;
        public override bool Equals(object? obj) => obj is Transform other && Equals(other);
        public override int GetHashCode() => ActorID.GetHashCode();
        public override string ToString() => $"Transform({(ulong)ActorID})";

        private void Check(byte ok)
        {
            if (ok == 0)
                throw new InvalidOperationException($"Actor {(ulong)ActorID} has no Transform.");
        }

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformAdd")]
        private static partial byte XG_TransformAdd(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformRemove")]
        private static partial byte XG_TransformRemove(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformHas")]
        private static partial byte XG_TransformHas(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetLocal")]
        private static partial byte XG_TransformGetLocal(nint engine, ulong id, TransformData* output, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformSetLocal")]
        private static partial byte XG_TransformSetLocal(nint engine, ulong id, TransformData* value, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetWorld")]
        private static partial byte XG_TransformGetWorld(nint engine, ulong id, TransformData* output, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformSetWorld")]
        private static partial byte XG_TransformSetWorld(nint engine, ulong id, TransformData* value, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetWorldMatrix")]
        private static partial byte XG_TransformGetWorldMatrix(nint engine, ulong id, float* output, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetLocals")]
        private static partial int XG_TransformGetLocals(nint engine, ulong* ids, int count, TransformData* output, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformSetLocals")]
        private static partial int XG_TransformSetLocals(nint engine, ulong* ids, int count, TransformData* values, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetWorlds")]
        private static partial int XG_TransformGetWorlds(nint engine, ulong* ids, int count, TransformData* output, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformSetWorlds")]
        private static partial int XG_TransformSetWorlds(nint engine, ulong* ids, int count, TransformData* values, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetVersion")]
        private static partial ulong XG_TransformGetVersion(nint engine, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformGetActors")]
        private static partial int XG_TransformGetActors(nint engine, ulong* output, int capacity, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_TransformCollectChanged")]
        private static partial int XG_TransformCollectChanged(nint engine, ulong since, ulong* output, int capacity, uint moduleId);
    }
}
