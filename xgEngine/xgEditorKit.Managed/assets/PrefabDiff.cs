// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // The overrides that turn a resolved prefab into what an instance shows now. The live tree is the truth: edits made
    // anywhere (Inspector, gizmos, Hierarchy) are found by comparing it with the baseline on capture, so nothing has to
    // record them as they happen.
    public static class PrefabDiff
    {
        private const float Epsilon = 1e-5f;

        // live: the instance's actors parents first, Id = actor path, Parent = parent path (the root's parent is ignored).
        // keep: structural overrides that come first (addInstance entries whose root is still live). The root's name and
        // transform belong to the instance itself and never become overrides.
        public static List<PrefabOverride> Compute(PrefabResolved baseline, IReadOnlyList<SceneActorAsset> live, IEnumerable<PrefabOverride>? keep = null)
        {
            List<PrefabOverride> result = new();
            Dictionary<string, SceneActorAsset> byPath = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in live)
                byPath[actor.Id] = actor;
            if (keep is not null)
                foreach (PrefabOverride entry in keep)
                    if (entry.Op != PrefabOps.AddInstance || entry.Instance is null || live.Any(a => a.Id.StartsWith(entry.Instance.Id + "/", StringComparison.OrdinalIgnoreCase)))
                        result.Add(entry.Clone());

            foreach (PrefabResolvedActor source in baseline.Live)
            {
                if (byPath.ContainsKey(source.Path))
                    continue;
                if (source.Parent.Length > 0 && !byPath.ContainsKey(source.Parent))
                    continue;
                if (string.Equals(source.Path, baseline.Root, StringComparison.OrdinalIgnoreCase))
                    continue;
                result.Add(new PrefabOverride { Op = PrefabOps.RemoveActor, Target = source.Path });
            }

            foreach (SceneActorAsset actor in live)
            {
                bool root = string.Equals(actor.Id, baseline.Root, StringComparison.OrdinalIgnoreCase);
                if (baseline.Find(actor.Id) is not { Removed: false } source)
                {
                    if (root)
                        continue;
                    SceneActorAsset added = actor.Clone();
                    added.Parent = string.Empty;
                    added.Group = string.Empty;
                    result.Add(new PrefabOverride { Op = PrefabOps.AddActor, Parent = actor.Parent, Actor = added });
                    continue;
                }
                if (!root)
                {
                    if (actor.Name != source.Name)
                        result.Add(new PrefabOverride { Op = PrefabOps.Rename, Target = actor.Id, Name = actor.Name });
                    if (actor.Active != source.Actor.Active)
                        result.Add(PrefabOverride.SetActive(actor.Id, actor.Active));
                    if (!string.Equals(actor.Parent, source.Parent, StringComparison.OrdinalIgnoreCase))
                        result.Add(new PrefabOverride { Op = PrefabOps.Reparent, Target = actor.Id, Parent = actor.Parent });
                    if (actor.HasTransform)
                    {
                        Transform(result, actor.Id, "position", actor.Position, source.Actor.HasTransform ? source.Actor.Position : null);
                        Transform(result, actor.Id, "rotation", actor.Rotation, source.Actor.HasTransform ? source.Actor.Rotation : null);
                        Transform(result, actor.Id, "scale", actor.Scale, source.Actor.HasTransform ? source.Actor.Scale : null);
                    }
                }
                State(result, actor, source.Actor);
                Components(result, actor, source);
            }
            return result;
        }

        // Traits one by one and the layer, the root's too.
        private static void State(List<PrefabOverride> result, SceneActorAsset actor, SceneActorAsset source)
        {
            for (int bit = 0; bit < 32; bit++)
                if (((actor.Traits ^ source.Traits) & ActorTree.Settable & (NodeTraits)(1u << bit)) != 0)
                    result.Add(PrefabOverride.SetTrait(actor.Id, bit, (actor.Traits & (NodeTraits)(1u << bit)) != 0));
            if (actor.Layer != source.Layer)
                result.Add(PrefabOverride.SetLayer(actor.Id, actor.Layer));
        }

        private static void Transform(List<PrefabOverride> result, string target, string field, float[] value, float[]? before)
        {
            if (before is not null && value.Length == before.Length && value.Zip(before).All(p => MathF.Abs(p.First - p.Second) <= Epsilon))
                return;
            result.Add(PrefabOverride.SetField(target, PrefabResolved.TransformComponent, field, new JsonArray(value.Select(v => JSONNumber.Write(MathF.Round(v, 6))).ToArray())));
        }

        private static void Components(List<PrefabOverride> result, SceneActorAsset actor, PrefabResolvedActor source)
        {
            foreach (SceneComponentAsset before in source.Actor.Components)
                if (!actor.Components.Any(c => SameId(c.Id, before.Id)))
                    result.Add(new PrefabOverride { Op = PrefabOps.Remove, Target = actor.Id, Component = before.Id });
            foreach (SceneComponentAsset component in actor.Components)
            {
                SceneComponentAsset? before = source.Component(component.Id);
                if (before is null)
                {
                    result.Add(new PrefabOverride { Op = PrefabOps.Add, Target = actor.Id, NewComponent = component.Clone() });
                    continue;
                }
                Fields(result, actor.Id, component.Id, string.Empty, component.Fields, before.Fields);
                for (int i = 0; i < Math.Min(component.Data.Count, before.Data.Count); i++)
                    Fields(result, actor.Id, component.Id, $"data[{i}].", component.Data[i], before.Data[i]);
            }
            List<string> common = actor.Components.Select(c => c.Id).Where(id => source.Component(id) is not null).ToList();
            List<string> was = source.Actor.Components.Select(c => c.Id).Where(id => actor.Components.Any(c => SameId(c.Id, id))).ToList();
            if (!common.SequenceEqual(was, StringComparer.OrdinalIgnoreCase))
            {
                PrefabOverride order = new() { Op = PrefabOps.Order, Target = actor.Id };
                order.Components.AddRange(actor.Components.Select(c => c.Id));
                result.Add(order);
            }
        }

        private static void Fields(List<PrefabOverride> result, string target, string component, string prefix, JsonObject current, JsonObject before)
        {
            foreach ((string name, JsonNode? value) in current)
            {
                bool changed = before.ContainsKey(name) ? !JsonNode.DeepEquals(value, before[name]) : !IsDefault(value);
                if (changed)
                    result.Add(PrefabOverride.SetField(target, component, prefix + name, value?.DeepClone()));
            }
        }

        // Whether a captured field value is what a field the source never saved loads as: zero, false, empty, "None" or a
        // struct of such values. A field the source lacks is an override only when it holds something else (a submesh
        // entry added on the instance), so fields added to a type since the prefab was saved don't become overrides.
        public static bool IsDefault(JsonNode? value) => value switch
        {
            null => true,
            JsonObject typed when typed.ContainsKey("type") && typed.ContainsKey("value") => IsDefault(typed["value"]),
            JsonObject json => json.All(pair => IsDefault(pair.Value)),
            JsonArray array => array.Count == 0,
            JsonValue leaf when leaf.TryGetValue(out bool flag) => !flag,
            JsonValue leaf when leaf.TryGetValue(out string? text) => text.Length == 0 || text == "None" || text.Trim('0', '-').Length == 0,
            JsonValue leaf when leaf.TryGetValue(out double number) => number == 0.0,
            _ => false,
        };

        private static bool SameId(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        // The live tree a resolve describes: its live actors with paths as ids (what Compute compares against).
        public static List<SceneActorAsset> LiveTree(PrefabResolved resolved) =>
            resolved.Live.Where(a => a.Placeholder == PrefabPlaceholder.None).Select(a => a.Actor.Clone()).ToList();
    }
}
