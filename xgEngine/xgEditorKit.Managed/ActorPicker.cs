// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // One actor offered by an actor picker. Key is stable across sessions when the actor belongs to a saved scene (the
    // picker's Recent and Favorites use it); Path is the scene, groups and parent actors down to the actor's own name,
    // separated by '/'. Source is the scene (or the runtime actors).
    public readonly record struct ActorChoice(ActorID Actor, string Key, string Path, string SourceKey, string SourceLabel, int SourceOrder);

    // A level of ActorChoice paths: a Hierarchy group, or an actor with children (Actor set).
    public readonly record struct ActorFolder(string Path, string Name, ActorID Actor, ComponentIcon Icon)
    {
        public bool IsGroup => Actor.Value == 0;
    }

    // The actors as the editor sees them (scenes, groups, icons) and the editor's way to point one out. The scene editor
    // sets ActorBrowser.Current; without it the default lists the actor tree by parents.
    public interface IActorBrowser
    {
        IReadOnlyList<ActorChoice> List();
        // The folders of the paths of the last List() (groups and parent actors), by full path.
        IReadOnlyDictionary<string, ActorFolder> Folders => new Dictionary<string, ActorFolder>();
        string KeyOf(ActorID actor);
        ComponentIcon IconOf(ActorID actor);
        // Blinks the actor in the Hierarchy and the Scene view without selecting it.
        void Ping(ActorID actor);
        // Pings the actor and moves the Scene view to it.
        void Focus(ActorID actor);
    }

    public static class ActorBrowser
    {
        private static readonly IActorBrowser _default = new TreeActorBrowser();

        public static IActorBrowser? Current { get; set; }

        public static IActorBrowser Active => Current ?? _default;

        private sealed class TreeActorBrowser : IActorBrowser
        {
            public IReadOnlyList<ActorChoice> List()
            {
                List<ActorChoice> list = new();
                List<ActorID> roots = new();
                ActorTree.GetRoots(roots);
                foreach (ActorID root in roots)
                    Add(list, root, "Actors");
                return list;
            }

            private static void Add(List<ActorChoice> list, ActorID actor, string folder)
            {
                string path = $"{folder}/{ActorTree.GetName(actor)}";
                list.Add(new ActorChoice(actor, KeyOfId(actor), path, "runtime", "Actors", 0));
                List<ActorID> children = new();
                ActorTree.GetChildren(actor, children);
                foreach (ActorID child in children)
                    Add(list, child, path);
            }

            private static string KeyOfId(ActorID actor) => "runtime:" + (ulong)actor;

            public string KeyOf(ActorID actor) => KeyOfId(actor);

            public ComponentIcon IconOf(ActorID actor) => new(Icon.Actor, null, Style.Color(StyleColor.IconObject));

            public void Ping(ActorID actor)
            {
            }

            public void Focus(ActorID actor)
            {
            }
        }
    }

    // What the actor picker returned: an actor (InvalidID = None), or Self (the actor that holds the field).
    public readonly record struct ActorPick(ActorID Actor, bool Self);

    // The actor picker of reference fields: the shared ItemPicker over the scene actors, with Recent, Favorites and By
    // Hierarchy (scene, groups and parents). Actors without the required component are left out (counted in a note), and
    // the search takes text and the tags @scene:<name> and @has:<component>. A pinned Self row points the field at its own
    // actor. One instance per drawn field.
    public sealed class ActorPicker
    {
        public const string SelfKey = "$self";
        public const float Width = 340.0f;
        private readonly ItemPicker _picker = new("##actors");
        private readonly ActorPickerSource _source = new();
        private bool _opening;

        public bool IsOpen => _picker.IsOpen;

        // owner: the actor that holds the field (InvalidID: no Self row).
        public void Open(string popupId, Type? component, ActorID owner)
        {
            _source.Owner = owner;
            _source.Prepare(component);
            _picker.Open(popupId, true);
            _opening = true;
        }

        public void ApplyTest(Func<string, string?> option) => _picker.ApplyTest(_source, option);

        // Draws the popup while open. Returns what was picked, or null when nothing was.
        public ActorPick? Draw(string popupId, Vector2 position, ActorID current, bool currentIsSelf)
        {
            if (!_picker.IsOpen && !_opening)
                return null;
            _opening = false;
            string currentKey = currentIsSelf ? SelfKey : current.Value == 0 ? string.Empty : ActorBrowser.Active.KeyOf(current);
            _source.Current = current;
            string? key = _picker.DrawPopup(popupId, position, _source, currentKey);
            if (key is null)
                return null;
            if (key.Length == 0)
                return new ActorPick(ActorID.InvalidID, false);
            if (key == SelfKey)
                return new ActorPick(_source.Owner, true);
            return _source.Items.FirstOrDefault(i => i.Key == key)?.Data is ActorChoice choice ? new ActorPick(choice.Actor, false) : null;
        }

        // Whether an actor exists and has the component (any actor when component is null).
        public static bool Qualifies(ActorID actor, Type? component)
        {
            if (actor.Value == 0 || ActorTree.GetName(actor).Length == 0)
                return false;
            if (component is null)
                return true;
            if (component.FullName == typeof(Transform).FullName)
                return Transform.Exists(actor);
            List<object> components = new();
            ActorTree.GetComponents(actor, components);
            return components.Any(c => TypeBridge.Derives(c.GetType(), component) || c.GetType().FullName == component.FullName);
        }

        public static string NameOf(Type? component) => component is null ? "Actor" : component.Name;

        private sealed class ActorPickerSource : IPickerSource, ITagSource
        {
            private static readonly IReadOnlyList<PickerTab> _tabs = new[] { PickerTab.Recent, PickerTab.Favorites, PickerTab.Directory };
            private readonly List<PickerItem> _items = new();
            private readonly Dictionary<string, List<string>> _has = new(StringComparer.Ordinal);
            private readonly List<TagCount> _attributes = new();
            private Type? _component;

            public ActorID Current { get; set; }
            public ActorID Owner { get; set; }
            public string HistoryKey => "actor";
            public IReadOnlyList<PickerItem> Items => _items;
            public IReadOnlyList<PickerTab> Tabs => _tabs;
            public ITagSource TagSource => this;
            public float Width => ActorPicker.Width;
            public float ListMaxHeight => 320.0f;
            public string SearchHint => "Search actors, @scene:, @has:";
            public string LogLabel => $"[ActorPicker] {NameOf(_component)}";

            public void Prepare(Type? component)
            {
                _component = component;
                _items.Clear();
                _has.Clear();
                Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
                foreach (ActorChoice choice in ActorBrowser.Active.List())
                {
                    List<object> components = new();
                    ActorTree.GetComponents(choice.Actor, components);
                    List<string> names = components.Select(c => c.GetType().Name).Distinct().ToList();
                    _has[choice.Key] = names;
                    bool pickable = Qualifies(choice.Actor, component);
                    if (pickable)
                    {
                        Count(counts, "@scene:" + choice.SourceLabel);
                        foreach (string name in names)
                            Count(counts, "@has:" + name);
                    }
                    _items.Add(new PickerItem
                    {
                        Key = choice.Key,
                        Path = choice.Path,
                        Name = ActorTree.GetName(choice.Actor),
                        SourceKey = choice.SourceKey,
                        SourceLabel = choice.SourceLabel,
                        SourceOrder = choice.SourceOrder,
                        RootDepth = 1,
                        Pickable = pickable,
                        Data = choice,
                    });
                }
                _attributes.Clear();
                _attributes.AddRange(counts.OrderBy(p => p.Key.StartsWith("@has:") ? 1 : 0).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(p => new TagCount(p.Key, p.Value)));
            }

            private static void Count(Dictionary<string, int> counts, string tag) => counts[tag] = counts.TryGetValue(tag, out int n) ? n + 1 : 1;

            public bool HasTag(PickerItem item, string tag)
            {
                int colon = tag.IndexOf(':');
                if (!tag.StartsWith('@') || colon < 0)
                    return false;
                string value = tag[(colon + 1)..];
                return tag[1..colon] switch
                {
                    "scene" => string.Equals(item.SourceLabel, value, StringComparison.OrdinalIgnoreCase),
                    "has" => _has.TryGetValue(item.Key, out List<string>? names) && names.Contains(value, StringComparer.OrdinalIgnoreCase),
                    _ => false,
                };
            }

            public DrillRow RowOf(PickerItem item, string? sub, bool showSource)
            {
                ActorID actor = item.Data is ActorChoice choice ? choice.Actor : ActorID.InvalidID;
                ComponentIcon icon = ActorBrowser.Active.IconOf(actor);
                string parents = PickerModel.FolderOf(item.Path);
                return new DrillRow(DrillRowKind.Choice, item.Name, icon.Icon, icon.Color, showSource ? item.SourceLabel : null, item.Path,
                    TwoLine: true, Sub: parents.Length > 0 ? parents.Replace("/", " / ") : item.SourceLabel,
                    DrawIcon: (draw, center, size) => icon.Draw(draw, center, size));
            }

            public DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current) =>
                new(DrillRowKind.Choice, label, source.Key == "runtime" ? Icon.Game : Icon.Scene, Style.Color(StyleColor.IconObject), count.ToString(),
                    source.Key == "runtime" ? "Actors no scene owns (not saved)" : $"The actors of the scene {label}", Pick: false, Drill: true,
                    InPath: current.Length > 0 && source.Any(i => i.Key == current));

            public void PinnedRows(List<PinnedRow> rows, string current)
            {
                rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Choice, "None", Current: current.Length == 0), string.Empty));
                if (Owner.Value != 0)
                {
                    bool qualifies = Qualifies(Owner, _component);
                    ComponentIcon icon = ActorBrowser.Active.IconOf(Owner);
                    rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Choice, "Self", icon.Icon, icon.Color, ActorTree.GetName(Owner),
                        qualifies ? "The actor this field is on; copies and archetype spawns point at themselves"
                            : $"{ActorTree.GetName(Owner)} has no {NameOf(_component)}",
                        Pick: qualifies, Current: current == SelfKey, DrawIcon: (draw, center, size) => icon.Draw(draw, center, size)), SelfKey));
                }
                if (current.Length == 0 || current == SelfKey || _items.FirstOrDefault(i => i.Key == current) is not { } item)
                    return;
                rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Header, "Current"), null));
                rows.Add(new PinnedRow(RowOf(item, null, true) with { Current = true }, current));
            }

            public string? SelectedKey => Selection.ActiveActor is { } selected && selected.Value != 0 && selected.Value != Current.Value && Qualifies(selected, _component)
                ? ActorBrowser.Active.KeyOf(selected) : null;

            public string SelectedTooltip => ActorTree.GetName(Selection.ActiveActor);

            public string? HiddenNote(int hidden) => _component is null ? null : hidden == 1 ? $"1 actor without {_component.Name} hidden" : $"{hidden} actors without {_component.Name} hidden";

            public string? HiddenTooltip => _component is null ? null : $"This field needs a {_component.Name}; actors without one can't be picked.";

            public (string Label, Icon Icon)? DirectoryTab => ("By Groups", Icon.Group);

            public string? FoldersHeader(IReadOnlyList<string> paths)
            {
                IReadOnlyDictionary<string, ActorFolder> folders = ActorBrowser.Active.Folders;
                bool groups = paths.Any(p => !folders.TryGetValue(p, out ActorFolder f) || f.IsGroup);
                bool parents = paths.Any(p => folders.TryGetValue(p, out ActorFolder f) && !f.IsGroup);
                return groups && parents ? "Groups and Parents" : parents ? "Parents" : "Groups";
            }

            public DrillRow FolderRow(string path, DrillRow row)
            {
                if (!ActorBrowser.Active.Folders.TryGetValue(path, out ActorFolder folder))
                    return row with { Icon = Icon.Group };
                ComponentIcon icon = folder.Icon;
                return row with
                {
                    Icon = icon.Icon,
                    IconColor = icon.Color,
                    DrawIcon = (draw, center, size) => icon.Draw(draw, center, size),
                    Tooltip = folder.IsGroup ? $"Group {folder.Name}" : $"The children of {folder.Name}",
                };
            }

            public IReadOnlyList<TagCount> UserTags() => Array.Empty<TagCount>();

            public IReadOnlyList<TagCount> AttributeTags() => _attributes;

            public Icon IconOf(string tag) => tag.StartsWith("@scene:") ? Icon.Scene : tag.StartsWith("@has:") ? Icon.Component : Icon.Tag;
        }
    }
}
