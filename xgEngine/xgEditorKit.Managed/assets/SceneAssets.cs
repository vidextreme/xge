// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // One component of a saved actor: a file-local instance id (16 hex digits, unique within its actor), the type key
    // ("Namespace.Class, Assembly"; the .cs file it lives in doesn't matter), the Inspector-visible field values in the
    // ReloadState capture form, and one entry per data element for data components.
    public sealed class SceneComponentAsset
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public JsonObject Fields { get; set; } = new();
        public List<JsonObject> Data { get; } = new();

        public SceneComponentAsset Clone()
        {
            SceneComponentAsset copy = new() { Id = Id, Type = Type, Fields = Fields.DeepClone().AsObject() };
            foreach (JsonObject data in Data)
                copy.Data.Add(data.DeepClone().AsObject());
            return copy;
        }
    }

    // Per-instance overrides of one Composition Actor of a driver: the .xco node GUID (the name helps repair) and the
    // components that differ from the authored defaults (matched by component id; new ids are additions).
    public sealed class SceneCompositionAsset
    {
        public string Node { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        // Editor-only: hidden in the Scene view.
        public bool Hidden { get; set; }
        public List<SceneComponentAsset> Components { get; } = new();

        public SceneCompositionAsset Clone()
        {
            SceneCompositionAsset copy = new() { Node = Node, Name = Name, Hidden = Hidden };
            foreach (SceneComponentAsset component in Components)
                copy.Components.Add(component.Clone());
            return copy;
        }
    }

    // A Hierarchy group (editor-only, no actor): a scene-local id (32 hex digits), a name, the parent group id (empty = a
    // top group), the actor a top group is attached to (Owner, a scene actor id; empty = the scene root) and its editor
    // flags. Groups hold actors whose parent is the owner (SceneActorAsset.Group) and other groups.
    public sealed class SceneGroupAsset
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Parent { get; set; } = string.Empty;
        public bool Hidden { get; set; }
        public bool Locked { get; set; }
        // Editor icon (built-in Icon name or project image path) and its tint; empty = the default.
        public string Icon { get; set; } = string.Empty;
        public string IconColor { get; set; } = string.Empty;

        public string Owner { get; set; } = string.Empty;
        // Hierarchy display order among the group's siblings (actors and groups of one container); null = not set.
        public int? Order { get; set; }
        // Editor-only notes (Markdown), saved in the group's "editor" block.
        public string Note { get; set; } = string.Empty;

        public SceneGroupAsset Clone() => new() { Id = Id, Name = Name, Parent = Parent, Owner = Owner, Order = Order, Note = Note, Hidden = Hidden, Locked = Locked, Icon = Icon, IconColor = IconColor };
    }

    // One saved actor: a scene-local id (32 hex digits, stable across saves; runtime ActorIDs are fresh on every load),
    // a name, a parent id, its group, the editor flags (hidden in the Scene view, locked), an optional
    // transform, components and composition overrides. Unknown keys are kept on rewrite.
    public sealed class SceneActorAsset
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Parent { get; set; } = string.Empty;
        public string Group { get; set; } = string.Empty;
        // The actor's own active flag (saved only when false); inactive actors and their subtrees don't update or draw.
        public bool Active { get; set; } = true;
        // The actor's own traits (Active isn't among them) and its layer; each saved only when set. A prefab instance's
        // entry has none: its root's are overrides.
        public NodeTraits Traits { get; set; }
        public uint Layer { get; set; }
        // Hierarchy display order among the actor's siblings (editor-only; runtime child order is unchanged); null = not set.
        public int? Order { get; set; }
        public bool Hidden { get; set; }
        public bool Locked { get; set; }
        // Editor icon (built-in Icon name or project image path) and its tint; empty = the default.
        public string Icon { get; set; } = string.Empty;
        public string IconColor { get; set; } = string.Empty;
        public JsonObject Extra { get; set; } = new();
        public bool HasTransform { get; set; }
        public float[] Position { get; set; } = { 0.0f, 0.0f, 0.0f };
        public float[] Rotation { get; set; } = { 0.0f, 0.0f, 0.0f, 1.0f };
        public float[] Scale { get; set; } = { 1.0f, 1.0f, 1.0f };
        public List<SceneComponentAsset> Components { get; } = new();
        public List<SceneCompositionAsset> Compositions { get; } = new();

        public SceneActorAsset Clone()
        {
            SceneActorAsset copy = new()
            {
                Id = Id, Name = Name, Parent = Parent, Group = Group, Active = Active, Traits = Traits, Layer = Layer, Order = Order, Hidden = Hidden, Locked = Locked, Icon = Icon, IconColor = IconColor, Extra = Extra.DeepClone().AsObject(),
                HasTransform = HasTransform,
                Position = (float[])Position.Clone(), Rotation = (float[])Rotation.Clone(), Scale = (float[])Scale.Clone(),
            };
            foreach (SceneComponentAsset component in Components)
                copy.Components.Add(component.Clone());
            foreach (SceneCompositionAsset composition in Compositions)
                copy.Compositions.Add(composition.Clone());
            return copy;
        }
    }

    // The "settings" block of a scene: the pipeline, the mood and the Dispatch Graph (asset GUIDs, empty = none) used with it, and how it competes
    // with the other loaded scenes. Only values that differ from the defaults are written.
    public sealed class SceneSettingsAsset
    {
        public const float DefaultBlendDuration = 1.0f;

        public string Pipeline { get; set; } = string.Empty;
        public string Mood { get; set; } = string.Empty;
        public string DispatchGraph { get; set; } = string.Empty;
        public SceneBehavior Behavior { get; set; } = SceneBehavior.Override;
        public int Priority { get; set; }
        // Seconds.
        public float BlendDuration { get; set; } = DefaultBlendDuration;
        // Unknown keys, written back on save.
        public JsonObject Extra { get; set; } = new();

        public bool IsUsed => Pipeline.Length > 0 || Mood.Length > 0;

        public SceneSettingsAsset Clone() => new()
        {
            Pipeline = Pipeline, Mood = Mood, DispatchGraph = DispatchGraph, Behavior = Behavior, Priority = Priority, BlendDuration = BlendDuration, Extra = Extra.DeepClone().AsObject(),
        };

        public static SceneSettingsAsset Parse(JsonObject? json)
        {
            SceneSettingsAsset settings = new();
            if (json is null)
                return settings;
            foreach ((string key, JsonNode? value) in json)
                switch (key)
                {
                    case "pipeline": settings.Pipeline = Guid(value); break;
                    case "mood": settings.Mood = Guid(value); break;
                    case "dispatchGraph": settings.DispatchGraph = Guid(value); break;
                    case "behavior":
                        settings.Behavior = value is JsonValue text && text.TryGetValue(out string? name) && name == "retainCurrent" ? SceneBehavior.RetainCurrent : SceneBehavior.Override;
                        break;
                    case "priority": settings.Priority = value is JsonValue number && number.TryGetValue(out int priority) ? priority : 0; break;
                    case "blendDuration": settings.BlendDuration = value is null ? DefaultBlendDuration : MathF.Max(JSONNumber.ReadSingle(value), 0.0f); break;
                    default: settings.Extra[key] = value?.DeepClone(); break;
                }
            return settings;
        }

        // Null when everything is at its default.
        public JsonObject? ToJSON()
        {
            JsonObject json = new();
            if (Pipeline.Length > 0)
                json["pipeline"] = Pipeline;
            if (Mood.Length > 0)
                json["mood"] = Mood;
            if (DispatchGraph.Length > 0)
                json["dispatchGraph"] = DispatchGraph;
            if (Behavior == SceneBehavior.RetainCurrent)
                json["behavior"] = "retainCurrent";
            if (Priority != 0)
                json["priority"] = Priority;
            if (BlendDuration != DefaultBlendDuration)
                json["blendDuration"] = JSONNumber.Write(BlendDuration);
            foreach ((string key, JsonNode? value) in Extra)
                json[key] = value?.DeepClone();
            return json.Count > 0 ? json : null;
        }

        public SceneRenderSettings ToRuntime() => new()
        {
            Pipeline = ResourceID.TryParse(Pipeline, out ResourceID pipeline) ? pipeline.File : default,
            Mood = ResourceID.TryParse(Mood, out ResourceID mood) ? mood.File : default,
            Behavior = Behavior,
            Priority = Priority,
            BlendDuration = BlendDuration,
        };

        public DispatchSceneGraph ToRuntimeGraph() => new()
        {
            Graph = ResourceID.TryParse(DispatchGraph, out ResourceID graph) ? graph.File : default,
            Priority = Priority,
            Retain = Behavior == SceneBehavior.RetainCurrent ? 1u : 0u,
        };

        private static string Guid(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) && AssetMeta.IsValidGuid(text) ? text : string.Empty;
    }

    // An authored .xcs scene. Meta is the embedded asset meta (AssetMetaStore: guid, tags, names), kept as is; content
    // comparisons ignore it. Hidden/Locked are the scene's own editor flags (the top-level "editor" block) and Groups the
    // Hierarchy groups (older files call them "folders" and an actor's "folder"; a save writes the new names). Unknown top-level keys are kept on rewrite (room for scene settings later). Each actor
    // belongs to exactly one scene and ids never point across scenes, so several scenes can be loaded side by side.
    public sealed class SceneAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xcs";
        public const string ColliderLayerField = "Layer";

        private static readonly HashSet<string> _known = new(StringComparer.Ordinal) { "version", AssetMetaStore.EmbeddedKey, "editor", "settings", "groups", "folders", "actors" };
        private static readonly HashSet<string> _knownActor = new(StringComparer.Ordinal) { "id", "name", "parent", "group", "folder", "order", "active", "traits", "layer", "editor", "transform", "components", "compositions" };

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public SceneSettingsAsset Settings { get; set; } = new();
        public bool Hidden { get; set; }
        public bool Locked { get; set; }
        public List<SceneGroupAsset> Groups { get; } = new();
        public List<SceneActorAsset> Actors { get; } = new();
        public JsonObject Extra { get; set; } = new();

        public static bool IsScene(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public static string NewActorId() => Guid.NewGuid().ToString("N");

        public static string NewComponentId() => Guid.NewGuid().ToString("N")[..16];

        public SceneActorAsset? Find(string id) => Actors.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));

        public SceneAsset Clone()
        {
            SceneAsset copy = new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Settings = Settings.Clone(), Extra = Extra.DeepClone().AsObject(), Hidden = Hidden, Locked = Locked };
            foreach (SceneGroupAsset group in Groups)
                copy.Groups.Add(group.Clone());
            foreach (SceneActorAsset actor in Actors)
                copy.Actors.Add(actor.Clone());
            return copy;
        }

        public bool SameAs(SceneAsset other) => ContentJSON() == other.ContentJSON();

        // The scene's JSON without the meta block.
        public string ContentJSON() => Document(false).ToJsonString(JSONFile.Options) + "\r\n";

        // One actor as ContentJSON writes it, for WithActors.
        public static string ActorText(SceneActorAsset actor) => ActorJSON(actor).ToJsonString(JSONFile.Options).Replace("\n", "\n    ");

        // The content JSON of a scene without actors, with these actors (ActorText) added: the same text ContentJSON gives
        // for the whole scene.
        public static string WithActors(string content, IReadOnlyList<string> actors)
        {
            const string Empty = "\n  \"actors\": []";
            const string Separator = ",\r\n    ";
            const string Open = "\r\n    ";
            const string Close = "\r\n  ";
            int at = content.IndexOf(Empty, StringComparison.Ordinal);
            if (at < 0)
                throw new ArgumentException("The content already has actors.", nameof(content));
            if (actors.Count == 0)
                return content;
            at += Empty.Length - 1;
            int length = content.Length + Open.Length + Close.Length + (actors.Count - 1) * Separator.Length + actors.Sum(a => a.Length);
            return string.Create(length, (content, actors, at), static (span, source) =>
            {
                int next = Append(span, 0, source.content.AsSpan(0, source.at));
                for (int i = 0; i < source.actors.Count; i++)
                {
                    next = Append(span, next, i == 0 ? Open : Separator);
                    next = Append(span, next, source.actors[i]);
                }
                next = Append(span, next, Close);
                Append(span, next, source.content.AsSpan(source.at));
            });

            static int Append(Span<char> span, int at, ReadOnlySpan<char> text)
            {
                text.CopyTo(span[at..]);
                return at + text.Length;
            }
        }

        public string ToJSON() => Document(true).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        public static SceneAsset Read(string path) => Parse(File.ReadAllText(path));

        // Throws JsonException or InvalidDataException when the text isn't a scene (bad JSON, or a value of the wrong kind).
        public static SceneAsset Parse(string json)
        {
            try
            {
                return ParseDocument(json);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException or OverflowException)
            {
                throw new InvalidDataException($"The scene has a malformed value: {e.Message}", e);
            }
        }

        private static SceneAsset ParseDocument(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A scene is a JSON object");
            SceneAsset scene = new()
            {
                Version = document["version"]?.GetValue<int>() ?? CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
            };
            if (scene.Version > CurrentVersion)
                throw new InvalidDataException($"Scene version {scene.Version} is newer than {CurrentVersion}");
            foreach ((string key, JsonNode? value) in document)
                if (!_known.Contains(key))
                    scene.Extra[key] = value?.DeepClone();
            (scene.Hidden, scene.Locked) = EditorFlags(document["editor"]);
            scene.Settings = SceneSettingsAsset.Parse(document["settings"] as JsonObject);
            if ((document["groups"] ?? document["folders"]) is JsonArray groups)
                foreach (JsonNode? item in groups)
                    if (item is JsonObject group)
                    {
                        (bool hidden, bool locked) = EditorFlags(group["editor"]);
                        (string icon, string iconColor) = EditorIcon(group["editor"]);
                        scene.Groups.Add(new SceneGroupAsset { Id = Text(group["id"]), Name = Text(group["name"]), Parent = Text(group["parent"]), Owner = Text(group["owner"]), Order = Int(group["order"]), Note = Text(group["editor"]?["note"]), Hidden = hidden, Locked = locked, Icon = icon, IconColor = iconColor });
                    }
            if (document["actors"] is JsonArray actors)
                foreach (JsonNode? item in actors)
                    if (item is JsonObject actor)
                        scene.Actors.Add(ParseActor(actor));
            return scene;
        }

        public static SceneActorAsset ParseActor(JsonObject json)
        {
            SceneActorAsset actor = new() { Id = Text(json["id"]), Name = Text(json["name"]), Parent = Text(json["parent"]), Group = Text(json["group"] ?? json["folder"]), Order = Int(json["order"]) };
            actor.Active = !(json["active"] is JsonValue active && active.TryGetValue(out bool on) && !on);
            (actor.Traits, actor.Layer) = ActorTree.ReadTraits(json);
            (actor.Hidden, actor.Locked) = EditorFlags(json["editor"]);
            (actor.Icon, actor.IconColor) = EditorIcon(json["editor"]);
            foreach ((string key, JsonNode? value) in json)
                if (!_knownActor.Contains(key))
                    actor.Extra[key] = value?.DeepClone();
            if (json["transform"] is JsonObject transform)
            {
                actor.HasTransform = true;
                actor.Position = Floats(transform["position"], actor.Position);
                actor.Rotation = Floats(transform["rotation"], actor.Rotation);
                actor.Scale = Floats(transform["scale"], actor.Scale);
            }
            if (json["components"] is JsonArray components)
                foreach (JsonNode? item in components)
                    if (item is JsonObject component)
                        actor.Components.Add(ParseComponent(component));
            if (json["compositions"] is JsonArray compositions)
            {
                foreach (JsonNode? item in compositions)
                {
                    if (item is not JsonObject composition)
                        continue;
                    SceneCompositionAsset entry = new() { Node = Text(composition["node"]), Name = Text(composition["name"]), Hidden = EditorFlags(composition["editor"]).Hidden };
                    if (composition["components"] is JsonArray list)
                        foreach (JsonNode? component in list)
                            if (component is JsonObject value)
                                entry.Components.Add(ParseComponent(value));
                    actor.Compositions.Add(entry);
                }
            }
            foreach (SceneComponentAsset component in actor.Components)
                TakeColliderLayer(component);
            return actor;
        }

        // Older files kept the layer on the colliders. Removes it from one and returns it; null when it has none.
        public static uint? TakeColliderLayer(SceneComponentAsset component)
        {
            if (!ActorTree.IsCollider(component.Type, out _) || component.Data.Count == 0 || !component.Data[0].ContainsKey(ColliderLayerField))
                return null;
            uint? layer = ActorTree.SavedLayer(component.Data[0][ColliderLayerField]);
            component.Data[0].Remove(ColliderLayerField);
            return layer;
        }

        // True when a collider's layer is the actor's: a Collider Shape's comes before a Collider Mesh's.
        public static bool DecidesLayer(SceneActorAsset actor, SceneComponentAsset component) =>
            ActorTree.IsCollider(component.Type, out bool shape) && (shape || !actor.Components.Any(c => ActorTree.IsCollider(c.Type, out bool other) && other));

        public static SceneComponentAsset ParseComponent(JsonObject json)
        {
            SceneComponentAsset component = new()
            {
                Id = Text(json["id"]),
                Type = Text(json["type"]),
                Fields = json["fields"]?.DeepClone() as JsonObject ?? new JsonObject(),
            };
            if (json["data"] is JsonArray data)
                foreach (JsonNode? item in data)
                    component.Data.Add(item?.DeepClone() as JsonObject ?? new JsonObject());
            return component;
        }

        public static JsonObject ComponentJSON(SceneComponentAsset component)
        {
            JsonObject json = new() { ["id"] = component.Id, ["type"] = component.Type, ["fields"] = component.Fields.DeepClone() };
            if (component.Data.Count > 0)
                json["data"] = new JsonArray(component.Data.Select(d => (JsonNode)d.DeepClone()).ToArray());
            return json;
        }

        private static string Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

        private static int? Int(JsonNode? node) => node is JsonValue value && value.TryGetValue(out int number) ? number : null;

        private static bool Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool on) && on;

        private static (bool Hidden, bool Locked) EditorFlags(JsonNode? node) =>
            node is JsonObject json ? (Flag(json["hidden"]), Flag(json["locked"])) : (false, false);

        private static (string Icon, string Color) EditorIcon(JsonNode? node) =>
            node is JsonObject json ? (Text(json["icon"]), Text(json["iconColor"])) : (string.Empty, string.Empty);

        // The "editor" block of a node, or null when nothing is set.
        private static JsonObject? EditorJSON(bool hidden, bool locked, string icon = "", string iconColor = "")
        {
            if (!hidden && !locked && icon.Length == 0)
                return null;
            JsonObject json = new();
            if (hidden)
                json["hidden"] = true;
            if (locked)
                json["locked"] = true;
            if (icon.Length > 0)
            {
                json["icon"] = icon;
                if (iconColor.Length > 0)
                    json["iconColor"] = iconColor;
            }
            return json;
        }

        private static float[] Floats(JsonNode? node, float[] fallback)
        {
            float[] result = (float[])fallback.Clone();
            if (node is JsonArray array)
                for (int i = 0; i < Math.Min(array.Count, result.Length); i++)
                    result[i] = array[i] is { } number ? JSONNumber.ReadSingle(number) : result[i];
            return result;
        }

        private static JsonArray Floats(float[] values) =>
            new(values.Select(v => JSONNumber.Write(MathF.Round(v, 6))).ToArray());

        public static JsonObject ActorJSON(SceneActorAsset actor)
        {
            JsonObject json = new()
            {
                ["id"] = actor.Id,
                ["name"] = actor.Name,
                ["parent"] = actor.Parent.Length > 0 ? actor.Parent : null,
            };
            if (actor.Group.Length > 0)
                json["group"] = actor.Group;
            if (actor.Order is int order)
                json["order"] = order;
            if (!actor.Active)
                json["active"] = false;
            ActorTree.WriteTraits(json, actor.Traits, actor.Layer);
            if (EditorJSON(actor.Hidden, actor.Locked, actor.Icon, actor.IconColor) is JsonObject flags)
                json["editor"] = flags;
            if (actor.HasTransform)
                json["transform"] = new JsonObject { ["position"] = Floats(actor.Position), ["rotation"] = Floats(actor.Rotation), ["scale"] = Floats(actor.Scale) };
            json["components"] = new JsonArray(actor.Components.Select(c => (JsonNode)ComponentJSON(c)).ToArray());
            if (actor.Compositions.Count > 0)
            {
                JsonArray compositions = new();
                foreach (SceneCompositionAsset composition in actor.Compositions)
                {
                    JsonObject entry = new() { ["node"] = composition.Node, ["name"] = composition.Name };
                    if (EditorJSON(composition.Hidden, false) is JsonObject compositionFlags)
                        entry["editor"] = compositionFlags;
                    entry["components"] = new JsonArray(composition.Components.Select(c => (JsonNode)ComponentJSON(c)).ToArray());
                    compositions.Add(entry);
                }
                json["compositions"] = compositions;
            }
            foreach ((string key, JsonNode? value) in actor.Extra)
                json[key] = value?.DeepClone();
            return json;
        }

        private JsonObject Document(bool withMeta)
        {
            JsonArray actors = new();
            foreach (SceneActorAsset actor in Actors)
                actors.Add(ActorJSON(actor));
            JsonObject document = new() { ["version"] = CurrentVersion };
            if (withMeta && Meta is not null)
                document[AssetMetaStore.EmbeddedKey] = Meta.DeepClone();
            if (EditorJSON(Hidden, Locked) is JsonObject sceneFlags)
                document["editor"] = sceneFlags;
            if (Settings.ToJSON() is JsonObject settings)
                document["settings"] = settings;
            if (Groups.Count > 0)
            {
                JsonArray groups = new();
                foreach (SceneGroupAsset group in Groups)
                {
                    JsonObject entry = new() { ["id"] = group.Id, ["name"] = group.Name, ["parent"] = group.Parent.Length > 0 ? group.Parent : null };
                    if (group.Owner.Length > 0)
                        entry["owner"] = group.Owner;
                    if (group.Order is int order)
                        entry["order"] = order;
                    JsonObject? groupFlags = EditorJSON(group.Hidden, group.Locked, group.Icon, group.IconColor);
                    if (group.Note.Length > 0)
                        (groupFlags ??= new JsonObject())["note"] = group.Note;
                    if (groupFlags is not null)
                        entry["editor"] = groupFlags;
                    groups.Add(entry);
                }
                document["groups"] = groups;
            }
            document["actors"] = actors;
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        // The actors parents first, or the reasons the scene can't load as is (bad or duplicate ids, missing parents,
        // cycles, duplicate component ids on one actor).
        public List<SceneActorAsset> Ordered(List<string> errors)
        {
            Dictionary<string, SceneActorAsset> byId = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in Actors)
            {
                if (!AssetMeta.IsValidGuid(actor.Id))
                    errors.Add($"Actor \"{actor.Name}\" has no valid id");
                else if (!byId.TryAdd(actor.Id, actor))
                    errors.Add($"Actor id {actor.Id} is used twice");
                foreach (IGrouping<string, SceneComponentAsset> group in actor.Components.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase))
                    if (group.Key.Length == 0 || group.Count() > 1)
                        errors.Add(group.Key.Length == 0 ? $"A component of \"{actor.Name}\" has no id" : $"Component id {group.Key} is used twice on \"{actor.Name}\"");
            }
            foreach (SceneActorAsset actor in Actors)
            {
                if (actor.Parent.Length > 0 && !byId.ContainsKey(actor.Parent))
                    errors.Add($"Actor \"{actor.Name}\" names a missing parent");
                else if (actor.Parent.Length > 0 && Reaches(actor, byId))
                    errors.Add($"Actor \"{actor.Name}\" is its own ancestor");
            }
            List<SceneActorAsset> ordered = new();
            if (errors.Count > 0)
                return ordered;
            HashSet<string> placed = new(StringComparer.OrdinalIgnoreCase);
            bool progress = true;
            while (progress && ordered.Count < Actors.Count)
            {
                progress = false;
                foreach (SceneActorAsset actor in Actors)
                {
                    if (placed.Contains(actor.Id) || (actor.Parent.Length > 0 && !placed.Contains(actor.Parent)))
                        continue;
                    ordered.Add(actor);
                    placed.Add(actor.Id);
                    progress = true;
                }
            }
            return ordered;
        }

        private static bool Reaches(SceneActorAsset start, Dictionary<string, SceneActorAsset> byId)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            string parent = start.Parent;
            while (parent.Length > 0 && byId.TryGetValue(parent, out SceneActorAsset? node))
            {
                if (string.Equals(parent, start.Id, StringComparison.OrdinalIgnoreCase) || !seen.Add(parent))
                    return true;
                parent = node.Parent;
            }
            return false;
        }

        // Asset GUIDs referenced by the scene's settings and by component values (AssetReference / ResourceGUID values,
        // captured as { Hi, Lo }),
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
            foreach (SceneActorAsset actor in Actors)
                foreach (SceneComponentAsset component in actor.Components.Concat(actor.Compositions.SelectMany(c => c.Components)))
                {
                    Walk(component.Fields);
                    foreach (JsonObject data in component.Data)
                        Walk(data);
                }
            foreach (string guid in new[] { Settings.Pipeline, Settings.Mood, Settings.DispatchGraph })
                if (guid.Length > 0)
                    found.Add(guid);
            return found;
        }
    }
}
