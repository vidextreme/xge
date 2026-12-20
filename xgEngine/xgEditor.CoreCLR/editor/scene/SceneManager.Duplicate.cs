// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Copies of scene actors.
    public static partial class SceneManager
    {
        // Drivers made by Duplicate: their instance overrides still wait for the Composition Actors, but the scene's
        // capture already has them, so undo doesn't wait for them.
        private static readonly HashSet<ulong> _duplicated = new();

        // Why an actor can't be duplicated, or null.
        public static string? DuplicateBlockedReason(ActorID actor)
        {
            if (PlayMode.IsActive)
                return "Stop play mode first";
            if (ArchetypeDriver.IsCompositionActor(actor))
                return "Composition Actors belong to their object";
            if (SceneOf(actor) is null)
                return "Only scene actors can be duplicated";
            return ActorPlace.Beside(actor).IsLocked ? $"{ActorPlace.Beside(actor).Path} is locked" : null;
        }

        // Copies actors with everything under them (components, groups, prefab instances with their overrides), each next
        // to its source with a free name. Actors under another one of the list are copied with it. References between
        // copied actors point to the copies; references to other actors stay. Returns the copies of the top actors.
        public static List<ActorID> Duplicate(IEnumerable<ActorID> actors)
        {
            List<ActorID> copies = new();
            if (Blocked("duplicate scene actors"))
                return copies;
            List<ActorID> wanted = actors.Distinct().ToList();
            foreach (IGrouping<EditorScene, ActorID> sources in wanted.Where(a => DuplicateBlockedReason(a) is null)
                .Where(a => !wanted.Any(other => other.Value != a.Value && IsSelfOrAncestor(other, a))).GroupBy(a => SceneOf(a)!))
                copies.AddRange(Duplicate(sources.Key, sources.ToList()));
            return copies;
        }

        private static List<ActorID> Duplicate(EditorScene scene, List<ActorID> sources)
        {
            SceneAsset captured = new();
            List<string> roots = new();
            foreach (ActorID source in sources)
            {
                roots.Add(scene.IdOf(source)!);
                CaptureTree(scene, captured, source, ActorTree.GetParent(source) is { } parent ? scene.IdOf(parent) ?? string.Empty : string.Empty);
            }

            Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in captured.Actors)
                ids[actor.Id] = SceneAsset.NewActorId();
            List<SceneGroup> groups = scene.Groups.Where(g => scene.OwnerOf(g) is var owner && owner != 0
                && scene.IdOf(new ActorID(owner)) is string id && ids.ContainsKey(id)).ToList();
            foreach (SceneGroup group in groups)
                ids[group.Id] = AssetMeta.NewGuid();
            Dictionary<string, Dictionary<string, string>> links = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in captured.Actors)
                if (PrefabLink.Of(actor) is { } link && scene.Members.FirstOrDefault(m => m.Value == actor.Id) is { Key: not 0 } member
                    && PrefabInstances.OfRoot(new ActorID(member.Key)) is { } instance)
                    links[actor.Id] = NewMemberIds(scene, instance, link, ids);

            List<SceneActorAsset> ordered = new();
            foreach (SceneActorAsset actor in captured.Actors)
            {
                SceneActorAsset source = actor.Clone();
                JsonNode? link = source.Extra[PrefabLink.Key]?.DeepClone();
                source.Extra.Remove(PrefabLink.Key);
                SceneActorAsset copy = SceneAsset.ParseActor(JsonNode.Parse(WithIds(SceneAsset.ActorJSON(source).ToJsonString(), ids))!.AsObject());
                if (link is not null)
                    copy.Extra[PrefabLink.Key] = JsonNode.Parse(WithIds(link.ToJsonString(), links.GetValueOrDefault(actor.Id) ?? new()));
                if (roots.Contains(actor.Id))
                {
                    copy.Locked = false;
                    copy.Order = null;
                }
                ordered.Add(copy);
            }

            Dictionary<string, ActorID> created = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong runtime, string id) in scene.Members)
                created[id] = new ActorID(runtime);
            Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroup group in groups)
            {
                string id = ids[group.Id];
                scene.Groups.Add(new SceneGroup
                {
                    Id = id, Name = group.Name, Parent = ids.GetValueOrDefault(group.Parent) ?? group.Parent, Order = group.Order, Note = group.Note,
                    Hidden = group.Hidden, Locked = group.Locked, Icon = group.Icon,
                });
                if (group.Parent.Length == 0)
                    owners[id] = ids[scene.IdOf(new ActorID(group.Owner))!];
            }
            foreach (var key in _pendingOverrides.Keys.Where(k => !ActorRegistry.TryGet(new ActorID(k.Driver), out _)).ToArray())
                _pendingOverrides.Remove(key);
            _duplicated.RemoveWhere(driver => _pendingOverrides.Keys.All(k => k.Driver != driver));
            HashSet<ulong> waiting = _pendingOverrides.Keys.Select(k => k.Driver).ToHashSet();
            CreateActors(scene, ordered, created);
            RestoreGroups(scene, scene.Name, ordered, created, owners);
            _duplicated.UnionWith(_pendingOverrides.Keys.Select(k => k.Driver).Where(driver => !waiting.Contains(driver)));

            List<ActorID> copies = new();
            for (int i = 0; i < sources.Count; i++)
            {
                ActorID source = sources[i];
                ActorID copy = created[ids[roots[i]]];
                ActorID? parent = ActorTree.GetParent(source);
                if (parent is { } under && ActorTree.GetParent(copy)?.Value != under.Value)
                    ActorTree.SetParent(copy, under, false);
                if (ActorRegistry.TryGet(copy, out Actor? owned))
                    owned.Name = FreeName(ActorTree.GetName(source), parent, copy);
                MoveItems(scene, new object[] { copy }, parent?.Value ?? 0, scene.GroupIdOf(source) ?? string.Empty, source, true);
                copies.Add(copy);
            }
            ActorEditorState.ContainersChanged();
            Touch(scene);
            Debug.Log($"[Scenes] Duplicated {string.Join(", ", sources.Take(3).Select(ActorTree.GetName))}{(sources.Count > 3 ? $" and {sources.Count - 3} more" : string.Empty)}: {ordered.Count} actor(s)");
            return copies;
        }

        // Adds the new scene ids of an instance's members to ids, and returns the ids to replace inside its link. A link
        // names the prefab's own actors by their prefab ids, which can equal scene ids (a prefab made from scene actors),
        // so only actors added to the instance and actors outside it are replaced there.
        private static Dictionary<string, string> NewMemberIds(EditorScene scene, PrefabInstance instance, PrefabLink link, Dictionary<string, string> ids)
        {
            Dictionary<string, string> added = new(StringComparer.OrdinalIgnoreCase);
            HashSet<string> actors = new(StringComparer.OrdinalIgnoreCase);
            foreach (PrefabOverride entry in link.Overrides)
            {
                if (entry.Op == PrefabOps.AddActor && entry.Actor is { } actor && actors.Add(actor.Id))
                    added[actor.Id] = SceneAsset.NewActorId();
                else if (entry.Op == PrefabOps.AddInstance && entry.Instance is { } nested)
                    added[nested.Id] = SceneAsset.NewActorId();
            }
            string root = ids[instance.SceneId];
            void Add(ActorID member, string path)
            {
                if (member.Value != instance.Root.Value && scene.IdOf(member) is string id)
                    ids[id] = actors.Contains(path) ? added[path] : PrefabLink.MemberId(root, WithIds(path, added));
            }
            foreach ((string path, ActorID member) in instance.Actors)
                Add(member, path);
            foreach (PrefabInstance inner in PrefabInstances.All.Where(i => i.Root.Value != instance.Root.Value && IsSelfOrAncestor(instance.Root, i.Root)))
                foreach ((string path, ActorID member) in inner.Actors)
                    Add(member, inner.SceneId + "/" + path);

            Dictionary<string, string> inside = new(added, StringComparer.OrdinalIgnoreCase);
            foreach ((string id, string replacement) in ids)
                if (!instance.Actors.ContainsKey(id))
                    inside.TryAdd(id, replacement);
            return inside;
        }

        private static string WithIds(string text, Dictionary<string, string> ids) =>
            ActorIdPattern().Replace(text, match => ids.TryGetValue(match.Value, out string? id) ? id : match.Value);

        [GeneratedRegex("[0-9a-fA-F]{32}")]
        private static partial Regex ActorIdPattern();

        // "Crate", "Crate (1)", "Crate (2)", ...: the first one no sibling has.
        private static string FreeName(string name, ActorID? parent, ActorID self)
        {
            List<ActorID> siblings = new();
            if (parent is { } under)
                ActorTree.GetChildren(under, siblings);
            else
                ActorTree.GetRoots(siblings);
            HashSet<string> taken = siblings.Where(s => s.Value != self.Value).Select(ActorTree.GetName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Match numbered = Regex.Match(name, @"^(.*\S) \(\d+\)$");
            string stem = numbered.Success ? numbered.Groups[1].Value : name;
            int number = 1;
            while (taken.Contains($"{stem} ({number})"))
                number++;
            return $"{stem} ({number})";
        }
    }
}
