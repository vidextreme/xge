// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The display and saved order of an actor's components. Components live in several modules, so the live order is
    // grouped by module; the order the user picks is kept as (type, id) pairs: in the actor's scene (written to the
    // .xcs, whose file order the player loads in), or in memory for actors outside a scene. Update order never changes.
    public static class ComponentOrder
    {
        private static readonly Dictionary<ulong, List<(string Type, string Id)>> _loose = new();

        public static bool IsTransform(object component) => component.GetType().FullName == typeof(Transform).FullName;

        public static bool CanReorder(ActorID actor) =>
            actor.Value != 0 && !ArchetypeDriver.IsCompositionActor(actor) && !ActorEditorState.IsLockedInHierarchy(actor);

        // Why the actor's components can't be reordered, or null.
        public static string? BlockedReason(ActorID actor) =>
            ArchetypeDriver.IsCompositionActor(actor) ? "Composition Actors keep their archetype's order"
            : ActorEditorState.IsLockedInHierarchy(actor) ? "The actor is locked" : null;

        public static void Sort(ActorID actor, List<object> components)
        {
            if (Known(actor) is not { Count: > 0 } known)
                return;
            int start = components.Count > 0 && IsTransform(components[0]) ? 1 : 0;
            if (components.Count - start < 2)
                return;
            List<object> rest = components.GetRange(start, components.Count - start);
            Dictionary<object, string?> ids = MatchIds(rest, known);
            ComponentOrderModel.Sort(rest, c => ids[c], known.Select(k => k.Id).ToList());
            components.RemoveRange(start, rest.Count);
            components.AddRange(rest);
        }

        // Moves the component at `from` (an index into the displayed list) to `to`. Transform stays first.
        public static bool Move(ActorID actor, IReadOnlyList<object> components, int from, int to)
        {
            if (!CanReorder(actor))
                return false;
            List<object> list = components.ToList();
            bool pinned = list.Count > 0 && IsTransform(list[0]);
            if (!ComponentOrderModel.Move(list, from, to, pinned))
                return false;
            List<object> rest = pinned ? list.GetRange(1, list.Count - 1) : list;
            List<string> ids = ComponentIds.Bind(rest, Known(actor));
            Store(actor, rest.Select((c, i) => (TypeBridge.KeyOf(c.GetType()), ids[i])).ToList());
            int index = list.IndexOf(components[from]);
            Debug.Log($"[Debug] Inspector moved {components[from].GetType().Name} to {index} on {ActorTree.GetName(actor)}");
            return true;
        }

        // Each component's id, or for one without an id yet (recreated after play or a reload) the next unused stored id
        // of its type, without binding it: scene load matches unbound components itself.
        private static Dictionary<object, string?> MatchIds(List<object> components, List<(string Type, string Id)> known)
        {
            Dictionary<object, string?> ids = new(ReferenceEqualityComparer.Instance);
            HashSet<string> used = new(StringComparer.Ordinal);
            foreach (object component in components)
                if (ComponentIds.Get(component) is string id)
                {
                    ids[component] = id;
                    used.Add(id);
                }
            foreach (object component in components)
            {
                if (ids.ContainsKey(component))
                    continue;
                string type = TypeBridge.KeyOf(component.GetType());
                string? match = null;
                foreach ((string Type, string Id) entry in known)
                    if (entry.Type == type && used.Add(entry.Id))
                    {
                        match = entry.Id;
                        break;
                    }
                ids[component] = match;
            }
            return ids;
        }

        public static void Forget(ActorID actor) => _loose.Remove(actor.Value);

        private static List<(string Type, string Id)>? Known(ActorID actor)
        {
            if (SceneManager.SceneOf(actor) is { } scene)
                return scene.ComponentOrder.TryGetValue(actor.Value, out List<(string Type, string Id)>? order) ? order : null;
            return _loose.TryGetValue(actor.Value, out List<(string Type, string Id)>? loose) ? loose : null;
        }

        private static void Store(ActorID actor, List<(string Type, string Id)> order)
        {
            if (SceneManager.SceneOf(actor) is { } scene)
                scene.ComponentOrder[actor.Value] = order;
            else
            {
                if (_loose.Count > 256)
                    foreach (ulong stale in _loose.Keys.Where(k => ActorTree.GetName((ActorID)k).Length == 0).ToList())
                        _loose.Remove(stale);
                _loose[actor.Value] = order;
            }
        }
    }
}
