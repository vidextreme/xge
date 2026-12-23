// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Copy, paste and duplicate of scene actors and groups.
    public static partial class SceneManager
    {
        // Drivers made by a copy: their instance overrides still wait for the Composition Actors, but the scene's
        // capture already has them, so undo doesn't wait for them.
        private static readonly HashSet<ulong> _duplicated = new();
        // What Copy took or the last Paste read, one clip per scene. Copy also puts it on the system clipboard as JSON
        // (ActorClip.ToJSON); this one is for when the system clipboard holds something else by the time of a paste.
        private static List<ActorClip> _clipboard = new();
        private static uint _clipboardVersion;
        // Why the clipboard has nothing to paste, or null; UpdateClipboard keeps it up to date.
        private static string? _clipboardBlocked = NothingCopied;
        // The copied items' names for a paste hint, groups marked, and the clips they were read from.
        private static List<string> _clipboardNames = new();
        private static List<ActorClip>? _clipboardNamed;
        private const string NothingCopied = "Nothing to paste: copy actors or groups first";

        // Takes actors and groups from the system clipboard when it holds their JSON, copied here, in another editor or
        // from any text; else the last copied ones stay. False when there is nothing to paste.
        public static bool ReadClipboard()
        {
            List<string> errors = new();
            if (ActorClip.FromJSON(Gui.GetClipboard(), errors) is { } clips)
                _clipboard = clips;
            _clipboardBlocked = errors.Count > 0
                ? $"Can't paste the clipboard's JSON: {string.Join("; ", errors.Take(3))}{(errors.Count > 3 ? $" and {errors.Count - 3} more" : string.Empty)}"
                : _clipboard.Count == 0 ? NothingCopied : null;
            return _clipboardBlocked is null;
        }

        // Reads the system clipboard after it changed, so Paste is only enabled when there is something to paste.
        private static void UpdateClipboard()
        {
            uint version = Gui.ClipboardVersion;
            if (version == _clipboardVersion)
                return;
            _clipboardVersion = version;
            (string? blocked, List<ActorClip> clips) = (_clipboardBlocked, _clipboard);
            ReadClipboard();
            if (blocked != _clipboardBlocked || clips != _clipboard)
                Subsystem.Get<Tools>()?.Invalidate();
        }

        // What a paste adds, by name: the copied items, or why there are none.
        public static NameHint PasteHint(ActorPlace place) => new(PasteNames(), () => PasteBlockedReason(place) ?? DescribePaste(place), Status: _clipboardBlocked is not null);

        private static IReadOnlyList<string> PasteNames()
        {
            if (_clipboardBlocked is not null)
                return new[] { _clipboardBlocked == NothingCopied ? "Nothing copied" : "Unreadable JSON" };
            if (_clipboardNamed == _clipboard)
                return _clipboardNames;
            _clipboardNamed = _clipboard;
            _clipboardNames = new();
            foreach (ActorClip clip in _clipboard)
            {
                Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
                foreach (SceneGroupAsset group in clip.Content.Groups)
                    names[group.Id] = $"{group.Name} (group)";
                foreach (SceneActorAsset actor in clip.Content.Actors)
                    names[actor.Id] = actor.Name;
                _clipboardNames.AddRange(clip.Roots.Select(r => names.GetValueOrDefault(r, "?")));
            }
            return _clipboardNames;
        }

        private static string DescribePaste(ActorPlace place)
        {
            int actors = _clipboard.Sum(c => c.Content.Actors.Count);
            int groups = _clipboard.Sum(c => c.Content.Groups.Count);
            string text = NameHint.Describe(PasteNames());
            if (actors + groups > 1)
                text += $"\n{string.Join(", ", new[] { Count(actors, "actor"), Count(groups, "group") }.Where(c => c.Length > 0))} in total";
            return $"{text}\nAdds to {place.Path}";

            static string Count(int count, string what) => count == 0 ? string.Empty : count == 1 ? $"1 {what}" : $"{count} {what}s";
        }

        // "Crate", or "3 Items".
        public static string ClipboardLabel => _clipboard.Sum(c => c.Roots.Count) is var count && count == 1
            ? NameIn(_clipboard[0], _clipboard[0].Roots[0]) : $"{count} Items";

        // Why an item (ActorID or GroupRef) can't be copied, or null.
        public static string? CopyBlockedReason(object? item)
        {
            if (PlayMode.IsActive)
                return "Stop play mode first";
            return item switch
            {
                ActorID actor when ArchetypeDriver.IsCompositionActor(actor) => "Composition Actors belong to their object",
                ActorID actor when SceneOf(actor) is not null => null,
                GroupRef group when Resolve(group) is not null => null,
                _ => "Only scene actors and groups can be copied",
            };
        }

        // Why an item can't be duplicated, or null.
        public static string? DuplicateBlockedReason(object? item)
        {
            if (CopyBlockedReason(item) is string why)
                return why;
            ActorPlace place = PlaceBeside(item!);
            return place.IsLocked ? $"{place.Path} is locked" : null;
        }

        // Why nothing can be pasted at place, or null.
        public static string? PasteBlockedReason(ActorPlace place)
        {
            if (PlayMode.IsActive)
                return "Stop play mode first";
            return _clipboardBlocked ?? (place.IsLocked ? $"{place.Path} is locked" : null);
        }

        // Why the read clipboard's prefab instances can't go to place, or null.
        private static string? ClipBlockedReason(ActorPlace place)
        {
            if (place.Parent is { } parent && PrefabInstances.Of(parent) is not null)
                foreach (SceneActorAsset actor in _clipboard.SelectMany(c => c.Content.Actors))
                    if (PrefabLink.Of(actor) is { } link && PrefabInstances.PlaceBlockedReason(link.Guid, place) is string why)
                        return why;
            return null;
        }

        // Puts items (ActorID and GroupRef) on the clipboard: actors with everything under them, groups with their actors
        // and nested groups. Returns how many were copied; with none the clipboard stays as it was.
        public static int Copy(IEnumerable<object> items)
        {
            if (Blocked("copy scene actors"))
                return 0;
            List<ActorClip> clips = Sources(items, CopyBlockedReason).Select(s => CaptureClip(s.Scene, s.Items)).ToList();
            if (clips.Count == 0)
                return 0;
            _clipboard = clips;
            _clipboardBlocked = null;
            Subsystem.Get<Tools>()?.Invalidate();
            Gui.SetClipboard(ActorClip.ToJSON(clips));
            Debug.Log($"[Scenes] Copied {ClipboardLabel}: {clips.Sum(c => c.Content.Actors.Count)} actor(s), {clips.Sum(c => c.Content.Groups.Count)} group(s)");
            return clips.Sum(c => c.Roots.Count);
        }

        // Creates the items of the last ReadClipboard at place, after the item "after" when it sits there, else at the end. A name stays
        // unless a sibling has it. Under the parent it was copied from an actor keeps its local pose, elsewhere its world
        // pose. Returns the new top items (ActorID and GroupRef).
        public static List<object> Paste(ActorPlace place, object? after = null)
        {
            List<object> pasted = new();
            if (Blocked("paste scene actors"))
                return pasted;
            EditorScene scene = place.Scene ?? Active ?? NewUntitled();
            place = place with { Scene = scene };
            string? why = !_scenes.Contains(scene) || (place.Group is { } group && scene.FindGroup(group.Id) is null)
                ? "the scene or the group no longer exists" : PasteBlockedReason(place) ?? ClipBlockedReason(place);
            if (why is not null)
            {
                Debug.LogWarning($"[Scenes] Can't paste: {why}");
                return pasted;
            }
            object? anchor = after is GroupRef reference ? Resolve(reference)?.Group : after;
            foreach (ActorClip clip in _clipboard)
                foreach (object copy in CreateClip(scene, clip, _ => place))
                {
                    Settle(scene, copy, place, anchor, false);
                    anchor = copy;
                    pasted.Add(copy is SceneGroup made ? RefOf(scene, made) : copy);
                }
            Copied(scene);
            Debug.Log($"[Scenes] Pasted {ClipboardLabel} in {place.Path}");
            return pasted;
        }

        // Copies items (ActorID and GroupRef) with everything in them, each next to its source with a numbered name.
        // Items inside another one of the list are copied with it. Returns the new top items.
        public static List<object> Duplicate(IEnumerable<object> items)
        {
            List<object> copies = new();
            if (Blocked("duplicate scene actors"))
                return copies;
            foreach ((EditorScene scene, List<object> sources) in Sources(items, DuplicateBlockedReason))
            {
                ActorClip clip = CaptureClip(scene, sources);
                List<ActorPlace> places = sources.Select(s => s is SceneGroup g ? ActorPlace.Beside(scene, g) : ActorPlace.Beside((ActorID)s)).ToList();
                List<object> made = CreateClip(scene, clip, root => places[root]);
                for (int i = 0; i < made.Count; i++)
                {
                    Settle(scene, made[i], places[i], sources[i], true);
                    copies.Add(made[i] is SceneGroup group ? RefOf(scene, group) : made[i]);
                }
                Copied(scene);
                Debug.Log($"[Scenes] Duplicated {string.Join(", ", sources.Take(3).Select(NameOf))}{(sources.Count > 3 ? $" and {sources.Count - 3} more" : string.Empty)}: "
                    + $"{clip.Content.Actors.Count} actor(s), {clip.Content.Groups.Count} group(s)");
            }
            return copies;
        }

        // Next to an item: ActorPlace.Beside for an ActorID or a GroupRef.
        public static ActorPlace PlaceBeside(object item) => item switch
        {
            GroupRef reference when Resolve(reference) is { } group => ActorPlace.Beside(group.Scene, group.Group),
            ActorID actor => ActorPlace.Beside(actor),
            _ => ActorPlace.Root(Active),
        };

        private static string NameIn(ActorClip clip, string id) =>
            clip.Content.Find(id)?.Name ?? clip.Content.Groups.FirstOrDefault(g => string.Equals(g.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? "?";

        // The usable items per scene (ActorID and SceneGroup), in Hierarchy order, without those inside another one.
        private static List<(EditorScene Scene, List<object> Items)> Sources(IEnumerable<object> items, Func<object?, string?> blocked)
        {
            List<(EditorScene, List<object>)> sources = new();
            object[] usable = items.Distinct().Where(i => blocked(i) is null).ToArray();
            foreach (EditorScene scene in _scenes)
                if (usable.FirstOrDefault(i => (i is ActorID actor ? SceneOf(actor) : Resolve((GroupRef)i)?.Scene) == scene) is { } first)
                    sources.Add((scene, InTreeOrder(scene, HierarchyPanel.Payload(usable, first).Items)));
            return sources;
        }

        private static List<object> InTreeOrder(EditorScene scene, List<object> items)
        {
            HashSet<object> left = new(items);
            List<object> ordered = new();
            void Walk(ulong owner, string group)
            {
                foreach (object item in Siblings(scene, owner, group))
                {
                    if (left.Count == 0)
                        return;
                    if (left.Remove(item))
                        ordered.Add(item);
                    else if (item is SceneGroup nested)
                        Walk(owner, nested.Id);
                    else if (item is ActorID actor)
                    {
                        Walk(actor.Value, string.Empty);
                    }
                }
            }
            if (items.Count > 1)
                Walk(0, string.Empty);
            ordered.AddRange(items.Where(left.Contains));
            return ordered;
        }

        private static ActorClip CaptureClip(EditorScene scene, List<object> items)
        {
            Prune(scene);
            ActorClip clip = new();
            HashSet<string> groups = new(StringComparer.OrdinalIgnoreCase);
            void Add(ActorID actor)
            {
                CaptureTree(scene, clip.Content, actor, ActorTree.GetParent(actor) is { } parent ? scene.IdOf(parent) ?? string.Empty : string.Empty);
                if (Transform.Exists(actor))
                    clip.Worlds[scene.IdOf(actor)!] = Transform.Of(actor).World;
            }
            foreach (object item in items)
            {
                if (item is ActorID actor)
                {
                    clip.Roots.Add(scene.IdOf(actor)!);
                    Add(actor);
                }
                else if (item is SceneGroup group)
                {
                    clip.Roots.Add(group.Id);
                    groups.UnionWith(scene.Groups.Where(g => scene.IsInGroup(g.Id, group.Id)).Select(g => g.Id));
                    List<ActorID> siblings = new();
                    if (scene.OwnerOf(group) is var owner && owner != 0)
                        ActorTree.GetChildren(new ActorID(owner), siblings);
                    else
                        ActorTree.GetRoots(siblings);
                    foreach (ActorID member in siblings.Where(a => scene.GroupIdOf(a) is string id && scene.IsInGroup(id, group.Id)))
                        Add(member);
                }
            }

            HashSet<string> captured = clip.Content.Actors.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroup group in scene.Groups)
                if (groups.Contains(group.Id) || (scene.OwnerOf(group) is var owner && owner != 0 && scene.IdOf(new ActorID(owner)) is string id && captured.Contains(id)))
                    clip.Content.Groups.Add(CaptureGroup(scene, group));
            foreach (PrefabInstance instance in PrefabInstances.All.Where(i => i.Scene == scene && captured.Contains(i.SceneId)))
                clip.Instances[instance.SceneId] = MembersOf(scene, instance);
            return clip;
        }

        private static ActorClip.Instance MembersOf(EditorScene scene, PrefabInstance instance)
        {
            ActorClip.Instance members = new(new(), new());
            foreach ((string path, ActorID member) in instance.Actors)
                if (scene.IdOf(member) is string id)
                    members.Members.Add((id, path));
            foreach (PrefabInstance inner in PrefabInstances.All.Where(i => i.Root.Value != instance.Root.Value && IsSelfOrAncestor(instance.Root, i.Root)))
                foreach ((string path, ActorID member) in inner.Actors)
                    if (scene.IdOf(member) is string id)
                        members.Nested.Add((id, inner.SceneId + "/" + path));
            return members;
        }

        // Creates a clip's actors and groups with new ids; placeOf gives the place of each root by its index. References
        // between copied actors point to the copies; references to other actors stay when the scene has them. The roots
        // are unlocked. Returns the new roots (ActorID and SceneGroup), not yet named or ordered.
        private static List<object> CreateClip(EditorScene scene, ActorClip clip, Func<int, ActorPlace> placeOf)
        {
            Prune(scene);
            Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in clip.Content.Actors)
                ids[actor.Id] = SceneAsset.NewActorId();
            foreach (SceneGroupAsset group in clip.Content.Groups)
                ids[group.Id] = AssetMeta.NewGuid();
            HashSet<string> tops = clip.Content.Actors.Where(a => !ids.ContainsKey(a.Parent)).Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, Dictionary<string, string>> links = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneActorAsset actor in clip.Content.Actors)
                if (PrefabLink.Of(actor) is { } link && clip.Instances.TryGetValue(actor.Id, out ActorClip.Instance? instance))
                    links[actor.Id] = NewMemberIds(actor.Id, instance, link, ids);

            int RootOf(SceneActorAsset actor)
            {
                int index = clip.Roots.FindIndex(r => string.Equals(r, actor.Id, StringComparison.OrdinalIgnoreCase));
                string group = actor.Group;
                for (int guard = 0; index < 0 && group.Length > 0 && guard < 256; guard++)
                {
                    index = clip.Roots.FindIndex(r => string.Equals(r, group, StringComparison.OrdinalIgnoreCase));
                    group = clip.Content.Groups.FirstOrDefault(g => string.Equals(g.Id, group, StringComparison.OrdinalIgnoreCase))?.Parent ?? string.Empty;
                }
                return index;
            }

            List<SceneActorAsset> ordered = new();
            List<(SceneActorAsset Copy, ActorID Parent)> moved = new();
            foreach (SceneActorAsset actor in clip.Content.Actors)
            {
                SceneActorAsset source = actor.Clone();
                JsonNode? link = source.Extra[PrefabLink.Key]?.DeepClone();
                source.Extra.Remove(PrefabLink.Key);
                SceneActorAsset copy = SceneAsset.ParseActor(JsonNode.Parse(WithIds(SceneAsset.ActorJSON(source).ToJsonString(), ids))!.AsObject());
                if (link is not null)
                    copy.Extra[PrefabLink.Key] = JsonNode.Parse(WithIds(link.ToJsonString(), links.GetValueOrDefault(actor.Id) ?? new()));
                ordered.Add(copy);
                if (!tops.Contains(actor.Id) || RootOf(actor) is not (>= 0 and var root))
                    continue;
                ActorPlace place = placeOf(root);
                if (string.Equals(clip.Roots[root], actor.Id, StringComparison.OrdinalIgnoreCase))
                {
                    copy.Locked = false;
                    copy.Order = null;
                    copy.Group = place.Group?.Id ?? string.Empty;
                }
                copy.Parent = place.Parent is { } under ? scene.IdOf(under) ?? string.Empty : string.Empty;
                if (string.Equals(copy.Parent, actor.Parent, StringComparison.OrdinalIgnoreCase) || !clip.Worlds.TryGetValue(actor.Id, out TransformData world))
                    continue;
                copy.Position = new[] { world.PositionX, world.PositionY, world.PositionZ };
                copy.Rotation = new[] { world.RotationX, world.RotationY, world.RotationZ, world.RotationW };
                copy.Scale = new[] { world.ScaleX, world.ScaleY, world.ScaleZ };
                if (place.Parent is { } parent)
                {
                    moved.Add((copy, parent));
                    copy.Parent = string.Empty;
                }
            }

            Dictionary<string, ActorID> created = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong runtime, string id) in scene.Members)
                created[id] = new ActorID(runtime);
            Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);
            foreach (SceneGroupAsset group in clip.Content.Groups)
            {
                int root = clip.Roots.FindIndex(r => string.Equals(r, group.Id, StringComparison.OrdinalIgnoreCase));
                SceneGroup copy = new()
                {
                    Id = ids[group.Id], Name = group.Name, Note = group.Note, Hidden = group.Hidden, Icon = IconOf(group.Icon, group.IconColor),
                    Order = root < 0 ? group.Order : null, Locked = root < 0 && group.Locked,
                };
                if (root >= 0)
                {
                    ActorPlace place = placeOf(root);
                    copy.Parent = place.Group?.Id ?? string.Empty;
                    copy.Owner = place.Group is null && place.Parent is { } owner ? owner.Value : 0;
                }
                else if (group.Parent.Length > 0)
                    copy.Parent = ids[group.Parent];
                else
                    owners[copy.Id] = ids[group.Owner];
                scene.Groups.Add(copy);
            }

            foreach (var key in _pendingOverrides.Keys.Where(k => !ActorRegistry.TryGet(new ActorID(k.Driver), out _)).ToArray())
                _pendingOverrides.Remove(key);
            _duplicated.RemoveWhere(driver => _pendingOverrides.Keys.All(k => k.Driver != driver));
            HashSet<ulong> waiting = _pendingOverrides.Keys.Select(k => k.Driver).ToHashSet();
            CreateActors(scene, ordered, created);
            foreach ((SceneActorAsset copy, ActorID parent) in moved)
            {
                ActorTree.SetParent(created[copy.Id], parent, true);
                copy.Parent = scene.IdOf(parent) ?? string.Empty;
            }
            RestoreGroups(scene, scene.Name, ordered, created, owners);
            _duplicated.UnionWith(_pendingOverrides.Keys.Select(k => k.Driver).Where(driver => !waiting.Contains(driver)));
            return clip.Roots.Select(r => scene.FindGroup(ids[r]) is { } group ? group : (object)created[ids[r]]).ToList();
        }

        // Names a new root and puts it after an item of its container (null or elsewhere = at the end).
        private static void Settle(EditorScene scene, object copy, ActorPlace place, object? after, bool numbered)
        {
            if (copy is SceneGroup group)
                group.Name = FreeName(group.Name, scene.GroupsIn(group.Parent, group.Owner).Where(g => g != group).Select(g => g.Name), numbered);
            else if (copy is ActorID actor && ActorRegistry.TryGet(actor, out Actor? owned))
            {
                List<ActorID> siblings = new();
                if (place.Parent is { } parent)
                    ActorTree.GetChildren(parent, siblings);
                else
                    ActorTree.GetRoots(siblings);
                owned.Name = FreeName(owned.Name, siblings.Where(s => s.Value != actor.Value).Select(ActorTree.GetName), numbered);
            }
            MoveItems(scene, new[] { copy }, place.Parent?.Value ?? 0, place.Group?.Id ?? string.Empty, after, true);
        }

        private static void Copied(EditorScene scene)
        {
            ActorEditorState.ContainersChanged();
            Touch(scene);
        }

        // Adds the new scene ids of an instance's members to ids, and returns the ids to replace inside its link. A link
        // names the prefab's own actors by their prefab ids, which can equal scene ids (a prefab made from scene actors),
        // so only actors added to the instance and actors outside it are replaced there.
        private static Dictionary<string, string> NewMemberIds(string rootId, ActorClip.Instance instance, PrefabLink link, Dictionary<string, string> ids)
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
            string root = ids[rootId];
            foreach ((string id, string path) in instance.Members.Concat(instance.Nested))
                if (!string.Equals(id, rootId, StringComparison.OrdinalIgnoreCase))
                    ids[id] = actors.Contains(path) ? added[path] : PrefabLink.MemberId(root, WithIds(path, added));

            HashSet<string> paths = instance.Members.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> inside = new(added, StringComparer.OrdinalIgnoreCase);
            foreach ((string id, string replacement) in ids)
                if (!paths.Contains(id))
                    inside.TryAdd(id, replacement);
            return inside;
        }

        private static string WithIds(string text, Dictionary<string, string> ids) =>
            ActorIdPattern().Replace(text, match => ids.TryGetValue(match.Value, out string? id) ? id : match.Value);

        [GeneratedRegex("[0-9a-fA-F]{32}")]
        private static partial Regex ActorIdPattern();

        // The name when it's free and numbered is off, else "Crate (1)", "Crate (2)", ...: the first one not taken.
        private static string FreeName(string name, IEnumerable<string> others, bool numbered)
        {
            HashSet<string> taken = others.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!numbered && !taken.Contains(name))
                return name;
            Match match = Regex.Match(name, @"^(.*\S) \(\d+\)$");
            string stem = match.Success ? match.Groups[1].Value : name;
            int number = 1;
            while (taken.Contains($"{stem} ({number})"))
                number++;
            return $"{stem} ({number})";
        }
    }
}
