// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Names the change between two captures of a scene for the History panel ("Rename Crate to Box",
    // "Set Light.Intensity = 2.5", "Remove 3 Actors").
    public static class SceneDiff
    {
        private const int MaxValueLength = 28;

        public static string Describe(SceneAsset before, SceneAsset after)
        {
            Dictionary<string, SceneActorAsset> was = before.Actors.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, SceneActorAsset> now = after.Actors.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
            List<SceneActorAsset> added = after.Actors.Where(a => !was.ContainsKey(a.Id)).ToList();
            List<SceneActorAsset> removed = before.Actors.Where(a => !now.ContainsKey(a.Id)).ToList();
            if (added.Count > 0 && removed.Count == 0)
                return Count("Create", Roots(added));
            if (removed.Count > 0 && added.Count == 0)
                return Count("Remove", Roots(removed));
            if (added.Count > 0)
                return "Edit Scene";

            List<(SceneActorAsset Was, SceneActorAsset Now)> changed = after.Actors
                .Select(a => (Was: was[a.Id], Now: a))
                .Where(p => Json(p.Was) != Json(p.Now))
                .ToList();
            if (changed.Count == 1)
                return DescribeActor(changed[0].Was, changed[0].Now);
            if (changed.Count > 1)
            {
                List<string?> labels = changed.Select(p => LabelChange(p.Was, p.Now)).Distinct().ToList();
                if (labels is [string label])
                    return $"{label} {changed.Count} Actors";
                if (changed.All(p => OnlyTransform(p.Was, p.Now)))
                    return $"Move {changed.Count} Actors";
                if (changed.All(p => p.Was.Parent != p.Now.Parent || p.Was.Group != p.Now.Group || p.Was.Order != p.Now.Order))
                    return $"Move {changed.Count} Actors in Hierarchy";
                return $"Edit {changed.Count} Actors";
            }
            return DescribeContainers(before, after);
        }

        private static string DescribeActor(SceneActorAsset was, SceneActorAsset now)
        {
            string name = Name(now);
            if (was.Name != now.Name)
                return $"Rename {Name(was)} to {name}";
            if (was.Parent != now.Parent)
                return $"Reparent {name}";
            if (was.Group != now.Group)
                return now.Group.Length > 0 ? $"Move {name} to Group" : $"Remove {name} from Group";
            if (OnlyTransform(was, now))
            {
                bool moved = !was.Position.SequenceEqual(now.Position);
                bool rotated = !was.Rotation.SequenceEqual(now.Rotation);
                bool scaled = !was.Scale.SequenceEqual(now.Scale);
                if (was.HasTransform != now.HasTransform)
                    return now.HasTransform ? $"Add Transform to {name}" : $"Remove Transform from {name}";
                return (moved ? 1 : 0) + (rotated ? 1 : 0) + (scaled ? 1 : 0) > 1 ? $"Transform {name}"
                    : rotated ? $"Rotate {name}" : scaled ? $"Scale {name}" : $"Move {name}";
            }
            if (was.Active != now.Active)
                return now.Active ? $"Activate {name}" : $"Deactivate {name}";
            if (LabelChange(was, now) is string label)
                return $"{label} {name}";
            if (was.Hidden != now.Hidden)
                return now.Hidden ? $"Hide {name}" : $"Show {name}";
            if (was.Locked != now.Locked)
                return now.Locked ? $"Lock {name}" : $"Unlock {name}";
            if (was.Icon != now.Icon || was.IconColor != now.IconColor)
                return $"Change Icon of {name}";
            if (was.Order != now.Order)
                return $"Reorder {name}";
            if (DescribeOverrides(was, now, name) is string overrides)
                return overrides;
            return DescribeComponents(was, now, name);
        }

        // "Add Flammable to" or "Set Layer Props on" when one trait or the layer changed.
        private static string? LabelChange(SceneActorAsset was, SceneActorAsset now)
        {
            uint traits = (uint)((was.Traits ^ now.Traits) & ActorTree.Settable);
            if (was.Layer != now.Layer)
                return traits == 0 ? $"Set Layer {LayerProjectSettings.Active.Name((int)now.Layer)} on" : null;
            return BitOperations.PopCount(traits) == 1 ? TraitChange(BitOperations.TrailingZeroCount(traits), ((uint)now.Traits & traits) != 0) : traits == 0 ? null : "Edit Traits of";
        }

        private static string TraitChange(int trait, bool set) => (NodeTraits)(1u << trait) == NodeTraits.IgnoreNavigation
            ? set ? "Remove Navmesh from" : "Add Navmesh to"
            : set ? $"Add {TraitProjectSettings.Active.Name(trait)} to" : $"Remove {TraitProjectSettings.Active.Name(trait)} from";

        // A prefab instance's own override list changed (its members' edits are stored there, not in its components).
        private static string? DescribeOverrides(SceneActorAsset was, SceneActorAsset now, string name)
        {
            PrefabLink? before = PrefabLink.Of(was);
            PrefabLink? after = PrefabLink.Of(now);
            if (before is null != after is null)
                return after is not null ? $"Convert {name} to Prefab" : $"Unpack Prefab {name}";
            if (before is null || after is null)
                return null;
            static string Key(PrefabOverride o) => $"{o.Op}|{o.Target}|{o.Component}|{o.Field}";
            Dictionary<string, string> old = before.Overrides.GroupBy(Key).ToDictionary(g => g.Key, g => g.Last().ToJSON().ToJsonString());
            List<PrefabOverride> added = after.Overrides.Where(o => !old.TryGetValue(Key(o), out string? json) || json != o.ToJSON().ToJsonString()).ToList();
            int removed = before.Overrides.Select(Key).Distinct().Count(k => !after.Overrides.Any(o => Key(o) == k));
            if (added.Count == 0 && removed == 0)
                return null;
            if (added.Count == 0)
                return removed == 1 ? $"Revert Override on {name}" : $"Revert {removed} Overrides on {name}";
            List<string> materials = added.Where(o => o.Field.Contains("Material") || o.Field.Contains("Submesh"))
                .Select(o => MaterialName(FindReference(o.Value))).Distinct().ToList();
            if (materials.Count > 0 && added.All(o => o.Field.Contains("Material") || o.Field.Contains("Submesh")))
            {
                List<string> named = materials.Where(m => m.Length > 0).ToList();
                return named.Count == 1 ? $"Set Material of {name} to {named[0]}" : $"Change Materials of {name}";
            }
            if (added.Count == 1 && added[0].Op == PrefabOps.Trait && PrefabOverride.TraitOf(added[0]) is not NodeTraits.None and var trait)
                return $"{TraitChange(BitOperations.TrailingZeroCount((uint)trait), added[0].Value is JsonValue flag && flag.TryGetValue(out bool set) && set)} {name}";
            if (added.Count == 1 && added[0].Op == PrefabOps.Layer && PrefabOverride.LayerValue(added[0]) is uint layer)
                return $"Set Layer {LayerProjectSettings.Active.Name((int)layer)} on {name}";
            if (added.Count == 1 && removed == 0 && added[0].Field.Length > 0)
                return $"Override {added[0].Field.Split('.').Last()} on {name}";
            return $"Edit Overrides of {name}";
        }

        // The first material reference inside a captured value: the value itself, or a "Material" field in it.
        private static JsonNode? FindReference(JsonNode? value)
        {
            JsonNode? inner = value is JsonObject typed && typed.ContainsKey("type") ? typed["value"] : value;
            if (inner is JsonObject json)
            {
                if (json.ContainsKey("Guid"))
                    return inner;
                if (json["Material"] is JsonNode material)
                    return material;
            }
            return null;
        }

        private static string DescribeComponents(SceneActorAsset was, SceneActorAsset now, string name)
        {
            Dictionary<string, SceneComponentAsset> before = was.Components.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, SceneComponentAsset> after = now.Components.ToDictionary(c => c.Id, StringComparer.OrdinalIgnoreCase);
            List<SceneComponentAsset> added = now.Components.Where(c => !before.ContainsKey(c.Id)).ToList();
            List<SceneComponentAsset> removed = was.Components.Where(c => !after.ContainsKey(c.Id)).ToList();
            if (added.Count == 1 && removed.Count == 0)
                return $"Add Component {TypeName(added[0].Type)}";
            if (removed.Count == 1 && added.Count == 0)
                return $"Remove Component {TypeName(removed[0].Type)}";
            if (added.Count > 0 || removed.Count > 0)
                return $"Edit Components of {name}";
            List<SceneComponentAsset> edited = now.Components
                .Where(c => SceneAsset.ComponentJSON(c).ToJsonString() != SceneAsset.ComponentJSON(before[c.Id]).ToJsonString())
                .ToList();
            if (edited.Count == 0)
                return was.Components.Select(c => c.Id).SequenceEqual(now.Components.Select(c => c.Id)) ? $"Edit {name}" : $"Reorder Components of {name}";
            if (edited.Count > 1)
                return $"Edit {edited.Count} Components of {name}";
            SceneComponentAsset component = edited[0];
            string type = TypeName(component.Type);
            List<(string Path, JsonNode? Value)> fields = new();
            ChangedFields(string.Empty, before[component.Id].Fields, component.Fields, fields);
            for (int i = 0; i < component.Data.Count; i++)
            {
                JsonObject old = i < before[component.Id].Data.Count ? before[component.Id].Data[i] : new JsonObject();
                ChangedFields(component.Data.Count > 1 ? $"[{i}]." : string.Empty, old, component.Data[i], fields);
            }
            if (MaterialChange(fields, component, name) is string material)
                return material;
            if (fields.Count == 1)
                return $"Set {type}.{fields[0].Path} = {Value(fields[0].Value)}";
            return $"Edit {type} on {name}";
        }

        // "Set Material of Floor to Blue" when every changed field is a material reference or submesh bookkeeping.
        private static string? MaterialChange(List<(string Path, JsonNode? Value)> fields, SceneComponentAsset component, string name)
        {
            if (!fields.Any(f => f.Path.Contains(".Material.") || f.Path.StartsWith("Material.", StringComparison.Ordinal))
                || fields.Any(f => !f.Path.Contains("Material") && !f.Path.Contains("Submesh")))
                return null;
            List<string> materials = new();
            foreach ((string path, _) in fields)
            {
                string[] parts = path.Split('.');
                int at = Array.IndexOf(parts, "Material");
                if (at < 0)
                    continue;
                JsonNode? node = Root(component, parts[0]);
                for (int i = 1; i <= at && node is not null; i++)
                    node = node[parts[i]];
                materials.Add(MaterialName(node));
            }
            materials = materials.Distinct().ToList();
            return materials.Count == 1 && materials[0].Length > 0 ? $"Set Material of {name} to {materials[0]}" : $"Change Materials of {name}";
        }

        private static JsonNode? Root(SceneComponentAsset component, string head)
        {
            if (head.StartsWith('[') && int.TryParse(head.AsSpan(1, head.IndexOf(']') - 1), out int index) && index < component.Data.Count)
                return component.Data[index];
            return component.Data.Count == 1 ? component.Data[0][head] : component.Fields[head];
        }

        private static string MaterialName(JsonNode? reference)
        {
            JsonNode? value = reference is JsonObject typed && typed.ContainsKey("type") ? typed["value"] : reference;
            if (value?["Guid"] is not JsonObject guid || guid["Hi"] is not JsonValue hi || guid["Lo"] is not JsonValue lo
                || !hi.TryGetValue(out ulong high) || !lo.TryGetValue(out ulong low))
                return string.Empty;
            if (high == 0 && low == 0)
                return "Default";
            return ProjectService.Assets?.PathOf($"{high:x16}{low:x16}") is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : string.Empty;
        }

        private static void ChangedFields(string prefix, JsonObject before, JsonObject after, List<(string, JsonNode?)> into)
        {
            foreach ((string key, JsonNode? value) in after)
            {
                JsonNode? old = before[key];
                if (old?.ToJsonString() == value?.ToJsonString())
                    continue;
                if (old is JsonObject oldObject && value is JsonObject newObject)
                    ChangedFields($"{prefix}{key}.", oldObject, newObject, into);
                else
                    into.Add(($"{prefix}{key}", value));
            }
            foreach ((string key, _) in before)
                if (!after.ContainsKey(key))
                    into.Add(($"{prefix}{key}", null));
        }

        private static string? DescribeSettings(SceneSettingsAsset was, SceneSettingsAsset now)
        {
            if (was.ToJSON()?.ToJsonString() == now.ToJSON()?.ToJsonString())
                return null;
            static string NameOf(string guid) => guid.Length == 0 ? "None" : ProjectService.Assets?.PathOf(guid) is string path ? AssetNames.DisplayName(path) : "Missing";
            bool pipeline = was.Pipeline != now.Pipeline, mood = was.Mood != now.Mood, graph = was.DispatchGraph != now.DispatchGraph;
            if (graph && !pipeline && !mood)
                return $"Set Scene Dispatch Graph to {NameOf(now.DispatchGraph)}";
            return mood && !pipeline ? $"Set Scene Mood to {NameOf(now.Mood)}" : pipeline && !mood ? $"Set Scene Pipeline to {NameOf(now.Pipeline)}" : "Edit Scene Settings";
        }

        private static string DescribeContainers(SceneAsset before, SceneAsset after)
        {
            if (DescribeSettings(before.Settings, after.Settings) is string settings)
                return settings;
            Dictionary<string, SceneGroupAsset> was = before.Groups.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, SceneGroupAsset> now = after.Groups.ToDictionary(g => g.Id, StringComparer.OrdinalIgnoreCase);
            List<SceneGroupAsset> added = after.Groups.Where(g => !was.ContainsKey(g.Id)).ToList();
            List<SceneGroupAsset> removed = before.Groups.Where(g => !now.ContainsKey(g.Id)).ToList();
            if (added.Count == 1 && removed.Count == 0)
                return $"Create Group {added[0].Name}";
            if (removed.Count == 1 && added.Count == 0)
                return $"Remove Group {removed[0].Name}";
            if (added.Count > 0 || removed.Count > 0)
                return "Edit Groups";
            List<(SceneGroupAsset Was, SceneGroupAsset Now)> changed = after.Groups.Select(g => (Was: was[g.Id], Now: g))
                .Where(p => !Same(p.Was, p.Now)).ToList();
            if (changed.Count == 1)
            {
                (SceneGroupAsset old, SceneGroupAsset group) = changed[0];
                if (old.Name != group.Name)
                    return $"Rename Group {old.Name} to {group.Name}";
                if (old.Hidden != group.Hidden)
                    return group.Hidden ? $"Hide Group {group.Name}" : $"Show Group {group.Name}";
                if (old.Locked != group.Locked)
                    return group.Locked ? $"Lock Group {group.Name}" : $"Unlock Group {group.Name}";
                if (old.Note != group.Note)
                    return $"Edit Note of {group.Name}";
                if (old.Parent != group.Parent || old.Owner != group.Owner)
                    return $"Move Group {group.Name}";
                if (old.Icon != group.Icon || old.IconColor != group.IconColor)
                    return $"Change Icon of {group.Name}";
                return $"Reorder Group {group.Name}";
            }
            if (changed.Count > 1)
                return $"Edit {changed.Count} Groups";
            if (before.Hidden != after.Hidden)
                return after.Hidden ? "Hide Scene" : "Show Scene";
            if (before.Locked != after.Locked)
                return after.Locked ? "Lock Scene" : "Unlock Scene";
            return "Edit Scene";
        }

        private static bool Same(SceneGroupAsset a, SceneGroupAsset b) =>
            a.Name == b.Name && a.Parent == b.Parent && a.Owner == b.Owner && a.Order == b.Order && a.Note == b.Note
            && a.Hidden == b.Hidden && a.Locked == b.Locked && a.Icon == b.Icon && a.IconColor == b.IconColor;

        private static bool OnlyTransform(SceneActorAsset was, SceneActorAsset now)
        {
            SceneActorAsset copy = now.Clone();
            copy.HasTransform = was.HasTransform;
            copy.Position = was.Position;
            copy.Rotation = was.Rotation;
            copy.Scale = was.Scale;
            return Json(copy) == Json(was);
        }

        private static List<SceneActorAsset> Roots(List<SceneActorAsset> actors)
        {
            HashSet<string> ids = new(actors.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
            return actors.Where(a => !ids.Contains(a.Parent)).ToList();
        }

        private static string Count(string verb, List<SceneActorAsset> roots) =>
            roots.Count == 1 ? $"{verb} {Name(roots[0])}" : $"{verb} {roots.Count} Actors";

        private static string Name(SceneActorAsset actor) => actor.Name.Length > 0 ? actor.Name : "Actor";

        private static string Json(SceneActorAsset actor) => SceneAsset.ActorJSON(actor).ToJsonString();

        private static string TypeName(string typeKey)
        {
            string full = typeKey.Split(',')[0].Trim();
            int dot = full.LastIndexOf('.');
            return dot >= 0 ? full[(dot + 1)..] : full;
        }

        private static string Value(JsonNode? value)
        {
            string text = value switch
            {
                null => "none",
                JsonValue number when number.GetValueKind() == JsonValueKind.Number && number.TryGetValue(out double d) =>
                    Math.Round(d, 3).ToString(CultureInfo.InvariantCulture),
                JsonValue str when str.GetValueKind() == JsonValueKind.String => str.GetValue<string>(),
                JsonArray array when array.Count <= 4 && array.All(a => a is JsonValue v && v.GetValueKind() == JsonValueKind.Number) =>
                    "(" + string.Join(", ", array.Select(a => Math.Round(a!.GetValue<double>(), 3).ToString(CultureInfo.InvariantCulture))) + ")",
                _ => value.ToJsonString(),
            };
            return text.Length > MaxValueLength ? text[..(MaxValueLength - 3)] + "..." : text;
        }
    }
}
