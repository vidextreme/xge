// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One loaded scene: its file (null while Untitled), GUID and meta, its members (runtime ActorID -> scene-local id),
    // the last known component order per member (rebinds component ids after hot reload or play mode) and the content
    // JSON of the last save or load (what IsDirty compares the current capture with). Several can be loaded at once;
    // SceneManager owns them.
    public sealed class EditorScene
    {
        public EditorScene(string? path, string guid)
        {
            Path = path;
            Guid = guid;
            Id = Moods.ReserveScene();
        }

        // Which scene this is for the engine's Scene Settings; it grows with every scene opened.
        internal uint Id { get; }

        public string? Path { get; internal set; }
        public string Guid { get; internal set; }
        public JsonObject? Meta { get; internal set; }
        public JsonObject Extra { get; internal set; } = new();
        // The pipeline and mood of the scene (Scene Settings); change them through SceneManager.EditSettings.
        public SceneSettingsAsset Settings { get; internal set; } = new();
        public Dictionary<ulong, string> Members { get; } = new();
        public Dictionary<ulong, List<(string Type, string Id)>> ComponentOrder { get; } = new();
        // Unknown keys of each member's saved entry, written back on save.
        public Dictionary<ulong, JsonObject> ActorExtra { get; } = new();
        public string Snapshot { get; internal set; } = string.Empty;
        // Set while instance overrides wait for their Composition Actors after a load; the snapshot is retaken after.
        public int SettleFrames { get; internal set; }
        public bool IsDirty { get; internal set; }
        internal long CheckedAt { get; set; }
        // Bumped by SceneManager.Touch: an edit through the editor changed the scene (actors, groups, order, flags).
        internal int Revision { get; set; }
        // The content JSON, checked for changes incrementally (dirty check and undo).
        internal SceneContent Content => _content ??= new SceneContent(this);
        private SceneContent? _content;

        public string Name => Path is null ? "Untitled" : AssetNames.DisplayName(Path);

        public bool Contains(ActorID actor) => Members.ContainsKey(actor.Value);

        public string? IdOf(ActorID actor) => Members.TryGetValue(actor.Value, out string? id) ? id : null;

        // Editor flags of the scene itself (saved in the .xcs "editor" block; they override everything in it).
        public bool Hidden { get; internal set; }
        public bool Locked { get; internal set; }

        // Hierarchy groups in tree order, and the group of each member (absent = loose under its parent or at the scene
        // root). A member's group always has the member's parent as its owner.
        public List<SceneGroup> Groups { get; } = new();
        public Dictionary<ulong, string> GroupOf { get; } = new();
        // Hierarchy display order of members among their siblings (saved as "order"; groups keep theirs in SceneGroup.Order).
        public Dictionary<ulong, int> Order { get; } = new();

        // A container's groups and actors in display order: numbered items by their number, then the others (groups
        // first, then actors in runtime child order).
        public List<object> Sorted(IEnumerable<SceneGroup> groups, IEnumerable<ActorID> actors)
        {
            List<(object Item, long Key)> items = new();
            long next = 1L << 32;
            foreach (SceneGroup group in groups)
                items.Add((group, group.Order is int order ? order : next++));
            foreach (ActorID actor in actors)
                items.Add((actor, Order.TryGetValue(actor.Value, out int order) ? order : next++));
            return items.OrderBy(i => i.Key).Select(i => i.Item).ToList();
        }

        // The actor a group is attached to (0 = the scene root); nested groups use their top group's owner.
        public ulong OwnerOf(SceneGroup? group)
        {
            for (int guard = 0; group is not null && guard < 256; guard++)
            {
                if (group.Parent.Length == 0)
                    return group.Owner;
                group = FindGroup(group.Parent);
            }
            return 0;
        }

        public ulong OwnerOf(string? groupId) => OwnerOf(FindGroup(groupId));

        // The actors in a group; recursive adds those of its nested groups.
        public List<ActorID> MembersOf(string groupId, bool recursive)
        {
            List<ActorID> members = new();
            foreach ((ulong actor, string id) in GroupOf)
                if (string.Equals(id, groupId, StringComparison.OrdinalIgnoreCase) || (recursive && IsInGroup(id, groupId)))
                    members.Add(new ActorID(actor));
            return members;
        }

        // The groups directly in a container: a parent group, or the top groups of an owner (parentId empty).
        public IEnumerable<SceneGroup> GroupsIn(string parentId, ulong owner) =>
            Groups.Where(g => string.Equals(g.Parent, parentId, StringComparison.OrdinalIgnoreCase) && (parentId.Length > 0 || g.Owner == owner));

        public SceneGroup? FindGroup(string? id) =>
            string.IsNullOrEmpty(id) ? null : Groups.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

        public string? GroupIdOf(ActorID actor) => GroupOf.TryGetValue(actor.Value, out string? id) ? id : null;

        // The group's state with its parent groups and the scene (hidden or locked by any of them).
        public (bool Hidden, bool Locked) GroupState(string? groupId)
        {
            bool hidden = Hidden;
            bool locked = Locked;
            SceneGroup? group = FindGroup(groupId);
            for (int guard = 0; group is not null && guard < 256; guard++)
            {
                hidden |= group.Hidden;
                locked |= group.Locked;
                group = FindGroup(group.Parent);
            }
            return (hidden, locked);
        }

        // True when ancestor is groupId or one of its parent groups.
        public bool IsInGroup(string? groupId, string ancestor)
        {
            SceneGroup? group = FindGroup(groupId);
            for (int guard = 0; group is not null && guard < 256; guard++)
            {
                if (string.Equals(group.Id, ancestor, StringComparison.OrdinalIgnoreCase))
                    return true;
                group = FindGroup(group.Parent);
            }
            return false;
        }
    }

    // A Hierarchy group of a scene: editor-only (no actor). It holds actors of one owner (the scene root or an actor) and
    // other groups.
    public sealed class SceneGroup
    {
        public string Id { get; init; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        // The parent group id, empty for a top group.
        public string Parent { get; set; } = string.Empty;
        // The actor a top group is attached to (0 = the scene root). The runtime never sees it: grouped actors stay the
        // owner's children.
        public ulong Owner { get; set; }
        // Hierarchy display order among its siblings; null = not set.
        public int? Order { get; set; }
        // Editor-only notes (Markdown), saved in the scene.
        public string Note { get; set; } = string.Empty;
        public bool Hidden { get; set; }
        public bool Locked { get; set; }
        // The chosen icon, or null for the default group icon.
        public EditorIcon? Icon { get; set; }
    }
}
