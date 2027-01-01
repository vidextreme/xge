// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Where a value or an actor comes from, lowest first: the prefab's own content, a containing prefab's changes to a
    // nested instance, a variant's changes to its base, a placed instance's changes.
    public enum PrefabLayer
    {
        Base = 0,
        Nested = 1,
        Variant = 2,
        Instance = 3,
    }

    public static class PrefabOps
    {
        public const string Set = "set";
        public const string Add = "add";
        public const string Remove = "remove";
        public const string AddActor = "addActor";
        public const string RemoveActor = "removeActor";
        public const string AddInstance = "addInstance";
        public const string Rename = "rename";
        public const string Reparent = "reparent";
        public const string Order = "order";
        // value: the actor's own active flag (true or false).
        public const string Active = "active";
        // field: one trait's bit (3 to 31), value: true or false.
        public const string Trait = "trait";
        // value: the actor's layer, 0 to 31.
        public const string Layer = "layer";
    }

    // A field of a component on an actor path (Parameters and Locked lists).
    public sealed class PrefabFieldRef
    {
        public string Target { get; set; } = string.Empty;
        public string Component { get; set; } = string.Empty;
        public string Field { get; set; } = string.Empty;

        public string Key => PrefabResolved.FieldKey(Target, Component, Field);

        public PrefabFieldRef Clone() => new() { Target = Target, Component = Component, Field = Field };

        public PrefabFieldRef Prefixed(string prefix) => new() { Target = prefix + Target, Component = Component, Field = Field };

        public JsonObject ToJSON() => new() { ["target"] = Target, ["component"] = Component, ["field"] = Field };

        public static PrefabFieldRef Parse(JsonObject json) =>
            new() { Target = PrefabJSON.Text(json["target"]), Component = PrefabJSON.Text(json["component"]), Field = PrefabJSON.Text(json["field"]) };
    }

    // One change recorded against a prefab's content. Target and Parent are actor paths: prefab-local ids joined by '/'
    // through nested instances. Unknown keys are kept.
    public sealed class PrefabOverride
    {
        public string Op { get; set; } = string.Empty;
        public string Target { get; set; } = string.Empty;
        public string Parent { get; set; } = string.Empty;
        // set/remove: the component id.
        public string Component { get; set; } = string.Empty;
        public string Field { get; set; } = string.Empty;
        // set: the value in the capture form ({type, value}), or a raw value for a sub-field path.
        public JsonNode? Value { get; set; }
        // add: the whole component entry.
        public SceneComponentAsset? NewComponent { get; set; }
        // addActor: the whole actor entry.
        public SceneActorAsset? Actor { get; set; }
        // addInstance: the nested instance.
        public PrefabInstanceAsset? Instance { get; set; }
        public string Name { get; set; } = string.Empty;
        public int? Order { get; set; }
        // order: the component ids in display order.
        public List<string> Components { get; } = new();
        public JsonObject Extra { get; set; } = new();

        private static readonly HashSet<string> _known = new(StringComparer.Ordinal)
            { "op", "target", "parent", "component", "field", "value", "actor", "instance", "name", "order", "components" };

        public static PrefabOverride SetField(string target, string component, string field, JsonNode? value) =>
            new() { Op = PrefabOps.Set, Target = target, Component = component, Field = field, Value = value };

        public static PrefabOverride SetActive(string target, bool active) =>
            new() { Op = PrefabOps.Active, Target = target, Value = JsonValue.Create(active) };

        public static PrefabOverride SetTrait(string target, int bit, bool on) =>
            new() { Op = PrefabOps.Trait, Target = target, Field = bit.ToString(CultureInfo.InvariantCulture), Value = JsonValue.Create(on) };

        public static PrefabOverride SetLayer(string target, uint layer) =>
            new() { Op = PrefabOps.Layer, Target = target, Value = JsonValue.Create(layer) };

        // The trait a trait override changes; None when its field isn't a bit that can be set.
        public static NodeTraits TraitOf(PrefabOverride entry) =>
            int.TryParse(entry.Field, NumberStyles.None, CultureInfo.InvariantCulture, out int bit) && bit < 32 ? (NodeTraits)(1u << bit) & ActorTree.Settable : NodeTraits.None;

        // A layer override's value, or null when it has none.
        public static uint? LayerValue(PrefabOverride entry) => ActorTree.SavedLayer(entry.Value);

        // Gives an actor the value of an active, trait or layer override. False when the override is malformed.
        public static bool ApplyState(SceneActorAsset actor, PrefabOverride entry)
        {
            switch (entry.Op)
            {
                case PrefabOps.Active:
                    actor.Active = ActiveValue(entry);
                    return true;
                case PrefabOps.Trait when TraitOf(entry) is not NodeTraits.None and var trait:
                    actor.Traits = ActiveValue(entry) ? actor.Traits | trait : actor.Traits & ~trait;
                    return true;
                case PrefabOps.Layer when LayerValue(entry) is uint layer:
                    actor.Layer = layer;
                    return true;
                default:
                    return false;
            }
        }

        // An active or trait override's value (true when it's missing or not a bool).
        public static bool ActiveValue(PrefabOverride entry) =>
            !(entry.Value is JsonValue value && value.TryGetValue(out bool on) && !on);

        public PrefabOverride Clone()
        {
            PrefabOverride copy = new()
            {
                Op = Op, Target = Target, Parent = Parent, Component = Component, Field = Field, Value = Value?.DeepClone(),
                NewComponent = NewComponent?.Clone(), Actor = Actor?.Clone(), Instance = Instance?.Clone(), Name = Name, Order = Order,
                Extra = Extra.DeepClone().AsObject(),
            };
            copy.Components.AddRange(Components);
            return copy;
        }

        public JsonObject ToJSON()
        {
            JsonObject json = new() { ["op"] = Op };
            if (Target.Length > 0)
                json["target"] = Target;
            if (Parent.Length > 0)
                json["parent"] = Parent;
            if (NewComponent is not null)
                json["component"] = SceneAsset.ComponentJSON(NewComponent);
            else if (Component.Length > 0)
                json["component"] = Component;
            if (Field.Length > 0)
                json["field"] = Field;
            if (Op is PrefabOps.Set or PrefabOps.Active or PrefabOps.Trait or PrefabOps.Layer)
                json["value"] = Value?.DeepClone();
            if (Actor is not null)
                json["actor"] = SceneAsset.ActorJSON(Actor);
            if (Instance is not null)
                json["instance"] = Instance.ToJSON();
            if (Name.Length > 0)
                json["name"] = Name;
            if (Order is int order)
                json["order"] = order;
            if (Op == PrefabOps.Order)
                json["components"] = new JsonArray(Components.Select(c => (JsonNode)JsonValue.Create(c)!).ToArray());
            foreach ((string key, JsonNode? value) in Extra)
                json[key] = value?.DeepClone();
            return json;
        }

        public static PrefabOverride Parse(JsonObject json)
        {
            PrefabOverride entry = new()
            {
                Op = PrefabJSON.Text(json["op"]),
                Target = PrefabJSON.Text(json["target"]),
                Parent = PrefabJSON.Text(json["parent"]),
                Field = PrefabJSON.Text(json["field"]),
                Value = json["value"]?.DeepClone(),
                Name = PrefabJSON.Text(json["name"]),
                Order = PrefabJSON.Int(json["order"]),
            };
            if (json["component"] is JsonObject component)
                entry.NewComponent = SceneAsset.ParseComponent(component);
            else
                entry.Component = PrefabJSON.Text(json["component"]);
            if (json["actor"] is JsonObject actor)
                entry.Actor = SceneAsset.ParseActor(actor);
            if (json["instance"] is JsonObject instance)
                entry.Instance = PrefabInstanceAsset.Parse(instance);
            if (json["components"] is JsonArray ids)
                foreach (JsonNode? id in ids)
                    entry.Components.Add(PrefabJSON.Text(id));
            foreach ((string key, JsonNode? value) in json)
                if (!_known.Contains(key))
                    entry.Extra[key] = value?.DeepClone();
            return entry;
        }

        public static List<PrefabOverride> ParseList(JsonNode? node)
        {
            List<PrefabOverride> list = new();
            if (node is JsonArray array)
                foreach (JsonNode? item in array)
                    if (item is JsonObject json)
                        list.Add(Parse(json));
            return list;
        }

        public static JsonArray ListJSON(IEnumerable<PrefabOverride> overrides) => new(overrides.Select(o => (JsonNode)o.ToJSON()).ToArray());
    }

    // A placed copy of a prefab inside another prefab: its own id, the prefab GUID, the actor it hangs under, an optional
    // name and transform for the nested root, and the containing prefab's changes to it (the Nested layer).
    public sealed class PrefabInstanceAsset
    {
        public string Id { get; set; } = string.Empty;
        public string Prefab { get; set; } = string.Empty;
        public string Parent { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        // The nested root's own active flag (saved only when false).
        public bool Active { get; set; } = true;
        public bool HasTransform { get; set; }
        public float[] Position { get; set; } = { 0.0f, 0.0f, 0.0f };
        public float[] Rotation { get; set; } = { 0.0f, 0.0f, 0.0f, 1.0f };
        public float[] Scale { get; set; } = { 1.0f, 1.0f, 1.0f };
        public List<PrefabOverride> Overrides { get; } = new();

        public PrefabInstanceAsset Clone()
        {
            PrefabInstanceAsset copy = new()
            {
                Id = Id, Prefab = Prefab, Parent = Parent, Name = Name, Active = Active, HasTransform = HasTransform,
                Position = (float[])Position.Clone(), Rotation = (float[])Rotation.Clone(), Scale = (float[])Scale.Clone(),
            };
            copy.Overrides.AddRange(Overrides.Select(o => o.Clone()));
            return copy;
        }

        public JsonObject ToJSON()
        {
            JsonObject json = new() { ["id"] = Id, ["prefab"] = Prefab, ["parent"] = Parent.Length > 0 ? Parent : null };
            if (Name.Length > 0)
                json["name"] = Name;
            if (!Active)
                json["active"] = false;
            if (HasTransform)
                json["transform"] = PrefabJSON.Transform(Position, Rotation, Scale);
            json["overrides"] = PrefabOverride.ListJSON(Overrides);
            return json;
        }

        public static PrefabInstanceAsset Parse(JsonObject json)
        {
            PrefabInstanceAsset instance = new()
            {
                Id = PrefabJSON.Text(json["id"]),
                Prefab = PrefabJSON.Text(json["prefab"]),
                Parent = PrefabJSON.Text(json["parent"]),
                Name = PrefabJSON.Text(json["name"]),
                Active = !(json["active"] is JsonValue active && active.TryGetValue(out bool on) && !on),
            };
            if (json["transform"] is JsonObject transform)
            {
                instance.HasTransform = true;
                instance.Position = PrefabJSON.Floats(transform["position"], instance.Position);
                instance.Rotation = PrefabJSON.Floats(transform["rotation"], instance.Rotation);
                instance.Scale = PrefabJSON.Floats(transform["scale"], instance.Scale);
            }
            instance.Overrides.AddRange(PrefabOverride.ParseList(json["overrides"]));
            return instance;
        }
    }

    // An authored .xcf prefab. A variant has Base (the base prefab's GUID) and records its changes in Overrides, applied to
    // the base's content; its Actors and Instances are added under actors of the base. Meta is the embedded asset meta.
    public sealed class PrefabAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xcf";
        public const int MaxDepth = 16;

        private static readonly HashSet<string> _known = new(StringComparer.Ordinal)
            { "version", AssetMetaStore.EmbeddedKey, "base", "root", "actors", "instances", "overrides", "parameters", "locked" };

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public string Base { get; set; } = string.Empty;
        public string Root { get; set; } = string.Empty;
        public List<SceneActorAsset> Actors { get; } = new();
        public List<PrefabInstanceAsset> Instances { get; } = new();
        public List<PrefabOverride> Overrides { get; } = new();
        public List<PrefabFieldRef> Parameters { get; } = new();
        public List<PrefabFieldRef> Locked { get; } = new();
        public JsonObject Extra { get; set; } = new();

        public bool IsVariant => Base.Length > 0;

        public string Guid => PrefabJSON.Text(Meta?["guid"]);

        public static bool IsPrefab(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public SceneActorAsset? Find(string id) => Actors.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

        public PrefabInstanceAsset? FindInstance(string id) => Instances.FirstOrDefault(i => string.Equals(i.Id, id, StringComparison.OrdinalIgnoreCase));

        public PrefabAsset Clone()
        {
            PrefabAsset copy = new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Base = Base, Root = Root, Extra = Extra.DeepClone().AsObject() };
            copy.Actors.AddRange(Actors.Select(a => a.Clone()));
            copy.Instances.AddRange(Instances.Select(i => i.Clone()));
            copy.Overrides.AddRange(Overrides.Select(o => o.Clone()));
            copy.Parameters.AddRange(Parameters.Select(p => p.Clone()));
            copy.Locked.AddRange(Locked.Select(p => p.Clone()));
            return copy;
        }

        public bool SameAs(PrefabAsset other) => ContentJSON() == other.ContentJSON();

        public string ContentJSON() => Document(false).ToJsonString(JSONFile.Options) + "\r\n";

        public string ToJSON() => Document(true).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        public static PrefabAsset Read(string path) => Parse(File.ReadAllText(path));

        // Throws JsonException or InvalidDataException when the text isn't a prefab.
        public static PrefabAsset Parse(string json)
        {
            try
            {
                return ParseDocument(json);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or OverflowException)
            {
                throw new InvalidDataException($"The prefab has a malformed value: {e.Message}", e);
            }
        }

        private static PrefabAsset ParseDocument(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A prefab is a JSON object");
            PrefabAsset prefab = new()
            {
                Version = document["version"]?.GetValue<int>() ?? CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
                Base = PrefabJSON.Text(document["base"]),
                Root = PrefabJSON.Text(document["root"]),
            };
            if (prefab.Version > CurrentVersion)
                throw new InvalidDataException($"Prefab version {prefab.Version} is newer than {CurrentVersion}");
            foreach ((string key, JsonNode? value) in document)
                if (!_known.Contains(key))
                    prefab.Extra[key] = value?.DeepClone();
            if (document["actors"] is JsonArray actors)
                foreach (JsonNode? item in actors)
                    if (item is JsonObject actor)
                        prefab.Actors.Add(SceneAsset.ParseActor(actor));
            if (document["instances"] is JsonArray instances)
                foreach (JsonNode? item in instances)
                    if (item is JsonObject instance)
                        prefab.Instances.Add(PrefabInstanceAsset.Parse(instance));
            prefab.Overrides.AddRange(PrefabOverride.ParseList(document["overrides"]));
            prefab.Parameters.AddRange(FieldRefs(document["parameters"]));
            prefab.Locked.AddRange(FieldRefs(document["locked"]));
            return prefab;
        }

        private static IEnumerable<PrefabFieldRef> FieldRefs(JsonNode? node)
        {
            if (node is JsonArray array)
                foreach (JsonNode? item in array)
                    if (item is JsonObject json)
                        yield return PrefabFieldRef.Parse(json);
        }

        private JsonObject Document(bool withMeta)
        {
            JsonObject document = new() { ["version"] = CurrentVersion };
            if (withMeta && Meta is not null)
                document[AssetMetaStore.EmbeddedKey] = Meta.DeepClone();
            document["base"] = Base.Length > 0 ? Base : null;
            if (Root.Length > 0)
                document["root"] = Root;
            document["actors"] = new JsonArray(Actors.Select(a => (JsonNode)SceneAsset.ActorJSON(a)).ToArray());
            if (Instances.Count > 0)
                document["instances"] = new JsonArray(Instances.Select(i => (JsonNode)i.ToJSON()).ToArray());
            if (Overrides.Count > 0 || IsVariant)
                document["overrides"] = PrefabOverride.ListJSON(Overrides);
            if (Parameters.Count > 0)
                document["parameters"] = new JsonArray(Parameters.Select(p => (JsonNode)p.ToJSON()).ToArray());
            if (Locked.Count > 0)
                document["locked"] = new JsonArray(Locked.Select(p => (JsonNode)p.ToJSON()).ToArray());
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        // The reasons the prefab's own content can't be used as is (ids, the root, parents, cycles in the actor tree,
        // component ids). References to other prefabs are checked by PrefabGraph and the resolver.
        public List<string> Validate()
        {
            List<string> errors = new();
            SceneAsset tree = new();
            HashSet<string> ids = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in Actors)
            {
                SceneActorAsset copy = actor.Clone();
                if (IsVariant)
                    copy.Parent = string.Empty;
                tree.Actors.Add(copy);
                ids.Add(actor.Id);
            }
            tree.Ordered(errors);
            if (!IsVariant)
            {
                SceneActorAsset? root = Find(Root);
                if (root is null)
                    errors.Add(Actors.Count == 0 ? "The prefab has no actors" : "The prefab's root actor is missing");
                else if (root.Parent.Length > 0)
                    errors.Add("The prefab's root actor has a parent");
                foreach (SceneActorAsset actor in Actors)
                    if (actor.Parent.Length == 0 && !string.Equals(actor.Id, Root, StringComparison.OrdinalIgnoreCase))
                        errors.Add($"Actor \"{actor.Name}\" isn't under the root");
            }
            else
            {
                if (!AssetMeta.IsValidGuid(Base))
                    errors.Add("The variant's base isn't a valid prefab GUID");
                foreach (SceneActorAsset actor in Actors)
                    if (actor.Parent.Length == 0)
                        errors.Add($"Actor \"{actor.Name}\" of a variant needs a parent");
            }
            foreach (PrefabInstanceAsset instance in Instances)
            {
                if (!AssetMeta.IsValidGuid(instance.Id))
                    errors.Add($"Nested instance \"{instance.Name}\" has no valid id");
                else if (!ids.Add(instance.Id))
                    errors.Add($"Id {instance.Id} is used twice");
                if (!AssetMeta.IsValidGuid(instance.Prefab))
                    errors.Add($"Nested instance \"{instance.Name}\" names no valid prefab");
                if (instance.Parent.Length == 0)
                    errors.Add($"Nested instance \"{instance.Name}\" needs a parent");
                else if (!IsVariant && Find(instance.Parent) is null)
                    errors.Add($"Nested instance \"{instance.Name}\" names a missing parent");
            }
            return errors;
        }

        // Asset GUIDs the prefab refers to (component values captured as { Hi, Lo }, plus its base and nested prefabs),
        // for the names tree in the meta.
        public IEnumerable<string> ReferencedGuids()
        {
            HashSet<string> found = new(StringComparer.Ordinal);
            void Walk(JsonNode? node)
            {
                if (node is JsonObject json)
                {
                    if (json.Count == 2 && json["Hi"] is JsonValue hi && json["Lo"] is JsonValue lo
                        && hi.TryGetValue(out ulong h) && lo.TryGetValue(out ulong l) && (h != 0 || l != 0))
                        found.Add($"{h:x16}{l:x16}");
                    foreach ((_, JsonNode? child) in json)
                        Walk(child);
                }
                else if (node is JsonArray array)
                {
                    foreach (JsonNode? child in array)
                        Walk(child);
                }
            }
            Walk(Document(false));
            foreach (string guid in Dependencies())
                found.Add(guid.ToLowerInvariant());
            return found;
        }

        // Every prefab GUID this one contains: its base, its nested instances and instances added by addInstance
        // overrides (also those inside nested instances' overrides).
        public IEnumerable<string> Dependencies()
        {
            HashSet<string> found = new(StringComparer.OrdinalIgnoreCase);
            if (Base.Length > 0)
                found.Add(Base);
            void Walk(IEnumerable<PrefabOverride> overrides)
            {
                foreach (PrefabOverride entry in overrides)
                    if (entry.Instance is not null)
                    {
                        if (entry.Instance.Prefab.Length > 0)
                            found.Add(entry.Instance.Prefab);
                        Walk(entry.Instance.Overrides);
                    }
            }
            foreach (PrefabInstanceAsset instance in Instances)
            {
                if (instance.Prefab.Length > 0)
                    found.Add(instance.Prefab);
                Walk(instance.Overrides);
            }
            Walk(Overrides);
            return found;
        }
    }

    // The link of a scene actor to the prefab it instances: the "prefab" key of the actor entry ({guid, overrides}).
    public sealed class PrefabLink
    {
        public const string Key = "prefab";

        public string Guid { get; set; } = string.Empty;
        public List<PrefabOverride> Overrides { get; } = new();
        // Editor-only state of the instance's actors by actor path ({hidden, locked, icon, iconColor, order}).
        public JsonObject Members { get; set; } = new();

        public static PrefabLink? Of(SceneActorAsset actor)
        {
            if (actor.Extra[Key] is not JsonObject json)
                return null;
            PrefabLink link = new() { Guid = PrefabJSON.Text(json["guid"]), Members = json["members"]?.DeepClone() as JsonObject ?? new JsonObject() };
            link.Overrides.AddRange(PrefabOverride.ParseList(json["overrides"]));
            return link;
        }

        public void WriteTo(SceneActorAsset actor)
        {
            JsonObject json = new() { ["guid"] = Guid, ["overrides"] = PrefabOverride.ListJSON(Overrides) };
            if (Members.Count > 0)
                json["members"] = Members.DeepClone();
            actor.Extra[Key] = json;
        }

        // The scene-local id of an instance member: the same for the same instance and actor path on every load.
        public static string MemberId(string instanceId, string path)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(instanceId.ToLowerInvariant() + "/" + path.ToLowerInvariant()));
            return Convert.ToHexStringLower(hash, 0, 16);
        }
    }

    internal static class PrefabJSON
    {
        public static string Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

        public static int? Int(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

        public static float[] Floats(JsonNode? node, float[] fallback)
        {
            float[] result = (float[])fallback.Clone();
            if (node is JsonArray array)
                for (int i = 0; i < Math.Min(array.Count, result.Length); i++)
                    result[i] = array[i] is { } number ? JSONNumber.ReadSingle(number) : result[i];
            return result;
        }

        public static JsonObject Transform(float[] position, float[] rotation, float[] scale)
        {
            static JsonArray Array(float[] values) => new(values.Select(v => JSONNumber.Write(MathF.Round(v, 6))).ToArray());
            return new JsonObject { ["position"] = Array(position), ["rotation"] = Array(rotation), ["scale"] = Array(scale) };
        }
    }
}
