// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg.math;

namespace xg
{
    // A tree of actors to spawn: names, parents, local transforms and components with their field and data values.
    // Get one from a prefab asset (Load: the .xcf built flattened into <guid>.xdf, with its base, variants and nested
    // prefabs already resolved) or from live actors (Capture: a snapshot of their values at that moment). Spawn creates
    // the actors in the calling module; references between the captured actors point at the new copies, references to
    // other actors stay as they are, and self references follow each copy. Spawned actors keep no link to the prefab.
    // Built scenes are prefabs with several roots (SceneLoader spawns them all).
    public sealed partial class Prefab
    {
        public const string Extension = "xdf";
        public const int LayoutVersion = 1;

        private static readonly Dictionary<ResourceGUID, Prefab> _loaded = new();
        private static readonly Dictionary<ResourceGUID, List<Operation<Prefab>>> _loading = new();
        private static readonly uint _item = Tag("ITEM");
        private static readonly uint _header = Tag("SCHD");
        private static readonly uint _actors = Tag("SCAC");
        private static readonly uint _settings = Tag("SCST");
        private static readonly uint _dispatch = Tag("SCDG");

        private sealed class Node
        {
            public string Name = "Actor";
            public int Parent = -1;
            public bool Active = true;
            public NodeTraits Traits;
            public uint Layer;
            public bool HasTransform;
            public TransformData Local = TransformData.Identity;
            public Part[] Parts = Array.Empty<Part>();
        }

        private sealed class Part
        {
            public string Key = string.Empty;
            public JsonObject? Fields;
            public JsonObject?[] Data = Array.Empty<JsonObject?>();
            public bool HasRefs;
            public Type? Type;
            public bool Missing;
        }

        private readonly Node[] _nodes;
        private readonly HashSet<string> _warned = new();

        private Prefab(string name, ResourceGUID guid, Node[] nodes)
        {
            Name = name;
            Guid = guid;
            _nodes = nodes;
        }

        public string Name { get; }

        // The prefab asset's GUID; zero for a captured prefab.
        public ResourceGUID Guid { get; }

        public int ActorCount => _nodes.Length;

        public int RootCount => _nodes.Count(n => n.Parent < 0);

        // Composition Actor overrides the build left out (not supported at runtime yet).
        public int SkippedOverrides { get; private set; }

        // A snapshot of the actor (and, with children, everything under it) as it is now. Composition Actors (spawned by
        // an Archetype Driver) are left out: the copy's driver spawns its own. Fields marked [DontCopy] aren't kept.
        public static Prefab Capture(Actor actor, bool children = true) => Capture(actor.ID, children, null);

        public static Prefab Capture(ActorID actor, bool children = true) => Capture(actor, children, null);

        // The prefab asset built from a .xcf, or null when it isn't built or can't be read (logged). Loaded prefabs are
        // kept by GUID until ClearCache.
        public static Prefab? Load(ResourceGUID guid)
        {
            ScriptThread.CheckMain("Prefab.Load");
            if (guid.IsZero)
                return null;
            if (_loaded.TryGetValue(guid, out Prefab? cached))
                return cached;
            Prefab? prefab = Read(guid, out string? error);
            if (prefab is null)
            {
                Debug.LogError("[Prefabs] " + error);
                return null;
            }
            _loaded[guid] = prefab;
            return prefab;
        }

        public static Prefab? Load(PrefabRef prefab) => Load(prefab.Guid);

        // Load with the file read and parsed on a job worker; awaiting it resumes on the main thread. A loaded prefab
        // completes at once; loads of the same prefab share one read, but each caller gets its own operation to cancel.
        public static Operation<Prefab> LoadAsync(ResourceGUID guid)
        {
            ScriptThread.CheckMain("Prefab.LoadAsync");
            if (guid.IsZero)
                return Operation.FromError<Prefab>("No prefab to load");
            if (_loaded.TryGetValue(guid, out Prefab? cached))
                return Operation.FromResult(cached);
            Operation<Prefab> operation = new();
            if (_loading.TryGetValue(guid, out List<Operation<Prefab>>? waiting))
            {
                waiting.Add(operation);
                return operation;
            }
            _loading[guid] = new List<Operation<Prefab>> { operation };
            Jobs.Schedule(() =>
            {
                string? error = null;
                Prefab? prefab;
                try
                {
                    prefab = Read(guid, out error);
                }
                catch (Exception e)
                {
                    prefab = null;
                    error = $"Prefab {guid}: {e.Message}";
                }
                Jobs.Schedule(() => FinishLoad(guid, prefab, error), JobQueue.Main);
            });
            return operation;
        }

        public static Operation<Prefab> LoadAsync(PrefabRef prefab) => LoadAsync(prefab.Guid);

        private static void FinishLoad(ResourceGUID guid, Prefab? prefab, string? error)
        {
            if (!_loading.Remove(guid, out List<Operation<Prefab>>? waiting))
                return;
            if (prefab is not null)
                prefab = _loaded.TryAdd(guid, prefab) ? prefab : _loaded[guid];
            else
                Debug.LogError("[Prefabs] " + error);
            foreach (Operation<Prefab> operation in waiting)
            {
                if (prefab is not null)
                    operation.Succeed(prefab);
                else
                    operation.Fail(error!);
            }
        }

        // Reads and parses a built prefab; safe on any thread.
        private static Prefab? Read(ResourceGUID guid, out string? error)
        {
            byte[]? bytes = Resources.ReadFile(guid, Extension);
            if (bytes is null)
            {
                error = $"Prefab {guid} isn't built ({guid}.{Extension} is in no data folder)";
                return null;
            }
            if (ReadActors(bytes, $"Prefab {guid}", out JsonArray? actors, out int skipped) is string problem)
            {
                error = problem;
                return null;
            }
            Prefab prefab = FromJSON(actors!, NameOf(actors!), guid);
            prefab.SkippedOverrides = skipped;
            error = null;
            return prefab;
        }

        // Forgets the loaded prefabs, so the next Load reads them again (after a rebuild).
        public static void ClearCache() => _loaded.Clear();

        // From the runtime actor list (what ToJSON writes and the scene and prefab builds store): actors parents first,
        // each {name, parent (index or -1), active (only when false), traits and layer (only when set), transform {position, rotation, scale},
        // components [{type, fields, data}]},
        // references to the listed actors as "#<index>".
        public static Prefab FromJSON(JsonArray actors, string name = "Prefab") => FromJSON(actors, name, default);

        public JsonArray ToJSON()
        {
            JsonArray actors = new();
            foreach (Node node in _nodes)
            {
                JsonObject json = new() { ["name"] = node.Name, ["parent"] = node.Parent };
                if (!node.Active)
                    json["active"] = false;
                ActorTree.WriteTraits(json, node.Traits, node.Layer);
                if (node.HasTransform)
                    json["transform"] = WriteTransform(node.Local);
                JsonArray components = new();
                foreach (Part part in node.Parts)
                {
                    JsonObject entry = new() { ["type"] = part.Key, ["fields"] = part.Fields?.DeepClone() ?? new JsonObject() };
                    if (part.Data.Length > 0)
                        entry["data"] = new JsonArray(part.Data.Select(d => d?.DeepClone()).ToArray());
                    components.Add(entry);
                }
                json["components"] = components;
                actors.Add(json);
            }
            return actors;
        }

        // Spawns the prefab with its root's own local transform, under parent (null = a root actor). configure runs once
        // every component has its values, before the first update. A prefab with several roots spawns them all and
        // returns the first.
        public Actor Spawn(Actor? parent = null, Action<Actor>? configure = null) =>
            Spawn(parent?.ID, null, configure);

        // Spawns the prefab at a world position and rotation (the root keeps its own scale).
        public Actor Spawn(Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            Spawn(parent?.ID, (position, rotation), configure);

        public Actor Spawn(ActorID? parent, (Vector3 Position, Quaternion Rotation)? pose, Action<Actor>? configure = null)
        {
            if (_nodes.Length == 0)
                throw new InvalidOperationException($"Prefab {Name} has no actors.");
            Actor[] actors = SpawnNodes(parent, pose, null);
            Actor root = actors[0];
            configure?.Invoke(root);
            return root;
        }

        // Spawns every root (a scene's actors); returns the roots.
        public List<Actor> SpawnAll(ActorID? parent = null) => SpawnAll(parent, out _);

        // made: every actor, not only the roots.
        internal List<Actor> SpawnAll(ActorID? parent, out Actor[] made)
        {
            Actor[] actors = made = SpawnNodes(parent, null, null);
            return actors.Where((_, i) => _nodes[i].Parent < 0).ToList();
        }

        internal static Actor Clone(Actor source, ActorID? parent, bool keepWorld)
        {
            List<object> sources = new();
            Prefab prefab = Capture(source.ID, true, sources);
            TransformData? world = keepWorld && Transform.Exists(source.ID) ? Transform.Of(source.ID).World : null;
            List<object?> made = new();
            Actor[] actors = prefab.SpawnNodes(parent, null, made);
            if (world is TransformData pose && actors[0].Transform is Transform transform)
                transform.World = pose;
            for (int i = 0; i < made.Count && i < sources.Count; i++)
                if (made[i] is IComponentCopy copy)
                    copy.OnCopied(sources[i]);
            return actors[0];
        }

        private static Prefab Capture(ActorID root, bool children, List<object>? sources)
        {
            ScriptThread.CheckMain("Prefab.Capture");
            List<ActorID> order = new();
            Dictionary<ulong, int> index = new();
            List<int> parents = new();
            List<ActorID> stack = new() { root };
            List<int> stackParents = new() { -1 };
            List<ActorID> childIds = new();
            while (stack.Count > 0)
            {
                ActorID id = stack[^1];
                int parent = stackParents[^1];
                stack.RemoveAt(stack.Count - 1);
                stackParents.RemoveAt(stackParents.Count - 1);
                if ((ulong)id != (ulong)root && ArchetypeDriver.IsCompositionActor(id))
                    continue;
                index[(ulong)id] = order.Count;
                parents.Add(parent);
                order.Add(id);
                if (!children)
                    continue;
                childIds.Clear();
                ActorTree.GetChildren(id, childIds);
                for (int i = childIds.Count - 1; i >= 0; i--)
                {
                    stack.Add(childIds[i]);
                    stackParents.Add(order.Count - 1);
                }
            }
            JsonNode? Map(JsonValue value) =>
                value.TryGetValue(out ulong id) && index.TryGetValue(id, out int at) ? JsonValue.Create($"#{at}") : value.DeepClone();
            Node[] nodes = new Node[order.Count];
            List<object> components = new();
            for (int i = 0; i < order.Count; i++)
            {
                ActorID id = order[i];
                Node node = new() { Name = ActorTree.GetName(id), Parent = parents[i], Active = ActorTree.IsActiveSelf(id), Traits = ActorTree.GetTraits(id) & ActorTree.Settable, Layer = ActorTree.GetLayer(id) };
                if (Transform.Exists(id))
                {
                    node.HasTransform = true;
                    node.Local = Transform.Of(id).Local;
                }
                components.Clear();
                ActorTree.GetComponents(id, components);
                components.RemoveAll(c => c.GetType().FullName == typeof(Transform).FullName);
                if (components.Count == 0 && ActorRegistry.TryGet(id, out Actor? own))
                    components.AddRange(own.Components);
                List<Part> parts = new();
                foreach (object component in components)
                {
                    Type type = component.GetType();
                    JsonObject fields = CopyFields(component);
                    ActorRef.MapIds(fields, Map);
                    List<JsonObject?> data = new();
                    for (int d = 0; d < DataCount(component); d++)
                    {
                        JsonObject? element = GetData(component, d) is object value ? CopyFields(value) : null;
                        ActorRef.MapIds(element, Map);
                        data.Add(element);
                    }
                    parts.Add(MakePart($"{type.FullName}, {type.Assembly.GetName().Name}", fields, data.ToArray()));
                    sources?.Add(component);
                }
                node.Parts = parts.ToArray();
                nodes[i] = node;
            }
            return new Prefab(nodes.Length > 0 ? nodes[0].Name : "Prefab", default, nodes);
        }

        private static Prefab FromJSON(JsonArray actors, string name, ResourceGUID guid)
        {
            List<Node> nodes = new();
            foreach (JsonNode? entry in actors)
            {
                if (entry is not JsonObject json)
                    continue;
                Node node = new()
                {
                    Name = json["name"] is JsonValue nameValue && nameValue.TryGetValue(out string? text) && text.Length > 0 ? text : "Actor",
                    Parent = json["parent"] is JsonValue parentValue && parentValue.TryGetValue(out int parent) && parent >= 0 && parent < nodes.Count ? parent : -1,
                    Active = !(json["active"] is JsonValue activeValue && activeValue.TryGetValue(out bool active) && !active),
                };
                (node.Traits, node.Layer) = ActorTree.ReadTraits(json);
                if (json["transform"] is JsonObject transform)
                {
                    node.HasTransform = true;
                    node.Local = ReadTransform(transform);
                }
                List<Part> parts = new();
                foreach (JsonNode? component in json["components"] as JsonArray ?? new JsonArray())
                {
                    if (component is not JsonObject saved)
                        continue;
                    string key = saved["type"] is JsonValue typeValue && typeValue.TryGetValue(out string? typeKey) ? typeKey : string.Empty;
                    JsonObject?[] data = (saved["data"] as JsonArray)?.Select(d => d?.DeepClone() as JsonObject).ToArray() ?? Array.Empty<JsonObject?>();
                    parts.Add(MakePart(key, saved["fields"]?.DeepClone() as JsonObject, data));
                }
                node.Parts = parts.ToArray();
                nodes.Add(node);
            }
            return new Prefab(name, guid, nodes.ToArray());
        }

        private static Part MakePart(string key, JsonObject? fields, JsonObject?[] data)
        {
            Part part = new() { Key = key, Fields = fields, Data = data };
            part.HasRefs = (fields?.ToJsonString().Contains(ActorRef.Key, StringComparison.Ordinal) ?? false)
                || data.Any(d => d?.ToJsonString().Contains(ActorRef.Key, StringComparison.Ordinal) ?? false);
            return part;
        }

        private Actor[] SpawnNodes(ActorID? parent, (Vector3 Position, Quaternion Rotation)? pose, List<object?>? made)
        {
            ScriptThread.CheckMain("Prefab.Spawn");
            Spawner spawner = new(this, parent, pose, made, false);
            spawner.Step(long.MaxValue);
            return spawner.Actors;
        }

        private object? AddPart(Actor actor, string actorName, Part part, Dictionary<string, int> used, Func<JsonValue, JsonNode?> map)
        {
            if (part.Type is null && !part.Missing)
            {
                part.Type = part.Key.Length == 0 ? null : ActorRegistry.FindOwnType(part.Key, false);
                part.Missing = part.Type is null;
            }
            int seen = used.TryGetValue(part.Key, out int count) ? count : 0;
            used[part.Key] = seen + 1;
            object? component;
            try
            {
                component = AddComponent(actor, part.Key, part.Type, seen);
            }
            catch (Exception e)
            {
                ReportMissing($"{actorName}: {part.Key} ({(e as TargetInvocationException)?.InnerException?.Message ?? e.Message})");
                return null;
            }
            if (component is null)
            {
                ReportMissing($"{actorName}: {part.Key} (type not found)");
                return null;
            }
            JsonObject? fields = part.Fields;
            if (part.HasRefs && fields is not null)
            {
                fields = (JsonObject)fields.DeepClone();
                ActorRef.MapIds(fields, map);
            }
            foreach (string field in ReloadState.ApplyFields(component, fields))
                ReportMissing($"{actorName}: {field}");
            for (int i = 0; i < part.Data.Length && i < DataCount(component); i++)
            {
                if (part.Data[i] is not JsonObject saved || GetData(component, i) is not object element)
                    continue;
                if (part.HasRefs)
                {
                    saved = (JsonObject)saved.DeepClone();
                    ActorRef.MapIds(saved, map);
                }
                foreach (string field in ReloadState.ApplyFields(element, saved))
                    ReportMissing($"{actorName}: {field}");
                SetData(component, i, element);
            }
            return component;
        }

        // The nth component of a type on the actor, adding one when it has fewer (one that a [RequireComponent] added is
        // reused). A type this module doesn't have (a game script, from the editor) is added through the module that
        // defines it (ActorTree.AddComponent). Null when no module can add it.
        internal static object? AddComponent(Actor actor, string key, Type? own, int nth)
        {
            if (own is not null)
                return actor.Components.Where(c => c.GetType() == own).Skip(nth).FirstOrDefault() ?? actor.AddComponent(own);
            string fullName = key[..Math.Max(0, key.LastIndexOf(','))].Trim();
            List<object> components = new();
            ActorTree.GetComponents(actor.ID, components);
            List<object> same = components.Where(c => c.GetType().FullName == fullName).ToList();
            if (same.Count > nth)
                return same[nth];
            if (!ActorTree.AddComponent(actor.ID, key))
                return null;
            components.Clear();
            ActorTree.GetComponents(actor.ID, components);
            return components.Where(c => c.GetType().FullName == fullName).Skip(nth).FirstOrDefault();
        }

        // How many different components and fields couldn't be restored so far.
        internal int MissingCount => _warned.Count;

        // An error in a NativeAOT game, which has no other module to find the type in: it's missing from the build.
        private void ReportMissing(string what)
        {
            if (!_warned.Add(what))
                return;
            if (RuntimeFeature.IsDynamicCodeSupported)
                Debug.LogWarning($"[Prefabs] {Name}: not spawned: {what}");
            else
                Debug.LogError($"[Prefabs] {Name}: not spawned: {what}");
        }

        // The field values Copy and Capture carry: the Inspector-visible fields without [DontCopy] ones.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, string[]> _dontCopy = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, MemberInfo?[]> _dataMembers = new();

        internal static JsonObject CopyFields(object target)
        {
            JsonObject fields = ReloadState.CaptureFields(target);
            string[] skip = _dontCopy.GetValue(target.GetType(), static type => ReloadState.Visible(type)
                .Where(field => field.GetCustomAttributes(true).Any(a => a.GetType().FullName == typeof(DontCopyAttribute).FullName))
                .Select(field => field.Name).ToArray());
            foreach (string name in skip)
                fields.Remove(name);
            return fields;
        }

        internal static int DataCount(object component) => component switch
        {
            ComponentDataSet set => set.DataCount,
            _ => DataMember(component, nameof(ComponentDataSet.DataCount)) is PropertyInfo property && property.GetValue(component) is int count ? count : 0,
        };

        internal static object? GetData(object component, int index) => component switch
        {
            ComponentDataSet set => set.GetData(index),
            _ => (DataMember(component, nameof(ComponentDataSet.GetData)) as MethodInfo)?.Invoke(component, new object[] { index }),
        };

        internal static void SetData(object component, int index, object value)
        {
            if (component is ComponentDataSet set)
                set.SetData(index, value);
            else
                (DataMember(component, nameof(ComponentDataSet.SetData)) as MethodInfo)?.Invoke(component, new[] { index, value });
        }

        private static MemberInfo? DataMember(object component, string name)
        {
            MemberInfo?[] members = _dataMembers.GetValue(component.GetType(), static type =>
            {
                for (Type? t = type; t is not null; t = t.BaseType)
                    if (t.FullName == typeof(ComponentDataSet).FullName)
                        return new MemberInfo?[]
                        {
                            t.GetProperty(nameof(ComponentDataSet.DataCount)),
                            t.GetMethod(nameof(ComponentDataSet.GetData)),
                            t.GetMethod(nameof(ComponentDataSet.SetData)),
                        };
                return new MemberInfo?[3];
            });
            return name switch
            {
                nameof(ComponentDataSet.DataCount) => members[0],
                nameof(ComponentDataSet.GetData) => members[1],
                _ => members[2],
            };
        }

        // Reads the actor list of a built scene or prefab (an ITEM, SCHD header and SCAC actors). Returns an error, or null.
        internal static string? ReadActors(byte[] bytes, string what, out JsonArray? actors, out int skippedOverrides)
        {
            actors = null;
            skippedOverrides = 0;
            if (Resources.ValidateChunkFile(bytes) != ChunkFileStatus.Valid || !TryFirstItem(bytes, out ResourceGUID item)
                || !Resources.FindChunk(bytes, item, _header, out ulong headerOffset, out ulong headerSize) || headerSize < 16
                || !Resources.FindChunk(bytes, item, _actors, out ulong offset, out ulong size))
                return $"{what} has unreadable data";
            ReadOnlySpan<byte> header = bytes.AsSpan((int)headerOffset, (int)headerSize);
            int version = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (version < 1 || version > LayoutVersion)
                return $"{what} has layout {version}; this runtime reads up to {LayoutVersion}";
            skippedOverrides = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            try
            {
                actors = JsonNode.Parse(bytes.AsSpan((int)offset, (int)size)) as JsonArray ?? new JsonArray();
            }
            catch (JsonException e)
            {
                return $"{what} has unreadable actors: {e.Message}";
            }
            return null;
        }

        // The Scene Settings of a built scene; empty when the scene has none (built data from before them included).
        internal static SceneRenderSettings ReadSceneSettings(byte[] bytes) =>
            TryFirstItem(bytes, out ResourceGUID item) && Resources.FindChunk(bytes, item, _settings, out ulong offset, out ulong size)
                && size >= (ulong)System.Runtime.CompilerServices.Unsafe.SizeOf<SceneRenderSettings>()
                ? System.Runtime.InteropServices.MemoryMarshal.Read<SceneRenderSettings>(bytes.AsSpan((int)offset, (int)size)) : default;

        // The Dispatch Graph a built scene asks for; empty when it has none.
        internal static DispatchSceneGraph ReadSceneGraph(byte[] bytes) =>
            TryFirstItem(bytes, out ResourceGUID item) && Resources.FindChunk(bytes, item, _dispatch, out ulong offset, out ulong size)
                && size >= (ulong)System.Runtime.CompilerServices.Unsafe.SizeOf<DispatchSceneGraph>()
                ? System.Runtime.InteropServices.MemoryMarshal.Read<DispatchSceneGraph>(bytes.AsSpan((int)offset, (int)size)) : default;

        private static string NameOf(JsonArray actors) =>
            actors.FirstOrDefault() is JsonObject first && first["name"] is JsonValue value && value.TryGetValue(out string? name) ? name : "Prefab";

        private static JsonObject WriteTransform(in TransformData t) => new()
        {
            ["position"] = new JsonArray(JSONNumber.Write(t.PositionX), JSONNumber.Write(t.PositionY), JSONNumber.Write(t.PositionZ)),
            ["rotation"] = new JsonArray(JSONNumber.Write(t.RotationX), JSONNumber.Write(t.RotationY), JSONNumber.Write(t.RotationZ), JSONNumber.Write(t.RotationW)),
            ["scale"] = new JsonArray(JSONNumber.Write(t.ScaleX), JSONNumber.Write(t.ScaleY), JSONNumber.Write(t.ScaleZ)),
        };

        private static TransformData ReadTransform(JsonObject json)
        {
            float[] position = Floats(json["position"], 0.0f, 0.0f, 0.0f);
            float[] rotation = Floats(json["rotation"], 0.0f, 0.0f, 0.0f, 1.0f);
            float[] scale = Floats(json["scale"], 1.0f, 1.0f, 1.0f);
            return new TransformData
            {
                PositionX = position[0], PositionY = position[1], PositionZ = position[2],
                RotationX = rotation[0], RotationY = rotation[1], RotationZ = rotation[2], RotationW = rotation[3],
                ScaleX = scale[0], ScaleY = scale[1], ScaleZ = scale[2],
            };
        }

        private static float[] Floats(JsonNode? node, params float[] fallback)
        {
            if (node is JsonArray array)
                for (int i = 0; i < Math.Min(array.Count, fallback.Length); i++)
                    if (array[i] is JsonNode number)
                        fallback[i] = JSONNumber.ReadSingle(number);
            return fallback;
        }

        internal static bool TryFirstItem(ReadOnlySpan<byte> data, out ResourceGUID item)
        {
            const int fileHeader = 32;
            const int chunkHeader = 24;
            int cursor = fileHeader;
            while (data.Length - cursor >= chunkHeader)
            {
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(data[cursor..]);
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(data[(cursor + 8)..]);
                int payload = cursor + chunkHeader;
                if (size > (ulong)(data.Length - payload))
                    break;
                if (type == _item && size >= 16)
                {
                    item = new ResourceGUID(BinaryPrimitives.ReadUInt64LittleEndian(data[payload..]), BinaryPrimitives.ReadUInt64LittleEndian(data[(payload + 8)..]));
                    return true;
                }
                int length = (int)size;
                cursor = payload + length + (8 - length % 8) % 8;
            }
            item = default;
            return false;
        }

        private static uint Tag(string name) => (uint)(name[0] | (name[1] << 8) | (name[2] << 16) | (name[3] << 24));
    }

    // A prefab asset field: the .xcf's GUID (zero = none). Blittable, so it can live in component data; the editor draws
    // it as a prefab picker.
    [StructLayout(LayoutKind.Sequential)]
    public struct PrefabRef : IEquatable<PrefabRef>
    {
        public ResourceGUID Guid;

        public PrefabRef(ResourceGUID guid) => Guid = guid;

        public bool IsNone => Guid.IsZero;

        // From 32 hex digits; empty or invalid text gives None.
        public static PrefabRef FromText(string? text) =>
            ResourceID.TryParse(text, out ResourceID id) ? new PrefabRef(id.File) : default;

        public Prefab? Load() => Prefab.Load(Guid);

        public Operation<Prefab> LoadAsync() => Prefab.LoadAsync(Guid);

        public bool Equals(PrefabRef other) => Guid.Equals(other.Guid);
        public override bool Equals(object? obj) => obj is PrefabRef other && Equals(other);
        public override int GetHashCode() => Guid.GetHashCode();
        public override string ToString() => IsNone ? string.Empty : Guid.ToString();
    }
}
