// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // Writes an instance's override into a prefab: into the prefab's own content when it targets one of its own actors,
    // into a nested instance's overrides when it targets a nested actor, into the overrides of a variant. The caller saves
    // the prefab; every instance then picks the change up and the applied override disappears from the instance.
    public static class PrefabApply
    {
        // Null when applied, else why not.
        public static string? Apply(PrefabAsset prefab, PrefabOverride entry)
        {
            if (prefab.IsVariant)
            {
                Merge(prefab.Overrides, entry.Clone());
                return null;
            }
            string path = entry.Op is PrefabOps.AddActor or PrefabOps.AddInstance ? entry.Parent : entry.Target;
            int slash = path.IndexOf('/');
            if (slash > 0)
            {
                string first = path[..slash];
                if (prefab.FindInstance(first) is not PrefabInstanceAsset instance)
                    return "The actor isn't in this prefab";
                if (entry.Op == PrefabOps.Reparent && !entry.Parent.StartsWith(first + "/", StringComparison.OrdinalIgnoreCase))
                    return "An actor can't move out of its nested prefab";
                Merge(instance.Overrides, Relative(entry, first + "/"));
                return null;
            }
            if (entry.Op != PrefabOps.AddActor && entry.Op != PrefabOps.AddInstance && prefab.Find(path) is null)
                return "The actor isn't in this prefab";
            return Own(prefab, entry);
        }

        private static string? Own(PrefabAsset prefab, PrefabOverride entry)
        {
            SceneActorAsset? actor = prefab.Find(entry.Target);
            switch (entry.Op)
            {
                case PrefabOps.Set when string.Equals(entry.Component, PrefabResolved.TransformComponent, StringComparison.OrdinalIgnoreCase):
                {
                    float[] value = PrefabJSON.Floats(entry.Value, entry.Field == "rotation" ? new[] { 0.0f, 0.0f, 0.0f, 1.0f } : entry.Field == "scale" ? new[] { 1.0f, 1.0f, 1.0f } : new float[3]);
                    actor!.HasTransform = true;
                    switch (entry.Field)
                    {
                        case "position": actor.Position = value; break;
                        case "rotation": actor.Rotation = value; break;
                        case "scale": actor.Scale = value; break;
                        default: return "Unknown transform field";
                    }
                    return null;
                }
                case PrefabOps.Set:
                    return Component(actor!, entry.Component) is SceneComponentAsset component && PrefabResolver.SetField(component, entry.Field, entry.Value)
                        ? null : "The field isn't in this prefab";
                case PrefabOps.Add:
                    if (entry.NewComponent is null || Component(actor!, entry.NewComponent.Id) is not null)
                        return "The component is already there";
                    actor!.Components.Add(entry.NewComponent.Clone());
                    return null;
                case PrefabOps.Remove:
                    return Component(actor!, entry.Component) is SceneComponentAsset removed && actor!.Components.Remove(removed) ? null : "The component isn't in this prefab";
                case PrefabOps.AddActor:
                    if (entry.Actor is null || prefab.Find(entry.Parent) is null)
                        return "The parent isn't in this prefab";
                    if (prefab.Find(entry.Actor.Id) is not null)
                        return "The actor is already there";
                    SceneActorAsset added = entry.Actor.Clone();
                    added.Parent = entry.Parent;
                    prefab.Actors.Add(added);
                    return null;
                case PrefabOps.RemoveActor:
                {
                    if (string.Equals(entry.Target, prefab.Root, StringComparison.OrdinalIgnoreCase))
                        return "The root can't be removed";
                    HashSet<string> gone = new(StringComparer.OrdinalIgnoreCase) { entry.Target };
                    for (bool grew = true; grew;)
                    {
                        grew = false;
                        foreach (SceneActorAsset child in prefab.Actors)
                            if (gone.Contains(child.Parent) && gone.Add(child.Id))
                                grew = true;
                    }
                    prefab.Actors.RemoveAll(a => gone.Contains(a.Id));
                    prefab.Instances.RemoveAll(i => gone.Contains(i.Parent));
                    prefab.Parameters.RemoveAll(p => gone.Contains(p.Target.Split('/')[0]));
                    prefab.Locked.RemoveAll(p => gone.Contains(p.Target.Split('/')[0]));
                    return null;
                }
                case PrefabOps.AddInstance:
                    if (entry.Instance is null || prefab.Find(entry.Parent) is null)
                        return "The parent isn't in this prefab";
                    if (prefab.FindInstance(entry.Instance.Id) is not null)
                        return "The instance is already there";
                    PrefabInstanceAsset nested = entry.Instance.Clone();
                    nested.Parent = entry.Parent;
                    prefab.Instances.Add(nested);
                    return null;
                case PrefabOps.Rename:
                    actor!.Name = entry.Name;
                    return null;
                case PrefabOps.Active or PrefabOps.Trait or PrefabOps.Layer:
                    return PrefabOverride.ApplyState(actor!, entry) ? null : "Unknown trait or layer";
                case PrefabOps.Reparent:
                    if (string.Equals(entry.Target, prefab.Root, StringComparison.OrdinalIgnoreCase))
                        return "The root can't be moved";
                    if (prefab.Find(entry.Parent) is null)
                        return "An actor can't move into a nested prefab";
                    actor!.Parent = entry.Parent;
                    if (entry.Order is int order)
                        actor.Order = order;
                    return null;
                case PrefabOps.Order:
                {
                    List<SceneComponentAsset> sorted = entry.Components.Select(id => Component(actor!, id)).OfType<SceneComponentAsset>().Distinct().ToList();
                    sorted.AddRange(actor!.Components.Where(c => !sorted.Contains(c)));
                    actor.Components.Clear();
                    actor.Components.AddRange(sorted);
                    return null;
                }
                default:
                    return $"Unknown op \"{entry.Op}\"";
            }
        }

        private static SceneComponentAsset? Component(SceneActorAsset actor, string id) =>
            actor.Components.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

        // Adds an override to a list; a later set of the same field, rename or order of the same actor replaces the old one.
        public static void Merge(List<PrefabOverride> overrides, PrefabOverride entry)
        {
            overrides.RemoveAll(o => o.Op == entry.Op && string.Equals(o.Target, entry.Target, StringComparison.OrdinalIgnoreCase) && entry.Op switch
            {
                PrefabOps.Set => string.Equals(o.Component, entry.Component, StringComparison.OrdinalIgnoreCase) && o.Field == entry.Field,
                PrefabOps.Trait => o.Field == entry.Field,
                PrefabOps.Rename or PrefabOps.Order or PrefabOps.Reparent or PrefabOps.Active or PrefabOps.Layer => true,
                _ => false,
            });
            overrides.Add(entry);
        }

        // The override with a path prefix taken off its target and parent.
        public static PrefabOverride Relative(PrefabOverride entry, string prefix)
        {
            PrefabOverride copy = entry.Clone();
            if (copy.Target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                copy.Target = copy.Target[prefix.Length..];
            if (copy.Parent.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                copy.Parent = copy.Parent[prefix.Length..];
            return copy;
        }

        // A short description of an override for lists and menus ("MaxHealth", "+ Shield", "- Antenna").
        public static string Describe(PrefabOverride entry, Func<string, string> actorName) => entry.Op switch
        {
            PrefabOps.Set => $"{actorName(entry.Target)} · {(entry.Component == PrefabResolved.TransformComponent ? "Transform." : string.Empty)}{entry.Field}",
            PrefabOps.Add => $"{actorName(entry.Target)} + {entry.NewComponent?.Type.Split(',')[0].Split('.').Last() ?? "component"}",
            PrefabOps.Remove => $"{actorName(entry.Target)} - component",
            PrefabOps.AddActor => $"+ {entry.Actor?.Name ?? "actor"}",
            PrefabOps.RemoveActor => $"- {actorName(entry.Target)}",
            PrefabOps.AddInstance => $"+ {entry.Instance?.Name ?? "prefab"}",
            PrefabOps.Rename => $"{actorName(entry.Target)} renamed to {entry.Name}",
            PrefabOps.Active => $"{actorName(entry.Target)} {(PrefabOverride.ActiveValue(entry) ? "activated" : "deactivated")}",
            PrefabOps.Trait => $"{actorName(entry.Target)} {TraitChange(entry)}",
            PrefabOps.Layer => $"{actorName(entry.Target)} on layer {LayerProjectSettings.Active.Name((int)(PrefabOverride.LayerValue(entry) ?? 0))}",
            PrefabOps.Reparent => $"{actorName(entry.Target)} moved",
            PrefabOps.Order => $"{actorName(entry.Target)} component order",
            _ => entry.Op,
        };

        private static string TraitChange(PrefabOverride entry)
        {
            bool on = PrefabOverride.ActiveValue(entry);
            NodeTraits trait = PrefabOverride.TraitOf(entry);
            return trait == NodeTraits.IgnoreNavigation ? on ? "left out of the navmesh" : "included in the navmesh"
                : $"{(on ? "gets" : "loses")} {TraitProjectSettings.Active.Name(System.Numerics.BitOperations.TrailingZeroCount((uint)trait))}";
        }
    }
}
