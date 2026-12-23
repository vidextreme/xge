// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // A snapshot of copied actors and groups of one scene, enough to create them again after the sources changed or are
    // gone. Everything is named by scene ids; each copy gets new ones. The clipboard holds clips as JSON: a "format"
    // marker, a version, and per scene the groups and actors as in an .xcs file, with roots (the copied items in order),
    // worlds (world poses of actors whose parent wasn't copied) and prefabMembers. Only the actors are required.
    public sealed class ActorClip
    {
        public const string Format = "xge.actors";
        public const int CurrentVersion = 1;

        // The prefab actors of a copied instance: the scene id of each member with its path in the prefab. Nested ones are
        // members of instances inside it.
        public sealed record Instance(List<(string Id, string Path)> Members, List<(string Id, string Path)> Nested);

        // The copied items (actor or group ids) in Hierarchy order, without items inside another copied one.
        public List<string> Roots { get; } = new();
        // Every copied actor, parents first, and every copied group.
        public SceneAsset Content { get; } = new();
        // World poses of the actors whose parent wasn't copied.
        public Dictionary<string, TransformData> Worlds { get; } = new(StringComparer.OrdinalIgnoreCase);
        // By the scene id of the instance's root.
        public Dictionary<string, Instance> Instances { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static string ToJSON(IEnumerable<ActorClip> clips) => new JsonObject
        {
            ["format"] = Format,
            ["version"] = CurrentVersion,
            ["scenes"] = new JsonArray(clips.Select(c => (JsonNode)c.Write()).ToArray()),
        }.ToJsonString(JSONFile.Options) + "\r\n";

        // The clips of a text, null when it isn't a copy of actors. A copy that can't be used also gives null and adds
        // the reasons to errors.
        public static List<ActorClip>? FromJSON(string text, List<string> errors)
        {
            if (!text.Contains($"\"{Format}\"", StringComparison.Ordinal) || !text.AsSpan().TrimStart("\uFEFF \t\r\n").StartsWith("{"))
                return null;
            try
            {
                JsonNode? root = JsonNode.Parse(text.TrimStart('\uFEFF'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (root is not JsonObject document || PrefabJSON.Text(document["format"]) != Format)
                    return null;
                if (PrefabJSON.Int(document["version"]) is int version && version > CurrentVersion)
                {
                    errors.Add($"version {version} is newer than {CurrentVersion}");
                    return null;
                }
                List<ActorClip> clips = new();
                foreach (JsonNode? scene in document["scenes"] as JsonArray ?? new JsonArray())
                    if (scene is JsonObject json && Read(json, errors) is { Roots.Count: > 0 } clip)
                        clips.Add(clip);
                if (clips.Count == 0 && errors.Count == 0)
                    errors.Add("it has no actors or groups");
                return errors.Count == 0 ? clips : null;
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException or ArgumentException or OverflowException)
            {
                errors.Add(e.Message);
                return null;
            }
        }

        private JsonObject Write()
        {
            JsonObject json = new() { ["roots"] = new JsonArray(Roots.Select(r => (JsonNode)JsonValue.Create(r)).ToArray()) };
            JsonObject content = JsonNode.Parse(Content.ContentJSON())!.AsObject();
            foreach (string key in new[] { "groups", "actors" })
                if (content[key] is { } list)
                    json[key] = list.DeepClone();
            if (Worlds.Count > 0)
            {
                JsonObject worlds = new();
                foreach ((string id, TransformData w) in Worlds)
                    worlds[id] = PrefabJSON.Transform(new[] { w.PositionX, w.PositionY, w.PositionZ },
                        new[] { w.RotationX, w.RotationY, w.RotationZ, w.RotationW }, new[] { w.ScaleX, w.ScaleY, w.ScaleZ });
                json["worlds"] = worlds;
            }
            if (Instances.Count > 0)
            {
                JsonObject instances = new();
                foreach ((string id, Instance instance) in Instances)
                    instances[id] = new JsonObject { ["actors"] = Paths(instance.Members), ["nested"] = Paths(instance.Nested) };
                json["prefabMembers"] = instances;
            }
            return json;
        }

        private static JsonObject Paths(List<(string Id, string Path)> members)
        {
            JsonObject json = new();
            foreach ((string id, string path) in members)
                json[id] = path;
            return json;
        }

        private static List<(string Id, string Path)> Paths(JsonNode? json) =>
            json is JsonObject members ? members.Select(m => (m.Key, PrefabJSON.Text(m.Value))).Where(m => m.Item2.Length > 0).ToList() : new();

        private static ActorClip? Read(JsonObject json, List<string> errors)
        {
            ActorClip clip = new();
            SceneAsset content = SceneAsset.Parse(new JsonObject { ["groups"] = json["groups"]?.DeepClone(), ["actors"] = json["actors"]?.DeepClone() }.ToJsonString());
            foreach (SceneComponentAsset component in content.Actors.SelectMany(a => a.Components.Concat(a.Compositions.SelectMany(c => c.Components))))
                if (component.Id.Length == 0)
                    component.Id = SceneAsset.NewComponentId();

            int before = errors.Count;
            Dictionary<string, SceneGroupAsset> groups = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> actorIds = content.Actors.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroupAsset group in content.Groups)
            {
                if (!AssetMeta.IsValidGuid(group.Id))
                    errors.Add($"Group \"{group.Name}\" has no valid id");
                else if (actorIds.Contains(group.Id) || !groups.TryAdd(group.Id, group))
                    errors.Add($"Group id {group.Id} is used twice");
            }
            foreach (SceneGroupAsset group in content.Groups)
            {
                if (!groups.ContainsKey(group.Parent))
                    group.Parent = string.Empty;
                if (!actorIds.Contains(group.Owner))
                    group.Owner = string.Empty;
            }
            SceneAsset check = new();
            foreach (SceneActorAsset actor in content.Actors)
            {
                if (!groups.ContainsKey(actor.Group))
                    actor.Group = string.Empty;
                SceneActorAsset copy = actor.Clone();
                if (!actorIds.Contains(copy.Parent))
                    copy.Parent = string.Empty;
                check.Actors.Add(copy);
            }
            List<SceneActorAsset> ordered = check.Ordered(errors);
            if (errors.Count > before)
                return null;
            foreach (SceneActorAsset actor in ordered)
                clip.Content.Actors.Add(content.Find(actor.Id)!);
            clip.Content.Groups.AddRange(content.Groups);

            Dictionary<string, string> containers = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroupAsset group in content.Groups)
                containers[group.Id] = group.Parent.Length > 0 ? group.Parent : group.Owner;
            foreach (SceneActorAsset actor in content.Actors)
                containers[actor.Id] = actorIds.Contains(actor.Parent) ? actor.Parent : actor.Group;
            foreach (SceneGroupAsset group in content.Groups)
            {
                string container = group.Id;
                int steps = 0;
                while (container.Length > 0 && steps++ <= containers.Count)
                    container = containers[container];
                if (container.Length > 0)
                    errors.Add($"Group \"{group.Name}\" is inside itself");
            }
            if (errors.Count > before)
                return null;

            IEnumerable<string> listed = (json["roots"] as JsonArray ?? new JsonArray()).Select(PrefabJSON.Text);
            foreach (string id in listed.Concat(content.Groups.Select(g => g.Id)).Concat(clip.Content.Actors.Select(a => a.Id)).Distinct(StringComparer.OrdinalIgnoreCase))
                if (containers.TryGetValue(id, out string? container) && container.Length == 0)
                    clip.Roots.Add(id);

            foreach ((string id, JsonNode? value) in json["worlds"] as JsonObject ?? new JsonObject())
            {
                if (value is not JsonObject world || !actorIds.Contains(id))
                    continue;
                TransformData pose = TransformData.Identity;
                float[] position = PrefabJSON.Floats(world["position"], new[] { 0.0f, 0.0f, 0.0f });
                float[] rotation = PrefabJSON.Floats(world["rotation"], new[] { 0.0f, 0.0f, 0.0f, 1.0f });
                float[] scale = PrefabJSON.Floats(world["scale"], new[] { 1.0f, 1.0f, 1.0f });
                (pose.PositionX, pose.PositionY, pose.PositionZ) = (position[0], position[1], position[2]);
                (pose.RotationX, pose.RotationY, pose.RotationZ, pose.RotationW) = (rotation[0], rotation[1], rotation[2], rotation[3]);
                (pose.ScaleX, pose.ScaleY, pose.ScaleZ) = (scale[0], scale[1], scale[2]);
                clip.Worlds[id] = pose;
            }
            foreach (SceneActorAsset actor in content.Actors)
                if (PrefabLink.Of(actor) is not null)
                    clip.Instances[actor.Id] = new Instance(Paths(json["prefabMembers"]?[actor.Id]?["actors"]), Paths(json["prefabMembers"]?[actor.Id]?["nested"]));
            return clip;
        }
    }
}
