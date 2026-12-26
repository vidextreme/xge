// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using xg.math;

namespace xg
{
    // One archetype simulated on its own in a private physics world (the Archetype Editor's Simulate). Objects are
    // numbered as in the built .xdo; world matrices are 16 floats. Editor use; main thread only.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed unsafe partial class ArchetypeSimulation : IDisposable
    {
        private uint _id;

        private ArchetypeSimulation(uint id) => _id = id;

        // Null without a physics backend.
        public static ArchetypeSimulation? Create()
        {
            uint id = ScriptRuntime._enginePtr == 0 ? 0 : Native.Create(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID);
            return id == 0 ? null : new ArchetypeSimulation(id);
        }

        // Plays a built .xdo. On a later call the bodies keep the poses and speeds they have, by Object. Call SetGround after.
        public bool SetArchetype(ReadOnlySpan<byte> data)
        {
            fixed (byte* p = data)
                return Native.SetArchetype(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, p, (ulong)data.Length) != 0;
        }

        // A floor with its top at height.
        public void SetGround(bool on, float height) => Native.SetGround(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, on ? 1 : 0, height);

        // The actors that stand for the placed actor and for each Object (0 = none).
        public void SetActors(ulong root, ReadOnlySpan<ulong> objects)
        {
            fixed (ulong* p = objects)
                Native.SetActors(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, root, p, objects.Length);
        }

        // Moves the Kinematic body an Object stands for by the end of a step of dt seconds (0 = at once). False when a script can't move it.
        public bool SetObject(int index, ReadOnlySpan<float> world, float dt)
        {
            fixed (float* p = world)
                return world.Length >= 16 && Native.SetObject(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, index, p, dt) != 0;
        }

        public void Step(float dt) => Native.Step(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, dt);

        public bool GetObject(int index, Span<float> world)
        {
            fixed (float* p = world)
                return world.Length >= 16 && Native.GetObject(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, index, p) != 0;
        }

        // Takes hold of the Dynamic body a ray hits first: its Object and the point, -1 for none.
        public int Grab(Vector3 origin, Vector3 ray, out Vector3 point)
        {
            float* o = stackalloc float[3] { origin.x, origin.y, origin.z };
            float* r = stackalloc float[3] { ray.x, ray.y, ray.z };
            float* p = stackalloc float[3];
            int index = Native.Grab(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, o, r, p);
            point = new Vector3(p[0], p[1], p[2]);
            return index;
        }

        public void MoveGrab(Vector3 target)
        {
            float* t = stackalloc float[3] { target.x, target.y, target.z };
            Native.MoveGrab(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, t);
        }

        public void Release() => Native.MoveGrab(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id, null);

        public void Dispose()
        {
            if (_id != 0 && ScriptRuntime._enginePtr != 0)
                Native.Destroy(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, _id);
            _id = 0;
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationCreate")]
            internal static partial uint Create(nint engine, uint moduleId);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationDestroy")]
            internal static partial void Destroy(nint engine, uint moduleId, uint simulation);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationSetArchetype")]
            internal static partial int SetArchetype(nint engine, uint moduleId, uint simulation, byte* data, ulong size);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationSetGround")]
            internal static partial void SetGround(nint engine, uint moduleId, uint simulation, int on, float height);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationSetActors")]
            internal static partial void SetActors(nint engine, uint moduleId, uint simulation, ulong root, ulong* objects, int count);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationSetObject")]
            internal static partial int SetObject(nint engine, uint moduleId, uint simulation, int index, float* world, float dt);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationStep")]
            internal static partial void Step(nint engine, uint moduleId, uint simulation, float dt);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationGetObject")]
            internal static partial int GetObject(nint engine, uint moduleId, uint simulation, int index, float* world);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationGrab")]
            internal static partial int Grab(nint engine, uint moduleId, uint simulation, float* origin, float* ray, float* point);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SimulationMoveGrab")]
            internal static partial void MoveGrab(nint engine, uint moduleId, uint simulation, float* target);
        }
    }
}
