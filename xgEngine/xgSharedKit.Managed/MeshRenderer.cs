// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    // A reference to an asset by its GUID (the asset's .xmd GUID; zero = none). Blittable, so it can live in component
    // data and survives hot reload and Play/Stop. The editor draws it as an asset picker.
    [StructLayout(LayoutKind.Sequential)]
    public struct AssetReference : IEquatable<AssetReference>
    {
        public ResourceGUID Guid;

        public AssetReference(ResourceGUID guid) => Guid = guid;

        public bool IsNone => Guid.IsZero;

        // From 32 hex digits (an .xmd GUID); empty or invalid text gives None.
        public static AssetReference FromText(string? text) =>
            ResourceID.TryParse(text, out ResourceID id) ? new AssetReference(id.File) : default;

        public bool Equals(AssetReference other) => Guid.Equals(other.Guid);
        public override bool Equals(object? obj) => obj is AssetReference other && Equals(other);
        public override int GetHashCode() => Guid.GetHashCode();
        public override string ToString() => IsNone ? string.Empty : Guid.ToString();
    }

    // The fields, MeshRendererFlags and MeshRendererSubmeshFlags are generated from xgMeshRenderer.h
    // (Generated/xgMeshRenderer.generated.cs).
    public partial struct MeshRendererSubmesh
    {
        public readonly bool Hidden => (Flags & MeshRendererSubmeshFlags.Hidden) != 0;
    }

    // Submesh0..7 (the first SubmeshCount are used) set a material per submesh or hide it; other submeshes draw with
    // Material.
    public partial struct MeshRendererData : ISerializedFieldFilter
    {
        public const int MaxSubmeshes = 8;

        // Saves only the used submesh slots (Submesh0 up to SubmeshCount).
        public readonly bool WritesField(string name) =>
            !(name.Length == 8 && name.StartsWith("Submesh", StringComparison.Ordinal) && name[7] - '0' is int index && index >= 0 && index < MaxSubmeshes
                && index >= SubmeshCount);

        public MeshRendererSubmesh GetSubmesh(int index) => Entry(ref this, index);

        public void SetSubmesh(int index, MeshRendererSubmesh value) => Entry(ref this, index) = value;

        // The entry index of a submesh item GUID among the first SubmeshCount, or -1.
        public readonly int FindSubmesh(ResourceGUID submesh)
        {
            MeshRendererData copy = this;
            for (int i = 0; i < Math.Min((int)SubmeshCount, MaxSubmeshes); i++)
                if (Entry(ref copy, i).Submesh.Equals(submesh))
                    return i;
            return -1;
        }

        // The submesh's entry, adding one (drawn, with Material) when it has none; -1 when all entries are used.
        public int EnsureSubmesh(ResourceGUID submesh)
        {
            int index = FindSubmesh(submesh);
            if (index >= 0 || SubmeshCount >= MaxSubmeshes)
                return index;
            index = (int)SubmeshCount++;
            Entry(ref this, index) = new MeshRendererSubmesh { Submesh = submesh, Material = Material };
            return index;
        }

        public void ClearSubmeshes()
        {
            for (int i = 0; i < MaxSubmeshes; i++)
                Entry(ref this, i) = default;
            SubmeshCount = 0;
        }

        private static ref MeshRendererSubmesh Entry(ref MeshRendererData data, int index)
        {
            if ((uint)index >= MaxSubmeshes)
                throw new ArgumentOutOfRangeException(nameof(index));
            return ref System.Runtime.CompilerServices.Unsafe.Add(ref data.Submesh0, index);
        }
    }

    // Draws an imported model with a material in every render view (edit mode too). The engine's mesh render system
    // reads the data, so a MeshRenderer works the same from any module.
    [ComponentIcon("Mesh", Color = "#4FA3D9")]
    [RequireComponent(typeof(Transform))]
    public sealed partial class MeshRenderer : ComponentDataSet<MeshRendererData>
    {
        public AssetReference Model
        {
            get => Data1.Model;
            set => Data1.Model = value;
        }

        public AssetReference Material
        {
            get => Data1.Material;
            set => Data1.Material = value;
        }

        // A submesh's material (None = the default material) and visibility; submeshes without an entry use Material.
        public AssetReference SubmeshMaterial(ResourceGUID submesh)
        {
            int index = Data1.FindSubmesh(submesh);
            return index >= 0 ? Data1.GetSubmesh(index).Material : Data1.Material;
        }

        public bool SetSubmeshMaterial(ResourceGUID submesh, AssetReference material)
        {
            int index = Data1.EnsureSubmesh(submesh);
            if (index < 0)
                return false;
            MeshRendererSubmesh entry = Data1.GetSubmesh(index);
            entry.Material = material;
            Data1.SetSubmesh(index, entry);
            return true;
        }

        public bool SetSubmeshVisible(ResourceGUID submesh, bool visible)
        {
            int index = Data1.EnsureSubmesh(submesh);
            if (index < 0)
                return false;
            MeshRendererSubmesh entry = Data1.GetSubmesh(index);
            entry.Flags = visible ? entry.Flags & ~MeshRendererSubmeshFlags.Hidden : entry.Flags | MeshRendererSubmeshFlags.Hidden;
            Data1.SetSubmesh(index, entry);
            return true;
        }

        public bool Hidden
        {
            get => (Data1.Flags & MeshRendererFlags.Hidden) != 0;
            set => Data1.Flags = value ? Data1.Flags | MeshRendererFlags.Hidden : Data1.Flags & ~MeshRendererFlags.Hidden;
        }

        // Draws handed to the renderer last frame by the mesh render system, and how many had their material resolved.
        public static int DrawCount(out int materialDraws)
        {
            materialDraws = 0;
            return ScriptRuntime._enginePtr == 0 ? 0 : Native.Stats(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, out materialDraws);
        }

        // Replaces the actors hidden in the editor: their mesh and object draws are skipped by the Scene view only.
        public static unsafe void SetEditorHidden(ReadOnlySpan<ulong> actors)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            fixed (ulong* p = actors)
                Native.SetEditorHidden(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, p, (uint)actors.Length);
        }

        // Replaces the actors selected in the editor: their mesh and object draws are what the selection outline draws.
        public static unsafe void SetEditorSelected(ReadOnlySpan<ulong> actors)
        {
            if (ScriptRuntime._enginePtr == 0)
                return;
            fixed (ulong* p = actors)
                Native.SetEditorSelected(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, p, (uint)actors.Length);
        }

        // The actors that own slots of the scene's draws, by a mesh renderer or an object (0 for a slot without one).
        public static unsafe void GetDrawOwners(ReadOnlySpan<uint> slots, Span<ulong> actors)
        {
            actors.Clear();
            if (ScriptRuntime._enginePtr == 0)
                return;
            fixed (uint* s = slots)
            fixed (ulong* a = actors)
                Native.DrawOwners(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, s, a, (uint)Math.Min(slots.Length, actors.Length));
        }

        // Editor preview of an unsaved material: the actor's parts drawing this material draw rendererMaterial instead
        // (0 removes the override).
        public static unsafe void SetEditorMaterialOverride(ActorID actor, ResourceGUID material, ulong rendererMaterial)
        {
            if (ScriptRuntime._enginePtr != 0)
                Native.SetEditorOverride(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, actor, &material, rendererMaterial);
        }

        private static partial class Native
        {
            [LibraryImport("xgScriptNative", EntryPoint = "XG_MeshRenderSetEditorOverride")]
            public static unsafe partial void SetEditorOverride(nint engine, uint moduleId, ulong actor, ResourceGUID* material, ulong rendererMaterial);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_SceneDrawOwners")]
            public static unsafe partial void DrawOwners(nint engine, uint moduleId, uint* slots, ulong* actors, uint count);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_MeshRenderStats")]
            public static partial int Stats(nint engine, uint moduleId, out int materialDraws);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_MeshRenderSetEditorHidden")]
            public static unsafe partial void SetEditorHidden(nint engine, uint moduleId, ulong* actors, uint count);

            [LibraryImport("xgScriptNative", EntryPoint = "XG_MeshRenderSetEditorSelected")]
            public static unsafe partial void SetEditorSelected(nint engine, uint moduleId, ulong* actors, uint count);
        }
    }
}
