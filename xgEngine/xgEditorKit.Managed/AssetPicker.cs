// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using xg.imui;
using xg.math;

namespace xg.editor
{
    // Where an asset comes from. Pickers list sources in this order: the project, the engine's built-ins, then kits.
    public enum AssetSource
    {
        Project,
        BuiltIn,
        Kit,
    }

    // One asset offered by a picker: its GUID (32 hex digits), project-relative path, display name and source (Kit
    // names the kit when Source is Kit).
    public readonly record struct AssetChoice(string Guid, string Path, string Name, AssetSource Source = AssetSource.Project, string? Kit = null)
    {
        public string SourceKey => Source switch { AssetSource.BuiltIn => "builtin", AssetSource.Kit => "kit:" + (Kit ?? string.Empty), _ => "project" };

        public string SourceLabel => Source switch { AssetSource.BuiltIn => "Built-in", AssetSource.Kit => Kit ?? "Kit", _ => "Project" };
    }

    // The project's assets as pickers see them. The editor sets AssetBrowser.Current when a project opens.
    public interface IAssetBrowser
    {
        // Project-relative path of an asset GUID, or null when no asset has it.
        string? PathOf(string guid);
        // Assets of a Navigator kind ("mesh", "material", "image", "shader"; "texture" = images and render textures),
        // sorted by path.
        IReadOnlyList<AssetChoice> List(string kind);
        // The GUID of the last selected asset of that kind, or null.
        string? SelectedGuid(string kind);
        // Icon of a kind.
        Icon IconOf(string kind);
        // Colour of a kind's icon.
        Color32 IconColorOf(string kind) => Style.Color(StyleColor.Icon);
        // A thumbnail of the asset, or null (the field shows the kind icon).
        Texture? ThumbnailOf(string guid) => null;
        // Whether assets of a kind have thumbnails: their fields and drop-down rows are larger to show them.
        bool HasThumbnails(string kind) => kind is "material" or "archetype" or "mesh" or "image" or "texture" or "prefab";
        // Built-in engine assets of a kind, listed in their own source after the project.
        IReadOnlyList<AssetChoice> ListBuiltIn(string kind) => EngineAssets.List(kind);
        // The cooked collision of a model (project or built-in), or null when it has none.
        CollisionAssets.Summary? CollisionOf(string guid) => null;
        // The cooked collision items of a model without the combined item: meshes ("Body") and, for meshes with several
        // submeshes, submeshes ("Body/helmet"), with their item GUIDs and summaries, in file order.
        IReadOnlyList<(string Mesh, string ItemGuid, CollisionAssets.Summary Summary)> CollisionItemsOf(string guid) =>
            Array.Empty<(string, string, CollisionAssets.Summary)>();
        // The user tags of an asset.
        IReadOnlyList<string> TagsOf(string guid) => Array.Empty<string>();
        // The user tags of the assets of a kind, with how many carry each, most used first.
        IReadOnlyList<TagCount> TagCounts(string kind) => Array.Empty<TagCount>();
        // The name of the kit an asset path belongs to, or null for project and built-in assets.
        string? KitOf(string path) => null;
    }

    public static class AssetBrowser
    {
        public static IAssetBrowser? Current { get; set; }

        public static string NameOf(string? guid)
        {
            if (string.IsNullOrEmpty(guid))
                return "None";
            string? path = Current?.PathOf(guid) ?? EngineAssets.PathOf(guid);
            return path is null ? $"Missing ({guid[..Math.Min(8, guid.Length)]})" : AssetNames.DisplayName(path);
        }
    }

    // An asset field: the value column shows the asset's name and source (click to pick). The popup drills from the
    // sources (Project, Built-in, then kits) through their folders to the assets of one kind, with None, the current
    // value and "Use Selected", through the shared ItemPicker (Recent and Favorites tabs, a star per row). Its search
    // field takes text (name or folder) and tag chips: "@tag" must be on the asset, "+tag" is one of several that may
    // be, "@type:", "@ext:" and "@source:" are attributes; any search lists every source's matches as one Results list. Assets in an Editor folder are editor-only: a runtime referrer (the
    // default; see Referrer) never lists them, and a field whose value is one shows an error. One instance per drawn
    // field (it keeps the search and the browsed folder).
    public sealed class AssetPicker
    {
        // Thumbnail sizes of fields (kinds with thumbnails), compact fields (submesh table rows) and drop-down rows.
        public const float FieldThumbnail = 40.0f;
        public const float CompactThumbnail = 32.0f;
        private const float PopupWidth = 330.0f;
        private const float LargePopupWidth = 370.0f;
        private const float ListMaxHeight = 300.0f;
        private const float LargeListMaxHeight = 400.0f;
        private const string EditorOnlyError = "Editor-only asset. A runtime asset can't reference it.";
        private static readonly string? _testOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_ASSET_PICKER");
        private static readonly List<string?> _referrers = new();
        private static long _testFirstDrawn;
        private static bool _testOpened;

        private readonly ItemPicker _picker = new("##asset");
        private readonly AssetPickerSource _source;
        private Vector2 _popupPosition;
        private bool _open;
        private string? _browsedFor;

        public AssetPicker() => _source = new AssetPickerSource(this);

        // Extra choices listed first under ExtraHeader (the Model Editor's FBX materials not extracted yet). Their Guid is
        // a token the owner understands (PendingPrefix + name); while the value is one, the field shows its name in amber
        // with ExtraChip.
        public IReadOnlyList<AssetChoice>? Extra { get; set; }
        public string ExtraHeader { get; set; } = "From this file";
        public string ExtraChip { get; set; } = "not extracted";
        public const string PendingPrefix = "fbx:";

        // Which assets of the kind the popup offers (every source and "Use Selected"); null offers all.
        public Func<AssetChoice, bool>? Filter { get; set; }

        // The field stands for several objects with different values: it shows "Mixed", and any pick counts as a change.
        public bool Mixed { get; set; }
        private const string MixedValue = "mixed";

        // Offers the None row (clears the field). Off for pickers that add something, like Popup used to add clips.
        public bool AllowNone { get; set; } = true;

        // What the empty field says, e.g. "None (Showcase)" when something else is used then.
        public string NoneLabel { get; set; } = "None";

        // The field's thumbnail size for kinds with thumbnails.
        public float ThumbnailSize { get; set; } = FieldThumbnail;

        // Whether the editor-only error shows as a line under the field (compact rows keep only the red outline and the
        // tooltip).
        public bool InlineError { get; set; } = true;

        // The asset whose fields are being drawn (project-relative path), for the editor-only rule. Pickers drawn without
        // a scope, or with a null path (scene actors, settings), count as runtime.
        public static string? CurrentReferrer => _referrers.Count > 0 ? _referrers[^1] : null;

        // Sets the referrer for the pickers drawn until the scope is disposed: using (AssetPicker.Referrer(path)) { ... }.
        public static ReferrerScope Referrer(string? referrerPath)
        {
            _referrers.Add(referrerPath);
            return new ReferrerScope(_referrers.Count);
        }

        public readonly struct ReferrerScope : IDisposable
        {
            private readonly int _depth;

            internal ReferrerScope(int depth) => _depth = depth;

            public void Dispose()
            {
                if (_depth > 0 && _referrers.Count >= _depth)
                    _referrers.RemoveRange(_depth - 1, _referrers.Count - _depth + 1);
            }
        }

        // Whether the current referrer may pick this choice.
        public static bool CanPick(in AssetChoice choice) => AssetScope.CanReference(CurrentReferrer, choice.Path);

        // guid: 32 hex digits, or empty for none. Returns true when the user picked another asset.
        // chip: optional dim text inside the field (a texture slot's usage), shown before the source.
        public bool Field(string id, string label, string kind, ref string guid, string? chip = null)
        {
            string popupId = "asset_picker##" + id;
            bool changed = false;
            using (Gui.Id(id))
            {
                IAssetBrowser? browser = AssetBrowser.Current;
                if (Mixed)
                    guid = string.Empty;
                string current = Mixed ? MixedValue : guid;
                bool pending = guid.StartsWith(PendingPrefix, StringComparison.Ordinal);
                bool empty = string.IsNullOrEmpty(guid);
                Icon icon = empty ? Icon.None : pending ? Icon.File : browser?.IconOf(kind) ?? Icon.File;
                Color32 pendingColor = new(240, 196, 106, 255);
                Color32 iconColor = pending ? pendingColor : browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
                Texture? thumbnail = empty || pending ? null : browser?.ThumbnailOf(guid);
                string text = Mixed ? "Mixed" : pending ? guid[PendingPrefix.Length..] : empty ? NoneLabel : AssetBrowser.NameOf(guid);
                bool large = browser?.HasThumbnails(kind) ?? false;
                string? path = empty || pending ? null : browser?.PathOf(guid) ?? EngineAssets.PathOf(guid);
                bool editorOnly = AssetScope.IsEditorOnly(path);
                bool blocked = path is not null && !AssetScope.CanReference(CurrentReferrer, path);
                string? source = path is null ? null : AssetScope.IsBuiltIn(path) ? "Built-in" : browser?.KitOf(path) ?? "Project";
                string? fieldChip = pending ? ExtraChip : JoinChips(chip, source, editorOnly ? "Editor" : null);
                Result row = Gui.PickerField(label, text, icon, iconColor, thumbnail, fieldChip, _open, large ? ThumbnailSize : 14.0f);
                Rect fieldRect = Gui.ItemRect;
                if (DropTarget(browser, label, kind, fieldRect) is string dropped)
                {
                    changed = dropped != current;
                    guid = dropped;
                }
                if (pending)
                    Gui.Draw.Rect(fieldRect, pendingColor, 2.0f, 1.0f);
                else if (blocked)
                    Gui.Draw.Rect(fieldRect, new Color32(222, 92, 80, 255), 2.0f, 1.0f);
                Gui.Tooltip(pending ? $"{text} from this file isn't extracted yet; it's assigned once it is" :
                    blocked ? $"{path}\n{EditorOnlyError}" :
                    path ?? (Mixed ? $"Different values. Click to pick a {kind} for all" : empty ? $"Click to pick a {kind}" : $"No asset has the GUID {guid}"));
                bool testField = !string.IsNullOrEmpty(_testOpen) && !_testOpened && TestKind is string testKind && (testKind == "1" || testKind == kind);
                if (testField && _testFirstDrawn == 0)
                    _testFirstDrawn = Environment.TickCount64;
                bool testOpen = testField && Environment.TickCount64 - _testFirstDrawn > 1500;
                _testOpened |= testOpen;
                bool opening = (row & Result.Clicked) != 0 || testOpen;
                _source.Prepare(browser, kind, opening);
                if (opening)
                {
                    _popupPosition = new Vector2(MathF.Max(fieldRect.max.x - _source.Width, fieldRect.min.x), fieldRect.max.y + 2.0f);
                    _picker.Open(popupId, _browsedFor != current);
                    if (testOpen)
                        _picker.ApplyTest(_source, TestOption);
                }
                bool wasOpen = _open;
                if (_picker.DrawPopup(popupId, _popupPosition, _source, current) is string picked)
                {
                    changed = picked != current;
                    guid = picked;
                }
                _open = _picker.IsOpen;
                if (wasOpen && !_open)
                    _browsedFor = current;
                if (blocked && InlineError)
                    Gui.PropertyLabel(" ", EditorOnlyError);
            }
            return changed;
        }

        // The same picker without a field: call every frame; open = true opens it at position (screen). Returns the GUID
        // the frame one is picked (the popup then closes).
        public string? Popup(string id, string kind, Vector2 position, bool open)
        {
            string popupId = "asset_picker##" + id;
            using (Gui.Id(id))
            {
                _source.Prepare(AssetBrowser.Current, kind, open);
                if (open)
                {
                    _popupPosition = position;
                    _picker.Open(popupId, true);
                }
                string? picked = _picker.DrawPopup(popupId, _popupPosition, _source, string.Empty);
                _open = _picker.IsOpen;
                return picked;
            }
        }

        private static readonly Color32 _dropValid = new(92, 200, 120, 255);
        private static readonly Color32 _dropRefused = new(232, 92, 92, 255);
        private static int _testDropFrame = -1;

        // A Navigator asset dragged over the field: outlined green when it is of the field's kind and may be referenced
        // here, red with the reason otherwise; releasing sets it. Returns the dropped GUID. A model item drops as its
        // model. Hook drags aimed at "field" land on the first field per frame that takes them.
        internal static string? DropTarget(IAssetBrowser? browser, string label, string kind, Rect rect)
        {
            if (DragPayload.Asset is not { } asset || (!DragPayload.IsDragging && !DragPayload.IsDropping))
                return null;
            bool test = DragPayload.TestTarget == "field";
            if (DragPayload.TestTarget is not null && !test)
                return null;
            Vector2 mouse = Gui.MousePosition;
            if (!test && !(mouse.x >= rect.min.x && mouse.x <= rect.max.x && mouse.y >= rect.min.y && mouse.y <= rect.max.y))
                return null;
            AssetChoice? match = null;
            if (browser is not null)
                foreach (AssetChoice choice in browser.List(kind).Concat(browser.ListBuiltIn(kind)))
                    if (string.Equals(choice.Path, asset.Path, StringComparison.OrdinalIgnoreCase))
                    {
                        match = choice;
                        break;
                    }
            if (test)
            {
                if (match is null || _testDropFrame == DragPayload.Frame)
                    return null;
                _testDropFrame = DragPayload.Frame;
            }
            string shown = label.Split("##")[0].Trim();
            string name = shown.Length > 0 ? shown : char.ToUpperInvariant(kind[0]) + kind[1..];
            string? why = Gui.IsDisabled ? "This field is read only"
                : match is null ? $"{asset.DisplayName} isn't {Article(kind)}"
                : !CanPick(match.Value) ? EditorOnlyError
                : null;
            Gui.Draw.Rect(rect, why is null ? _dropValid : _dropRefused, 2.0f, 2.0f);
            DragPayload.Hover(rect, why ?? $"Set {name}", why is null);
            if (!DragPayload.IsDropping)
                return null;
            DragPayload.Take();
            Debug.Log($"[Debug] Asset field {name} drop {asset.DisplayName}: {why ?? "set"}");
            return why is null ? match!.Value.Guid : null;
        }

        private static string Article(string kind) => kind is "other" ? "an asset" : $"{("aeiou".Contains(kind[0]) ? "an" : "a")} {kind}";

        private static string? JoinChips(params string?[] parts)
        {
            string text = string.Join(" · ", parts.Where(p => !string.IsNullOrEmpty(p)));
            return text.Length == 0 ? null : text;
        }

        private static string? TestKind => _testOpen?.Split(':')[0];

        // XG_UI_TEST_ASSET_PICKER=<kind>[:tab=recent|fav|dir][:drill=<Source>/<folder>/...][:search=<text, @tag, +tag>][:star=<name>][:pick=<name>]:
        // opens with that tab, folder or search, and logs the rows a few frames later.
        private static string? TestOption(string name) => _testOpen is null ? null : ItemPicker.HookOptions(_testOpen.Split(':').Skip(1))(name);

        private static bool HasTag(IAssetBrowser? browser, string kind, in AssetChoice choice, string tag)
        {
            if (!tag.StartsWith('@'))
            {
                if (browser is null)
                    return false;
                foreach (string t in browser.TagsOf(choice.Guid))
                    if (string.Equals(t, tag, StringComparison.OrdinalIgnoreCase))
                        return true;
                return false;
            }
            int colon = tag.IndexOf(':');
            if (colon < 0)
                return false;
            string group = tag[1..colon];
            string value = tag[(colon + 1)..];
            return group switch
            {
                "source" => string.Equals(choice.SourceKey.Split(':')[0], value, StringComparison.OrdinalIgnoreCase) || string.Equals(choice.SourceKey, value, StringComparison.OrdinalIgnoreCase),
                "ext" => string.Equals(AssetNames.Extension(choice.Path).TrimStart('.'), value, StringComparison.OrdinalIgnoreCase),
                "type" => string.Equals(kind, value, StringComparison.OrdinalIgnoreCase),
                _ => false,
            };
        }

        // The assets of one kind as picker items: the project, the engine's built-ins and kits, with None, the current
        // value and the field's Extra choices as fixed rows.
        private sealed class AssetPickerSource : IPickerSource
        {
            private static readonly IReadOnlyList<PickerTab> _tabs = new[] { PickerTab.Recent, PickerTab.Favorites, PickerTab.Directory };
            private readonly AssetPicker _owner;
            private readonly PickerTags _tags = new();
            private readonly List<PickerItem> _items = new();
            private IAssetBrowser? _browser;
            private string _kind = string.Empty;
            private bool _large;

            public AssetPickerSource(AssetPicker owner) => _owner = owner;

            public string HistoryKey => "asset:" + _kind;
            public IReadOnlyList<PickerItem> Items => _items;
            public IReadOnlyList<PickerTab> Tabs => _tabs;
            public ITagSource TagSource => _tags;
            public float Width => _large ? LargePopupWidth : PopupWidth;
            public float ListMaxHeight => _large ? LargeListMaxHeight : AssetPicker.ListMaxHeight;
            public string LogLabel => $"[AssetPicker] {_kind}";
            public string LogSuffix(int hidden) => $", {hidden} editor-only hidden, referrer {CurrentReferrer ?? "runtime"}";

            public string? SelectedKey
            {
                get
                {
                    string? selected = _browser?.SelectedGuid(_kind);
                    if (selected is null)
                        return null;
                    AssetChoice choice = new(selected, _browser!.PathOf(selected) ?? string.Empty, string.Empty);
                    return (_owner.Filter is { } accept && !accept(choice)) || !CanPick(choice) ? null : selected;
                }
            }

            public string SelectedTooltip => AssetBrowser.NameOf(_browser?.SelectedGuid(_kind));

            public string? HiddenNote(int hidden) => hidden == 1 ? "1 editor-only asset hidden" : $"{hidden} editor-only assets hidden";

            public string HiddenTooltip => "Assets in a folder named Editor are editor-only, and runtime assets can't reference them. Editor assets may reference anything.";

            // Rebuilt every frame the field draws (the asset list can change any frame).
            public void Prepare(IAssetBrowser? browser, string kind, bool force)
            {
                _browser = browser;
                _kind = kind;
                _large = browser?.HasThumbnails(kind) ?? false;
                if (!force && !_owner._open && !_owner._picker.IsOpen)
                    return;
                _items.Clear();
                IEnumerable<AssetChoice> all = (browser?.List(kind) ?? Array.Empty<AssetChoice>()).Concat(browser?.ListBuiltIn(kind) ?? EngineAssets.List(kind));
                if (_owner.Filter is { } accept)
                    all = all.Where(c => accept(c));
                foreach (AssetChoice choice in all)
                    _items.Add(new PickerItem
                    {
                        Key = choice.Guid,
                        Path = choice.Path,
                        Name = choice.Name,
                        SourceKey = choice.SourceKey,
                        SourceLabel = choice.SourceLabel,
                        SourceOrder = choice.Source switch { AssetSource.Project => 0, AssetSource.BuiltIn => 1, _ => 2 },
                        RootDepth = choice.Source == AssetSource.Kit ? 2 : 1,
                        EditorOnly = AssetScope.IsEditorOnly(choice.Path),
                        Pickable = CanPick(choice),
                        Data = choice,
                    });
                _tags.Update(browser, kind, _items);
            }

            public bool HasTag(PickerItem item, string tag) => item.Data is AssetChoice choice && AssetPicker.HasTag(_browser, _kind, choice, tag);

            public DrillRow RowOf(PickerItem item, string? sub, bool showSource) =>
                ChoiceRow(item.Data is AssetChoice choice ? choice : new AssetChoice(item.Key, item.Path, item.Name), sub, showSource, _large);

            private DrillRow ChoiceRow(in AssetChoice choice, string? sub, bool showSource, bool large)
            {
                bool pending = choice.Guid.StartsWith(PendingPrefix, StringComparison.Ordinal);
                IReadOnlyList<string>? tags = pending || _browser is null ? null : _browser.TagsOf(choice.Guid);
                return new DrillRow(DrillRowKind.Choice, pending || choice.Path.Length == 0 ? choice.Name : AssetNames.DisplayName(choice.Path), pending ? Icon.File : _browser?.IconOf(_kind) ?? Icon.File,
                    pending ? new Color32(240, 196, 106, 255) : _browser?.IconColorOf(_kind) ?? default, showSource ? choice.SourceLabel : null,
                    choice.Path.Length > 0 && !pending ? choice.Path : null, Large: large && !pending, Sub: sub, Thumbnail: pending ? null : choice.Guid,
                    EditorOnly: AssetScope.IsEditorOnly(choice.Path), Tags: tags is { Count: > 0 } ? tags : null);
            }

            public DrillRow SourceRow(IGrouping<string, PickerItem> source, string label, int count, string current)
            {
                AssetChoice first = source.First().Data is AssetChoice c ? c : default;
                bool builtIn = first.Source == AssetSource.BuiltIn;
                string tip = builtIn ? "The engine's built-in assets (read-only)" : first.Source == AssetSource.Kit ? $"The assets of the kit {first.SourceLabel}" : "The project's Assets folder";
                return new DrillRow(DrillRowKind.Choice, label, builtIn ? Icon.Data : Icon.Folder,
                    builtIn ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconObject), count.ToString(), tip, Pick: false, Drill: true,
                    InPath: current.Length > 0 && source.Any(i => i.Key == current));
            }

            public void PinnedRows(List<PinnedRow> rows, string current)
            {
                if (_owner.Extra is { Count: > 0 } extra)
                {
                    rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Header, _owner.ExtraHeader), null));
                    foreach (AssetChoice choice in extra)
                        rows.Add(new PinnedRow(ChoiceRow(choice, null, false, false) with { Current = choice.Guid == current }, choice.Guid));
                }
                if (_owner.AllowNone)
                    rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Choice, "None", Current: current.Length == 0), string.Empty));
                string? currentPath = string.IsNullOrEmpty(current) || current.StartsWith(PendingPrefix, StringComparison.Ordinal) ? null : _browser?.PathOf(current) ?? EngineAssets.PathOf(current);
                if (currentPath is null)
                    return;
                rows.Add(new PinnedRow(new DrillRow(DrillRowKind.Header, "Current"), null));
                string? currentKit = _browser?.KitOf(currentPath);
                AssetSource currentSource = AssetScope.IsBuiltIn(currentPath) ? AssetSource.BuiltIn : currentKit is not null ? AssetSource.Kit : AssetSource.Project;
                rows.Add(new PinnedRow(ChoiceRow(new AssetChoice(current, currentPath, AssetNames.DisplayName(currentPath), currentSource, currentKit),
                    PickerModel.FolderOf(currentPath), true, _large) with { Current = true }, current));
            }

            public void SearchExtras(List<PinnedRow> rows, string text, TagQuery query, string current)
            {
                if (_owner.Extra is not { Count: > 0 } extra || !query.IsEmpty)
                    return;
                foreach (AssetChoice choice in extra)
                    if (text.Length == 0 || choice.Path.Contains(text, StringComparison.OrdinalIgnoreCase) || choice.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                        rows.Add(new PinnedRow(ChoiceRow(choice, null, false, false) with { Current = choice.Guid == current }, choice.Guid));
            }
        }

        // The picker's tags: the user tags of the kind, and @type, @ext and @source over the listed choices.
        private sealed class PickerTags : ITagSource
        {
            private IReadOnlyList<TagCount> _user = Array.Empty<TagCount>();
            private readonly List<TagCount> _attributes = new();
            private Icon _kindIcon = Icon.File;
            private Color32 _kindColor;

            public void Update(IAssetBrowser? browser, string kind, IReadOnlyList<PickerItem> items)
            {
                _user = browser?.TagCounts(kind) ?? Array.Empty<TagCount>();
                _kindIcon = browser?.IconOf(kind) ?? Icon.File;
                _kindColor = browser?.IconColorOf(kind) ?? Style.Color(StyleColor.Icon);
                _attributes.Clear();
                int total = 0;
                Dictionary<string, int> exts = new(StringComparer.OrdinalIgnoreCase);
                foreach (IGrouping<string, PickerItem> source in PickerModel.Sources(items))
                {
                    int count = source.Count(c => c.Pickable);
                    total += count;
                    if (count > 0)
                        _attributes.Add(new TagCount("@source:" + source.Key.Split(':')[0], count));
                    foreach (PickerItem item in source)
                    {
                        string ext = AssetNames.Extension(item.Path).TrimStart('.');
                        if (ext.Length > 0 && item.Pickable)
                            exts[ext] = exts.TryGetValue(ext, out int n) ? n + 1 : 1;
                    }
                }
                if (total > 0)
                    _attributes.Insert(0, new TagCount("@type:" + kind, total));
                foreach ((string ext, int count) in exts.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                    _attributes.Add(new TagCount("@ext:" + ext, count));
            }

            public IReadOnlyList<TagCount> UserTags() => _user;

            public IReadOnlyList<TagCount> AttributeTags() => _attributes;

            public Icon IconOf(string tag) => tag.StartsWith("@type:") ? _kindIcon : tag.StartsWith("@ext:") ? Icon.File : tag.StartsWith("@source:") ? Icon.Folder : Icon.Tag;

            public Color32 ColorOf(string tag) => tag.StartsWith("@type:") ? _kindColor : tag.StartsWith('@') ? Style.Color(StyleColor.Icon) : Style.Color(StyleColor.IconComponent);
        }
    }

    // [CollisionMesh] on a model AssetReference: lists only models whose cooked collision has what the sibling mode field
    // (a ColliderMeshMode: 0 = convex hull, 1 = triangle mesh) needs, and says so when the chosen model lacks it.
    [CustomPropertyDrawer(typeof(CollisionMeshAttribute))]
    public sealed class CollisionMeshDrawer : PropertyDrawer
    {
        private readonly CollisionMeshPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            CollisionMeshAttribute attribute = Attribute as CollisionMeshAttribute ?? new CollisionMeshAttribute();
            bool triangles = property.Sibling(attribute.ModeField) is { } mode && System.Convert.ToInt32(mode.Value) == 1;
            SerializedProperty? itemField = attribute.ItemField.Length > 0 ? property.Sibling(attribute.ItemField) : null;
            IAssetBrowser? browser = AssetBrowser.Current;
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string guid = value.IsNone ? string.Empty : value.ToString();
            ResourceGUID itemValue = itemField?.Value is ResourceGUID current ? current : default;
            string item = itemValue.IsZero ? string.Empty : itemValue.ToString();
            _picker.Triangles = triangles;
            if (_picker.Field(property.Name, label, ref guid, ref item))
            {
                property.Value = AssetReference.FromText(guid);
                if (itemField is not null)
                    itemField.Value = ParseGuid(item);
            }
            if (Problem(guid, item, triangles) is string problem)
                Gui.PropertyLabel(" ", problem);
        }

        // Why a model (item "" = the whole model) can't be a hull or triangle mesh collider, or null when it can.
        public static string? Problem(string guid, string item, bool triangles)
        {
            if (guid.Length == 0 || AssetBrowser.Current is not { } browser)
                return null;
            CollisionAssets.Summary? picked = item.Length == 0 ? browser.CollisionOf(guid)
                : browser.CollisionItemsOf(guid).FirstOrDefault(i => string.Equals(i.ItemGuid, item, StringComparison.OrdinalIgnoreCase)) is { ItemGuid: not null } found ? found.Summary : null;
            if (picked is { } s && (triangles ? s.HasMesh : s.HasHull))
                return null;
            return picked is null && item.Length > 0 ? "That mesh has no collision any more: pick another"
                : triangles ? "No triangle mesh here: set its Collision to Convex Hull and Triangle Mesh" : "No collision: set its Collision to Convex Hull";
        }

        public static ResourceGUID ParseGuid(string text) =>
            text.Length == 32 && ulong.TryParse(text[..16], System.Globalization.NumberStyles.HexNumber, null, out ulong hi) &&
            ulong.TryParse(text[16..], System.Globalization.NumberStyles.HexNumber, null, out ulong lo) ? new ResourceGUID(hi, lo) : default;
    }

    // The collision item is picked through the [CollisionMesh] field's drill-down, so its own row draws nothing.
    [CustomPropertyDrawer(typeof(CollisionItemAttribute))]
    public sealed class CollisionItemDrawer : PropertyDrawer
    {
        public override void OnGUI(SerializedProperty property, string label)
        {
        }
    }

    // Draws AssetReference fields as asset pickers; [AssetType("mesh")] on the field picks the kind (default any file).
    [CustomPropertyDrawer(typeof(AssetReference))]
    public sealed class AssetReferenceDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            AssetReference value = property.Value is AssetReference reference ? reference : default;
            string kind = (FieldInfo is null ? null : TypeBridge.GetAttributeData(FieldInfo, typeof(AssetTypeAttribute)))?.ConstructorArguments
                .FirstOrDefault().Value as string ?? "other";
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, kind, ref guid))
                property.Value = AssetReference.FromText(guid);
        }
    }

    // Draws PrefabRef fields as prefab pickers.
    [CustomPropertyDrawer(typeof(PrefabRef))]
    public sealed class PrefabRefDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            PrefabRef value = property.Value is PrefabRef reference ? reference : default;
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, "prefab", ref guid))
                property.Value = PrefabRef.FromText(guid);
        }
    }

    [CustomPropertyDrawer(typeof(xg.ui.UIDocumentRef))]
    public sealed class UIDocumentRefDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            string guid = property.Value is xg.ui.UIDocumentRef reference ? reference.ToString() : string.Empty;
            if (_picker.Field(property.Name, label, "uidocument", ref guid))
                property.Value = xg.ui.UIDocumentRef.FromText(guid);
        }
    }

    [CustomPropertyDrawer(typeof(xg.ui.UIThemeRef))]
    public sealed class UIThemeRefDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            string guid = property.Value is xg.ui.UIThemeRef reference ? reference.ToString() : string.Empty;
            if (_picker.Field(property.Name, label, "uitheme", ref guid))
                property.Value = xg.ui.UIThemeRef.FromText(guid);
        }
    }

    // The project's Choreo Graphs.
    [CustomPropertyDrawer(typeof(ChoreoGraphRef))]
    public sealed class ChoreoGraphRefDrawer : PropertyDrawer
    {
        private readonly AssetPicker _picker = new();

        public override void OnGUI(SerializedProperty property, string label)
        {
            ChoreoGraphRef value = property.Value is ChoreoGraphRef reference ? reference : default;
            string guid = value.ToString();
            if (_picker.Field(property.Name, label, "choreograph", ref guid))
                property.Value = ChoreoGraphRef.FromText(guid);
        }
    }
}
