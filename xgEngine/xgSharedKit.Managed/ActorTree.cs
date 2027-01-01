// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace xg
{
    // Read access to the engine's actor hierarchy (the root SceneGraph), covering actors from every module.
    // Ids can disappear between frames; GetName returns an empty string for destroyed actors.
    public static unsafe partial class ActorTree
    {
        private const string HiddenKey = "xge.hiddenRoots";
        [ThreadStatic] private static ulong[]? _buffer;

        public static void GetRoots(List<ActorID> result)
        {
            result.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            ulong[] buffer = Buffer(64);
            int count;
            fixed (ulong* p = buffer)
                count = XG_ActorGetRoots(engine, p, buffer.Length, ScriptRuntime.ModuleID);
            if (count > buffer.Length)
            {
                buffer = Buffer(count);
                fixed (ulong* p = buffer)
                    count = Math.Min(XG_ActorGetRoots(engine, p, buffer.Length, ScriptRuntime.ModuleID), buffer.Length);
            }
            Append(result, buffer, count);
            if (AppContext.GetData(HiddenKey) is HashSet<ulong> { Count: > 0 } hidden)
                result.RemoveAll(id => hidden.Contains(id.Value));
        }

        // Leaves a root out of GetRoots in every module, so no list of the scene shows it (the editor's temporary actors).
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void SetHiddenRoot(ActorID root, bool on)
        {
            if (AppContext.GetData(HiddenKey) is not HashSet<ulong> hidden)
                AppContext.SetData(HiddenKey, hidden = new HashSet<ulong>());
            if (on)
                hidden.Add(root.Value);
            else
                hidden.Remove(root.Value);
        }

        public static void GetChildren(ActorID id, List<ActorID> result)
        {
            result.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            ulong[] buffer = Buffer(16);
            int count;
            fixed (ulong* p = buffer)
                count = XG_ActorGetChildren(engine, id, p, buffer.Length, ScriptRuntime.ModuleID);
            if (count > buffer.Length)
            {
                buffer = Buffer(count);
                fixed (ulong* p = buffer)
                    count = Math.Min(XG_ActorGetChildren(engine, id, p, buffer.Length, ScriptRuntime.ModuleID), buffer.Length);
            }
            Append(result, buffer, count);
        }

        public static int ChildCount(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine == 0 ? 0 : XG_ActorGetChildren(engine, id, null, 0, ScriptRuntime.ModuleID);
        }

        // Changes with every actor added, destroyed, reparented, renamed or (de)activated in any module, so what was read
        // from the tree can be kept until then.
        public static ulong Version
        {
            get
            {
                nint engine = ScriptRuntime.EnginePtr;
                return engine == 0 ? 0 : XG_ActorGetTreeVersion(engine, ScriptRuntime.ModuleID);
            }
        }

        // Returns null when the actor has no parent or does not exist.
        public static ActorID? GetParent(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            ulong parent = engine == 0 ? 0 : XG_ActorGetParent(engine, id, ScriptRuntime.ModuleID);
            return parent == 0 ? null : new ActorID(parent);
        }

        // parent null makes the actor a root. Returns false for unknown ids or a parent inside the actor's own subtree.
        public static bool SetParent(ActorID child, ActorID? parent) => SetParent(child, parent, true);

        // keepWorld keeps the child's world pose when it has a transform.
        public static bool SetParent(ActorID child, ActorID? parent, bool keepWorld)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine != 0 && XG_ActorSetParentEx(engine, child, parent?.Value ?? 0, keepWorld ? (byte)1 : (byte)0, ScriptRuntime.ModuleID) != 0;
        }

        // An actor's own active flag; an actor is active in the hierarchy when it and every ancestor are active. Inactive
        // actors' components don't update, draw or simulate. Returns false for unknown ids.
        public static bool SetActive(ActorID id, bool active)
        {
            ScriptThread.CheckChange("ActorTree.SetActive");
            nint engine = ScriptRuntime.EnginePtr;
            return engine != 0 && XG_ActorSetActive(engine, id, active ? (byte)1 : (byte)0, ScriptRuntime.ModuleID) != 0;
        }

        public static bool IsActiveSelf(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine == 0 || XG_ActorIsActiveSelf(engine, id, ScriptRuntime.ModuleID) != 0;
        }

        public static bool IsActiveInHierarchy(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine == 0 || XG_ActorIsActiveInHierarchy(engine, id, ScriptRuntime.ModuleID) != 0;
        }

        public const uint LayerCount = 32;

        // The traits a caller can set, and the ones that are saved: all but those the engine or the editor (Prefab) keeps.
        public const NodeTraits Settable = ~(NodeTraits.Inactive | NodeTraits.InactiveInHierarchy | NodeTraits.HasTransform | NodeTraits.Prefab);

        // An actor's own traits; children don't inherit them. Active is two of the bits, changed with SetActive.
        public static NodeTraits GetTraits(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine == 0 ? NodeTraits.None : (NodeTraits)XG_ActorGetTraits(engine, id, ScriptRuntime.ModuleID);
        }

        // Writes an actor's traits and layer to its saved JSON: "traits" (the bits) and "layer", each only when set.
        public static void WriteTraits(JsonObject json, NodeTraits traits, uint layer)
        {
            if ((traits & Settable) != 0)
                json["traits"] = (uint)(traits & Settable);
            if (layer != 0)
                json["layer"] = layer;
        }

        // Without a "layer", the actor is on the one its collider was saved with: files from before layers moved to the actor.
        public static (NodeTraits Traits, uint Layer) ReadTraits(JsonObject json) =>
            (Number(json["traits"]) is uint bits ? (NodeTraits)bits & Settable : NodeTraits.None,
                json["layer"] is { } saved ? Number(saved) is uint layer && layer < LayerCount ? layer : 0 : ColliderLayer(json["components"]));

        private static uint? Number(JsonNode? node) => node is not JsonValue value ? null
            : value.TryGetValue(out uint number) ? number : value.TryGetValue(out int signed) && signed >= 0 ? (uint)signed : null;

        private static uint ColliderLayer(JsonNode? components)
        {
            uint found = 0;
            foreach (JsonNode? component in components as JsonArray ?? [])
                if (component is JsonObject entry && entry["type"] is JsonValue type && type.TryGetValue(out string? key)
                    && IsCollider(key, out bool shape) && entry["data"] is JsonArray { Count: > 0 } data)
                {
                    uint layer = SavedLayer((data[0] as JsonObject)?["Layer"]) ?? 0;
                    if (shape)
                        return layer;
                    found = layer;
                }
            return found;
        }

        // True for the saved type of a Collider Shape or a Collider Mesh.
        public static bool IsCollider(string type, out bool shape)
        {
            string name = type.Split(',')[0];
            shape = name == "xg.ColliderShape";
            return shape || name == "xg.ColliderMesh";
        }

        // A saved layer, {"type", "value"} (a collider's field) or a bare number; null when it is neither or no layer.
        public static uint? SavedLayer(JsonNode? field) =>
            Number(field is JsonObject wrapped ? wrapped["value"] : field) is uint layer && layer < LayerCount ? layer : null;

        // Gives an actor exactly these traits and this layer.
        public static void RestoreTraits(ActorID id, NodeTraits traits, uint layer)
        {
            if ((GetTraits(id) & Settable) != (traits & Settable))
                SetTraits(id, Settable, traits);
            if (GetLayer(id) != layer)
                SetLayer(id, layer);
        }

        // Gives the bits of mask the values in traits. False for unknown actors.
        public static bool SetTraits(ActorID id, NodeTraits mask, NodeTraits traits)
        {
            ScriptThread.CheckChange("ActorTree.SetTraits");
            nint engine = ScriptRuntime.EnginePtr;
            return engine != 0 && XG_ActorSetTraits(engine, id, (uint)mask, (uint)traits, ScriptRuntime.ModuleID) != 0;
        }

        // The one layer an actor is on, 0 to 31.
        public static uint GetLayer(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            return engine == 0 ? 0 : XG_ActorGetLayer(engine, id, ScriptRuntime.ModuleID);
        }

        // False for unknown actors and layers.
        public static bool SetLayer(ActorID id, uint layer)
        {
            ScriptThread.CheckChange("ActorTree.SetLayer");
            nint engine = ScriptRuntime.EnginePtr;
            return engine != 0 && XG_ActorSetLayer(engine, id, layer, ScriptRuntime.ModuleID) != 0;
        }

        public static string GetName(ActorID id)
        {
            nint engine = ScriptRuntime.EnginePtr;
            nint name = engine == 0 ? 0 : Actor.ActorUtils.XG_GetActorName(engine, id, ScriptRuntime.ModuleID);
            return Marshal.PtrToStringUTF8(name) ?? string.Empty;
        }

        // Live component objects of an actor from every module in this .NET runtime: all CoreCLR modules (they share one),
        // or this module only in NativeAOT. That includes other modules' components. Their types may come from another load context, so compare them by name, not identity.
        public static void GetComponents(ActorID id, List<object> result)
        {
            result.Clear();
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return;
            if (Transform.Exists(id))
                result.Add(Transform.Of(id));
            int kind = ActorRegistry.RuntimeKind(ScriptRuntime.ModuleID);
            nint* handles = stackalloc nint[64];
            int count = XG_ActorGetComponentHandles(engine, id, kind, handles, 64);
            if (count > 64)
            {
                nint[] large = new nint[count];
                fixed (nint* p = large)
                {
                    count = Math.Min(XG_ActorGetComponentHandles(engine, id, kind, p, count), count);
                    Resolve(p, count, result);
                }
                return;
            }
            Resolve(handles, count, result);
        }

        // Adds a component of type to the actor, through whichever CoreCLR module owns the actor or defines the type (types
        // may come from any load context). Returns false when no module could add it; errors are logged by the module.
        public static bool AddComponent(ActorID id, Type type)
        {
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0)
                return false;
            if (type == typeof(Transform) || type.FullName == typeof(Transform).FullName)
                return Transform.Exists(id) || Transform.Add(id);
            string key = $"{type.FullName}, {type.Assembly.GetName().Name}";
            return XG_ActorAddComponent(engine, id, key, ActorRegistry.RuntimeKind(ScriptRuntime.ModuleID)) == 1;
        }

        // Adds a component by its type key ("Full.Name, Assembly"), through the module that owns the actor or defines the
        // type. Returns false when no module could add it.
        public static bool AddComponent(ActorID id, string typeKey)
        {
            nint engine = ScriptRuntime.EnginePtr;
            if (engine == 0 || string.IsNullOrEmpty(typeKey))
                return false;
            return XG_ActorAddComponent(engine, id, typeKey, ActorRegistry.RuntimeKind(ScriptRuntime.ModuleID)) == 1;
        }

        private static void Resolve(nint* handles, int count, List<object> result)
        {
            for (int i = 0; i < count; ++i)
            {
                object? target = GCHandle.FromIntPtr(handles[i]).Target;
                if (target is not null)
                    result.Add(target);
            }
        }

        private static ulong[] Buffer(int size)
        {
            if (_buffer is null || _buffer.Length < size)
                _buffer = new ulong[Math.Max(size, _buffer is null ? 64 : _buffer.Length * 2)];
            return _buffer;
        }

        private static void Append(List<ActorID> result, ulong[] buffer, int count)
        {
            for (int i = 0; i < count; ++i)
                result.Add(new ActorID(buffer[i]));
        }

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetRoots")]
        private static partial int XG_ActorGetRoots(nint engine, ulong* output, int capacity, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetChildren")]
        private static partial int XG_ActorGetChildren(nint engine, ulong id, ulong* output, int capacity, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetTreeVersion")]
        private static partial ulong XG_ActorGetTreeVersion(nint engine, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetParent")]
        private static partial ulong XG_ActorGetParent(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorAddComponent", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int XG_ActorAddComponent(nint engine, ulong id, string typeKey, int runtimeKind);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetComponentHandles")]
        private static partial int XG_ActorGetComponentHandles(nint engine, ulong id, int runtimeKind, nint* output, int capacity);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorSetParentEx")]
        private static partial byte XG_ActorSetParentEx(nint engine, ulong child, ulong parent, byte keepWorld, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorSetTraits")]
        private static partial byte XG_ActorSetTraits(nint engine, ulong id, uint mask, uint traits, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetTraits")]
        private static partial uint XG_ActorGetTraits(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorSetLayer")]
        private static partial byte XG_ActorSetLayer(nint engine, ulong id, uint layer, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorGetLayer")]
        private static partial uint XG_ActorGetLayer(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorSetActive")]
        private static partial byte XG_ActorSetActive(nint engine, ulong id, byte active, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorIsActiveSelf")]
        private static partial byte XG_ActorIsActiveSelf(nint engine, ulong id, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorIsActiveInHierarchy")]
        private static partial byte XG_ActorIsActiveInHierarchy(nint engine, ulong id, uint moduleId);
    }
}
