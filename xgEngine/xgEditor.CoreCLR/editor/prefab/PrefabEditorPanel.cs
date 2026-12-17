// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The Prefab Editor panel (Center slot, next to Scene and Game): one .xcf at a time, edited in isolation. Switching
    // to another prefab while this one has unsaved changes asks to save, discard or cancel.
    [PanelTool("Prefab Editor", Icon = "Prefab", IconColor = "#E8649A", Unique = true, Priority = 5, Tooltip = "Edit .xcf prefabs and variants")]
    public sealed class PrefabEditorPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const string SwitchModalId = "prefab_switch";

        private readonly PrefabEditorView _view = new();
        private string? _pendingPath;
        private bool _openSwitch;

        public override string Title => "Prefab Editor";
        public override string? MenuPath => "General/Prefab Editor";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.Prefab;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public PrefabEditorView View => _view;
        public PrefabEditorDriver? Driver => _view.Driver;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        public static PrefabEditorPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<PrefabEditorPanel>().Any(p => p.IsOpen);
            PrefabEditorPanel panel = Open<PrefabEditorPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        public JsonObject? SaveState() =>
            Driver is { } driver ? new JsonObject { ["asset"] = driver.Path, ["tab"] = _view.Tab } : null;

        public void LoadState(JsonObject state)
        {
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length == 0 || ProjectService.Assets is not { } assets || !File.Exists(assets.FullPath(asset)))
                return;
            Edit(asset);
            _view.Tab = LayoutState.Integer(state, "tab", _view.Tab);
        }

        public void Edit(string path)
        {
            if (Driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (Driver is { HasPendingChanges: true })
            {
                _pendingPath = path;
                _openSwitch = true;
                return;
            }
            Switch(path);
        }

        private void Switch(string path)
        {
            Driver?.Dispose();
            _view.Driver = new PrefabEditorDriver(path);
            _view.Selected = null;
            Debug.Log($"[Prefabs] Editing {path}");
        }

        protected override void OnGUI()
        {
            if (Driver is { } driver && ProjectService.Assets is { } assets && !File.Exists(assets.FullPath(driver.Path)))
            {
                driver.Dispose();
                _view.Driver = null;
            }
            _view.OnGUI();
            DrawSwitchPrompt();
        }

        private void DrawSwitchPrompt()
        {
            if (_openSwitch)
            {
                _openSwitch = false;
                Gui.OpenPopup(SwitchModalId);
            }
            using var modal = Gui.Modal(SwitchModalId, "Unsaved prefab", new Vector2(340.0f, 0.0f));
            if (!modal.IsOpen || _pendingPath is not string pending)
                return;
            Gui.Label($"{Driver?.Name} has unsaved changes.");
            using (Gui.Horizontal())
            {
                Gui.FlexibleSpace();
                if (Gui.Button("Cancel"))
                {
                    _pendingPath = null;
                    Gui.CloseModal();
                }
                if (Gui.Button("Discard"))
                {
                    Switch(pending);
                    _pendingPath = null;
                    Gui.CloseModal();
                }
                if (Gui.Button("Save"))
                {
                    Driver?.Apply();
                    Switch(pending);
                    _pendingPath = null;
                    Gui.CloseModal();
                }
            }
        }

        protected override void OnDestroy() => Driver?.Dispose();
    }

    // The Prefab Editor's layout: header (name, unsaved dot, variant breadcrumb, problems), left column (Tools, the actor
    // tree with layer colours, removed ghosts and placeholders), preview, side tabs and the selected actor's cards.
    public sealed class PrefabEditorView
    {
        private const float LeftWidth = 240.0f;
        private const float RightWidth = 360.0f;
        private const float RowHeight = 22.0f;
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const string AddPrefabId = "prefab_add_prefab";
        private const string RebaseId = "prefab_rebase";
        private const string AddComponentId = "prefab_add_component";
        private const string FieldMenuId = "prefab_field_menu";

        private static readonly string[] _tabNames = { "All", "Actor", "Components", "Parameters and Locks" };
        private static readonly Icon[] _tabIcons = { Icon.Cards, Icon.Info, Icon.Component, Icon.Lock };

        private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(PrefabResolvedActor Actor, int Depth, bool HasChildren)> _rows = new();
        private readonly Dictionary<string, FieldPrototype> _prototypes = new(StringComparer.Ordinal);
        private readonly TextBuffer _name = new(128);
        private readonly TextBuffer _search = new(64);
        private readonly EditorRows _decorator;
        private ListState _list;
        private string? _nameFor;
        private string? _nameSeen;
        private Vector2 _popupAt;
        private (string Path, string Component, string Field)? _fieldMenu;
        private bool _openFieldMenu;
        private int _hookFrames;
        private string? _pendingPopup;

        public PrefabEditorView() => _decorator = new EditorRows(this);

        public PrefabEditorDriver? Driver { get; set; }
        public string? Selected { get; set; }
        public int Tab { get; set; }

        private sealed class FieldPrototype
        {
            public required SerializedObject Serialized { get; init; }
            public required string Stored { get; init; }
            public required JsonObject Fields { get; set; }
        }

        public void OnGUI()
        {
            Vector2 size = Gui.AvailableSize;
            if (size.x <= 1.0f || size.y <= 1.0f)
                return;
            PrefabEditorDriver? driver = Driver;
            if (driver is not null && (Selected is null || driver.Resolved.Find(Selected) is null))
                Selected = driver.Resolved.Root;
            UpdateHook(driver);
            using (var top = Gui.ScrollArea("##prefab_header", new Vector2(0.0f, 34.0f), ScrollAreaFlags.Padded))
            {
                if (top.IsOpen)
                {
                    FillBackground();
                    DrawHeader(driver);
                }
            }
            float bodyHeight = MathF.Max(Gui.AvailableSize.y, 120.0f);
            using (Gui.Horizontal(0.0f))
            {
                using (var left = Gui.ScrollArea("##prefab_left", new Vector2(LeftWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (left.IsOpen)
                    {
                        FillBackground();
                        DrawTools(driver);
                        DrawTree(driver);
                    }
                }
                using (var center = Gui.ScrollArea("##prefab_center", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (center.IsOpen)
                    {
                        FillBackground();
                        DrawPreview(driver);
                        DrawSummary(driver);
                    }
                }
                List<SideTab> tabs = new();
                for (int i = 0; i < _tabNames.Length; i++)
                    tabs.Add(new SideTab(_tabNames[i], _tabIcons[i]) { DividerBefore = i == 1 });
                int tab = Tab;
                SideTabs.Draw("##prefab_tabs", bodyHeight, TabEdge.Left, tabs, ref tab);
                Tab = tab;
                using (var right = Gui.ScrollArea("##prefab_right", new Vector2(RightWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (right.IsOpen)
                    {
                        FillBackground();
                        DrawProperties(driver);
                        if (driver is not null)
                            DrawFieldMenu(driver);
                    }
                }
            }
        }

        private static void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        // XG_UI_TEST_PREFAB_EDIT=<.xcf>[:select=<name>][:tab=<n>][:addprefab][:rebase][:field=<name>][:save]
        private void UpdateHook(PrefabEditorDriver? driver)
        {
            string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB_EDIT");
            if (hook is null || driver is null || _hookFrames < 0 || ++_hookFrames != 60)
                return;
            _hookFrames = -1;
            foreach (string part in hook.Split(':').Skip(1))
            {
                if (part.StartsWith("select=", StringComparison.Ordinal))
                    Selected = driver.Resolved.Live.FirstOrDefault(a => a.Name == part[7..])?.Path ?? Selected;
                else if (part.StartsWith("tab=", StringComparison.Ordinal) && int.TryParse(part[4..], out int tab))
                    Tab = tab;
                else if (part == "addprefab")
                    _pendingPopup = AddPrefabId;
                else if (part == "rebase")
                    _pendingPopup = RebaseId;
                else if (part == "save")
                    driver.Apply();
            }
            Debug.Log($"[Prefabs] Editor hook: {driver.Name}, {driver.Resolved.Live.Count()} actor(s), selected {driver.Resolved.Find(Selected ?? string.Empty)?.Name}, problems {driver.Problems().Count}, nest itself: {driver.AddPrefabBlockedReason(driver.Guid) ?? "allowed"}");
        }

        // ------------------------------------------------------------
        // Header
        // ------------------------------------------------------------
        private static void DrawHeader(PrefabEditorDriver? driver)
        {
            if (driver is null)
            {
                Gui.Label("Open a prefab (.xcf) to edit it.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##icon", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Prefab, new Vector2(8.0f, 9.0f), 14.0f, driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab);
                List<string> chain = new();
                for (string guid = driver.Draft.Base; guid.Length > 0 && chain.Count <= PrefabAsset.MaxDepth && !chain.Contains(guid); guid = PrefabCache.Get(guid)?.Base ?? string.Empty)
                    chain.Add(guid);
                chain.Reverse();
                for (int i = 0; i < chain.Count; i++)
                {
                    if (Gui.Button(PrefabCache.NameOf(chain[i])) && PrefabCache.PathOf(chain[i]) is string basePath)
                        PrefabEditorPanel.Open(basePath);
                    Gui.Tooltip("A base of this variant; click to edit it");
                    Gui.Label(">");
                }
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(driver.Name);
                if (driver.HasPendingChanges)
                {
                    using (var dot = Gui.Canvas("##unsaved", new Vector2(8.0f, 18.0f)))
                        dot.Draw.CircleFilled(new Vector2(4.0f, 9.0f), 3.5f, Style.Color(StyleColor.IconWarning));
                    Gui.Tooltip("Unsaved changes");
                }
                using (Gui.Font(FontStyle.Mono))
                {
                    Vector2 size = Gui.MeasureText(driver.Path);
                    using var path = Gui.Canvas("##path", new Vector2(size.x + 4.0f, 18.0f));
                    path.Draw.Text(new Vector2(0.0f, MathF.Round(9.0f - size.y * 0.5f)), Style.Color(StyleColor.TextDim), driver.Path);
                }
                Gui.FlexibleSpace();
                List<string> problems = driver.Problems();
                if (problems.Count > 0)
                {
                    using (var mark = Gui.Canvas("##problems", new Vector2(16.0f, 18.0f)))
                        mark.Draw.Icon(Icon.Warning, new Vector2(8.0f, 9.0f), 13.0f, Style.Color(StyleColor.IconWarning));
                    Gui.Label($"{problems.Count} problem(s)");
                    Gui.Tooltip(string.Join("\n", problems));
                }
            }
        }

        // ------------------------------------------------------------
        // Tools
        // ------------------------------------------------------------
        private void DrawTools(PrefabEditorDriver? driver)
        {
            using (Gui.Card("##prefab_tools", "Tools", Icon.Settings, null, Style.Color(StyleColor.Icon)))
            {
                bool dirty = driver?.HasPendingChanges == true;
                PrefabResolvedActor? selected = driver?.Resolved.Find(Selected ?? string.Empty);
                bool isRoot = selected is not null && string.Equals(selected.Path, driver!.Resolved.Root, StringComparison.OrdinalIgnoreCase);
                bool canAdd = driver is not null && selected is { Placeholder: PrefabPlaceholder.None, Removed: false };
                bool variant = driver?.Draft.IsVariant == true;
                float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
                float half = width * 0.5f;
                float step = RowHeight + 2.0f;
                using var canvas = Gui.Canvas("##prefab_tool_buttons", new Vector2(width, step * 5.0f + 4.0f));
                Painter draw = canvas.Draw;
                float y = 0.0f;
                bool save = ToggleButton.Draw(draw, "##save", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Save, null, "Save", null,
                    dirty ? "Write the prefab; every instance picks it up" : "No unsaved changes", false, dirty, dirty ? ToggleDot.Accent : ToggleDot.None).Clicked();
                bool revert = ToggleButton.Draw(draw, "##revert", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.None, null, "Revert", null,
                    "Drop the unsaved changes", false, dirty, ToggleDot.None).Clicked();
                y += step;
                bool addActor = ToggleButton.Draw(draw, "##add_actor", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Actor, new Color32(232, 156, 80, 255),
                    "Add Actor", null, "Add an actor under the selected one", false, canAdd, ToggleDot.None).Clicked();
                Result addPrefab = ToggleButton.Draw(draw, "##add_prefab", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Prefab, PrefabStyle.Nested,
                    "Add Prefab", null, "Nest another prefab under the selected actor (prefabs that would make a loop are disabled)", false, canAdd, ToggleDot.None);
                Rect addPrefabRect = Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight);
                y += step;
                bool restore = selected is { Removed: true };
                bool remove = ToggleButton.Draw(draw, "##remove", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), restore ? Icon.Plus : Icon.Trash, null,
                    restore ? "Restore" : "Remove", null, restore ? "Bring back the actor the variant removed" : "Remove the selected actor and its children",
                    false, driver is not null && selected is not null && !isRoot, ToggleDot.None).Clicked();
                y += step;
                bool createVariant = ToggleButton.Draw(draw, "##variant", Rect.FromXYWH(1.0f, y, width - 2.0f, RowHeight), Icon.Prefab, PrefabStyle.Variant,
                    "Create Variant", null, "Create a prefab based on this one that records only what it changes", false, driver is not null && !dirty, ToggleDot.None).Clicked();
                y += step;
                bool rebase = ToggleButton.Draw(draw, "##rebase", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Branch, null, "Rebase...", null,
                    variant ? "Base this variant on another prefab" : "Only a variant has a base", false, variant, ToggleDot.None).Clicked();
                bool flatten = ToggleButton.Draw(draw, "##flatten", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Stack, null, "Flatten...", null,
                    "Bake the base and nested prefabs into this prefab (it stops following them)", false, driver is not null && (variant || driver.Draft.Instances.Count > 0), ToggleDot.None).Clicked();
                if (driver is null)
                    return;
                if (_pendingPopup is string pending)
                {
                    _pendingPopup = null;
                    _popupAt = new Vector2(1.0f, y + RowHeight + 2.0f);
                    Gui.OpenPopup(pending);
                }
                if (save)
                    driver.Apply();
                if (revert)
                    driver.Revert();
                if (addActor && selected is not null && driver.AddActor(selected.Path, "Actor", out string added) is null)
                    Selected = Find(driver, added);
                if (addPrefab.Clicked())
                {
                    _popupAt = new Vector2(addPrefabRect.min.x, addPrefabRect.max.y + 2.0f);
                    Gui.OpenPopup(AddPrefabId);
                }
                if (remove && selected is not null)
                {
                    if (restore)
                        driver.Restore(selected.Path);
                    else
                        driver.Remove(selected.Path);
                }
                if (createVariant)
                    PrefabCreate.Variant(driver.Path);
                if (rebase)
                {
                    _popupAt = new Vector2(1.0f, y + RowHeight + 2.0f);
                    Gui.OpenPopup(RebaseId);
                }
                if (flatten)
                {
                    ConfirmDialog.Open(new ConfirmRequest
                    {
                        Title = "Flatten Prefab",
                        Message = $"Bake everything {driver.Name} gets from its base and nested prefabs into it?",
                        Detail = "It stops following them; nothing is saved until you press Save.",
                        YesLabel = "Flatten",
                        NoLabel = "Cancel",
                        Confirm = driver.Flatten,
                    });
                }
                DrawAddPrefab(driver);
                DrawRebase(driver);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static string Find(PrefabEditorDriver driver, string id) =>
            driver.Resolved.Actors.FirstOrDefault(a => a.Path == id || a.Path.EndsWith("/" + id, StringComparison.OrdinalIgnoreCase))?.Path ?? id;

        // The project's prefabs; the ones that would make a loop (or go too deep) are disabled with the reason.
        private void DrawAddPrefab(PrefabEditorDriver driver)
        {
            using var popup = Gui.Popup(AddPrefabId, _popupAt, new Vector2(300.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            Gui.SearchField("##prefab_search", _search, 0.0f);
            string filter = _search.Text.Trim();
            foreach ((string path, string guid) in ProjectPrefabs())
            {
                string name = AssetNames.DisplayName(path);
                if (filter.Length > 0 && !name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                string? why = driver.AddPrefabBlockedReason(guid);
                using (Gui.Id(guid))
                using (Gui.Disabled(why is not null))
                {
                    if (Gui.Button(why is null ? name : $"{name} (blocked)") && why is null && Selected is not null && driver.AddPrefab(Selected, guid, out string id) is null)
                    {
                        Selected = Find(driver, id);
                        Gui.ClosePopup();
                    }
                }
                Gui.Tooltip(why ?? path);
            }
        }

        private void DrawRebase(PrefabEditorDriver driver)
        {
            using var popup = Gui.Popup(RebaseId, _popupAt, new Vector2(300.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            using (Gui.Font(FontStyle.Bold))
                Gui.Label("Base this variant on");
            foreach ((string path, string guid) in ProjectPrefabs())
            {
                string? why = driver.RebaseBlockedReason(guid);
                using (Gui.Id(guid))
                using (Gui.Disabled(why is not null))
                {
                    if (Gui.Button(why is null ? AssetNames.DisplayName(path) : $"{AssetNames.DisplayName(path)} (blocked)") && why is null)
                    {
                        driver.Rebase(guid);
                        Gui.ClosePopup();
                    }
                }
                Gui.Tooltip(why ?? path);
            }
        }

        private static IEnumerable<(string Path, string Guid)> ProjectPrefabs()
        {
            if (ProjectService.Assets is not { } assets)
                yield break;
            foreach (AssetEntry entry in assets.Index.Entries.Where(e => e.Kind == AssetKind.Prefab).OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase))
                if (assets.GuidOf(entry.RelPath) is string guid)
                    yield return (entry.RelPath, guid);
        }

        // ------------------------------------------------------------
        // Actor tree
        // ------------------------------------------------------------
        private void Flatten(PrefabResolved resolved, string parent, int depth, HashSet<string> seen)
        {
            foreach (PrefabResolvedActor actor in resolved.ChildrenOf(parent))
            {
                if (!seen.Add(actor.Path))
                    continue;
                bool hasChildren = resolved.ChildrenOf(actor.Path).Any();
                _rows.Add((actor, depth, hasChildren));
                if (hasChildren && !_collapsed.Contains(actor.Path))
                    Flatten(resolved, actor.Path, depth + 1, seen);
            }
        }

        private void DrawTree(PrefabEditorDriver? driver)
        {
            using var card = Gui.Card("##prefab_tree", "Actors", Icon.Hierarchy, null, Style.Color(StyleColor.Icon));
            if (driver is null)
                return;
            PrefabResolved resolved = driver.Resolved;
            _rows.Clear();
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            if (resolved.RootActor is { } root)
            {
                seen.Add(root.Path);
                bool hasChildren = resolved.ChildrenOf(root.Path).Any();
                _rows.Add((root, 0, hasChildren));
                if (hasChildren && !_collapsed.Contains(root.Path))
                    Flatten(resolved, root.Path, 1, seen);
            }
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.NoStripes;
            using ListScope list = Gui.List("##prefab_rows", ref _list, new Vector2(0.0f, MathF.Max(_rows.Count, 1) * RowHeight + 6.0f));
            if (!list.IsOpen)
                return;
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
            {
                (PrefabResolvedActor actor, int depth, bool hasChildren) = _rows[i];
                bool selected = string.Equals(actor.Path, Selected, StringComparison.OrdinalIgnoreCase);
                bool expanded = !_collapsed.Contains(actor.Path);
                TreeRowFlags flags = (hasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);
                using TreeRowScope scope = Gui.TreeRow(i, depth, flags);
                if (scope.Toggled || (scope.DoubleClicked && hasChildren))
                {
                    if (!_collapsed.Remove(actor.Path))
                        _collapsed.Add(actor.Path);
                }
                else if (scope.Clicked)
                {
                    Selected = actor.Path;
                }
                Painter draw = scope.Draw;
                if (selected)
                    EditorStyle.SelectionBar(draw, -(TreeArrowOffset + depth * TreeIndent), RowHeight);
                bool isRoot = i == 0;
                bool nestedRoot = actor.Instance.Length > 0 && string.Equals(actor.Path, actor.Instance + "/" + actor.Actor.Id, StringComparison.OrdinalIgnoreCase) && resolved.Find(actor.Instance) is null;
                (Icon icon, Color32 color) = actor.Placeholder != PrefabPlaceholder.None ? (Icon.Warning, PrefabStyle.Broken)
                    : isRoot ? (Icon.Prefab, driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab)
                    : nestedRoot ? (Icon.Prefab, PrefabStyle.Nested)
                    : actor.Layer == PrefabLayer.Nested ? (Icon.Actor, PrefabStyle.Nested)
                    : actor.Layer == PrefabLayer.Variant ? (Icon.Actor, PrefabStyle.Variant)
                    : (Icon.Actor, new Color32(232, 156, 80, 255));
                draw.Icon(icon, new Vector2(7.0f, RowHeight * 0.5f), 13.0f, actor.Removed ? PrefabStyle.Fade(color, 90) : color);
                string name = actor.Placeholder switch
                {
                    PrefabPlaceholder.Cycle => $"{PrefabCache.NameOf(actor.PlaceholderPrefab)} (loop)",
                    PrefabPlaceholder.Missing => $"{PrefabCache.NameOf(actor.PlaceholderPrefab)} (missing)",
                    PrefabPlaceholder.TooDeep => $"{PrefabCache.NameOf(actor.PlaceholderPrefab)} (too deep)",
                    _ => actor.Name.Length > 0 ? actor.Name : "(unnamed)",
                };
                Color32 text = actor.Removed || actor.Placeholder != PrefabPlaceholder.None ? Style.Color(StyleColor.TextDim)
                    : selected ? Style.Color(StyleColor.TextSelected) : Style.Color(StyleColor.Text);
                Vector2 size = Gui.MeasureText(name);
                draw.Text(new Vector2(18.0f, textY), text, name);
                if (actor.Removed)
                    draw.Line(new Vector2(17.0f, RowHeight * 0.5f), new Vector2(20.0f + size.x, RowHeight * 0.5f), PrefabStyle.Fade(PrefabStyle.Removed, 200));
                if (nestedRoot && actor.Prefab.Length > 0)
                    draw.Text(new Vector2(24.0f + size.x, textY), PrefabStyle.Fade(PrefabStyle.Nested, 200), PrefabCache.NameOf(actor.Prefab));
            }
        }

        // ------------------------------------------------------------
        // Preview and summary
        // ------------------------------------------------------------
        private static void DrawPreview(PrefabEditorDriver? driver)
        {
            using var card = Gui.Card("##prefab_preview", "Preview", Icon.Sphere, null, Style.Color(StyleColor.Icon));
            float side = MathF.Min(MathF.Max(Gui.AvailableSize.x, 64.0f), 320.0f);
            using var canvas = Gui.Canvas("##prefab_preview_image", new Vector2(MathF.Max(Gui.AvailableSize.x, 64.0f), side));
            Rect rect = Rect.FromXYWH((canvas.Size.x - side) * 0.5f, 0.0f, side, side);
            canvas.Draw.RectFilled(rect, Style.Color(StyleColor.SegmentBg), 4.0f);
            if (driver is null || ProjectService.Assets is not { } assets)
                return;
            AssetEntry? entry = assets.Index.Entries.FirstOrDefault(e => string.Equals(e.RelPath, driver.Path, StringComparison.OrdinalIgnoreCase));
            if (entry is not null)
                AssetThumbnails.Draw(canvas.Draw, rect, entry, side * 0.4f);
            if (PrefabThumbnails.Renderables(driver.Resolved) == 0)
                canvas.Draw.Text(new Vector2(rect.min.x + 8.0f, rect.max.y - 22.0f), Style.Color(StyleColor.TextDim), "Nothing renders: the icon stands in");
        }

        private static void DrawSummary(PrefabEditorDriver? driver)
        {
            if (driver is null)
                return;
            Gui.Space(EditorStyle.BarGap);
            using var card = Gui.Card("##prefab_summary", "Summary", Icon.Info, null, Style.Color(StyleColor.Icon));
            PrefabResolved resolved = driver.Resolved;
            Gui.PropertyLabel("Kind", driver.Draft.IsVariant ? $"Variant of {PrefabCache.NameOf(driver.Draft.Base)}" : "Prefab");
            Gui.PropertyLabel("Actors", $"{resolved.Live.Count()} ({driver.Draft.Actors.Count} own)");
            Gui.PropertyLabel("Nested prefabs", string.Join(", ", driver.Draft.Instances.Select(n => PrefabCache.NameOf(n.Prefab))) is { Length: > 0 } nested ? nested : "none");
            if (driver.Draft.IsVariant)
                Gui.PropertyLabel("Overrides", driver.Draft.Overrides.Count.ToString());
            Gui.PropertyLabel("Parameters", driver.Draft.Parameters.Count.ToString());
            Gui.PropertyLabel("Locked fields", driver.Draft.Locked.Count.ToString());
            int instances = PrefabInstances.All.Count(i => i.Uses.Contains(driver.Guid));
            Gui.PropertyLabel("Open instances", instances.ToString());
        }

        // ------------------------------------------------------------
        // Properties
        // ------------------------------------------------------------
        private void DrawProperties(PrefabEditorDriver? driver)
        {
            if (driver is null)
                return;
            if (driver.Error is not null)
            {
                Gui.Label(driver.Error);
                return;
            }
            if (Tab == 3)
            {
                DrawExposed(driver);
                return;
            }
            if (driver.Resolved.Find(Selected ?? string.Empty) is not PrefabResolvedActor actor)
            {
                Gui.Label("Select an actor in the tree.");
                return;
            }
            using (Gui.Horizontal(EditorStyle.BarGap))
            {
                using (var icon = Gui.Canvas("##kind", new Vector2(16.0f, 18.0f)))
                    icon.Draw.Icon(Icon.Actor, new Vector2(8.0f, 9.0f), 14.0f, PrefabStyle.Of(actor.Layer));
                using (Gui.Font(FontStyle.Bold))
                    Gui.Label(actor.Name);
                Gui.FlexibleSpace();
                Gui.Label(actor.Layer switch
                {
                    PrefabLayer.Nested => $"From {PrefabCache.NameOf(actor.Prefab)}",
                    PrefabLayer.Variant => "Added by this variant",
                    _ => driver.Draft.IsVariant ? $"From {PrefabCache.NameOf(actor.Prefab)}" : "This prefab",
                });
            }
            if (actor.Removed)
            {
                Gui.Label("Removed by this variant (Restore brings it back).");
                return;
            }
            if (actor.Placeholder != PrefabPlaceholder.None)
            {
                Gui.Label(string.Join("\n", driver.Resolved.Errors.Where(e => e.Contains(PrefabCache.NameOf(actor.PlaceholderPrefab), StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty("This prefab can't be expanded here.")));
                return;
            }
            Gui.Space(EditorStyle.BarGap);
            EditorGUI.RowDecorator = _decorator;
            try
            {
                if (Tab == 0 || Tab == 1)
                    DrawActorCard(driver, actor);
                if (Tab == 0 || Tab == 2)
                    DrawComponents(driver, actor);
            }
            finally
            {
                EditorGUI.RowDecorator = null;
            }
        }

        private void DrawActorCard(PrefabEditorDriver driver, PrefabResolvedActor actor)
        {
            using var card = Gui.Card("##prefab_actor", "Actor", Icon.Info, null, Style.Color(StyleColor.Icon));
            if (_nameFor != actor.Path || _nameSeen != actor.Name)
            {
                _nameFor = actor.Path;
                _nameSeen = actor.Name;
                _name.Text = actor.Name;
            }
            if (Gui.Field("Name", _name) && _name.Text != actor.Name && _name.Text.Trim().Length > 0)
            {
                driver.Rename(actor.Path, _name.Text);
                _nameSeen = _name.Text;
            }
            bool isRoot = string.Equals(actor.Path, driver.Resolved.Root, StringComparison.OrdinalIgnoreCase);
            SceneActorAsset source = actor.Actor;
            (string Field, string Label, float[] Value, float Speed)[] rows =
            {
                ("position", "Position", source.Position, 0.1f),
                ("rotation", "Rotation", Euler(source.Rotation), 0.5f),
                ("scale", "Scale", source.Scale, 0.01f),
            };
            foreach ((string field, string label, float[] value, float speed) in rows)
            {
                if (isRoot && field == "position")
                {
                    Gui.PropertyLabel("Position", "Set by each instance");
                    continue;
                }
                Vector2 at = Gui.CursorPosition;
                float width = Gui.AvailableSize.x;
                Span<float> v = stackalloc float[3] { value[0], value[1], value[2] };
                Gui.TakeRowRightClick();
                if (Gui.Field(label, v, NumberFieldStyle.Tagged("x,y,z"), speed))
                {
                    JsonArray json = field == "rotation" ? FromEuler(v[0], v[1], v[2]) : new JsonArray(v[0], v[1], v[2]);
                    driver.SetField(actor.Path, PrefabResolved.TransformComponent, field, json);
                }
                bool rightClicked = Gui.TakeRowRightClick();
                _decorator.Mark(driver, actor.Path, PrefabResolved.TransformComponent, field,
                    new Rect(at, new Vector2(at.x + width, MathF.Max(Gui.CursorPosition.y - 2.0f, at.y + 4.0f))), rightClicked);
            }
        }

        private static float[] Euler(float[] q)
        {
            Vector3 e = Transform.ToEuler(new Quaternion(q[0], q[1], q[2], q[3]));
            return new[] { e.x, e.y, e.z };
        }

        private static JsonArray FromEuler(float x, float y, float z)
        {
            Quaternion q = Transform.FromEuler(new Vector3(x, y, z));
            return new JsonArray(q.x, q.y, q.z, q.w);
        }

        private void DrawComponents(PrefabEditorDriver driver, PrefabResolvedActor actor)
        {
            Gui.Space(EditorStyle.BarGap);
            string? remove = null;
            foreach (SceneComponentAsset component in actor.Actor.Components)
            {
                string key = ComponentTypeKeys.Current(component.Type);
                ComponentType? type = ComponentCatalog.Types.FirstOrDefault(t => t.Key == key);
                ComponentIcon icon = type is not null ? ComponentIcons.Get(type.Type) : default;
                using (Gui.Id(component.Id))
                {
                    using var card = Gui.Card("##prefab_component", type?.Name ?? key, type is not null ? icon.Icon : Icon.Script, type is not null ? icon.Texture : null,
                        type is not null ? icon.Color : Style.Color(StyleColor.IconData));
                    if (actor.ComponentOrigins.TryGetValue(component.Id, out var origin) && origin.Layer != driver.OwnLayer && origin.Layer != PrefabLayer.Base)
                        Gui.Label($"From {PrefabStyle.NameOf(origin.Layer)} {PrefabCache.NameOf(origin.Prefab)}");
                    if (type is null)
                        Gui.Label("This type isn't loaded (kept as saved).");
                    else if (Prototype(actor.Path, component, type.Type) is { } prototype)
                    {
                        _decorator.Begin(driver, actor.Path, component.Id);
                        EditorGUI.ObjectFields(prototype.Serialized);
                        JsonObject captured = ReloadState.CaptureFields(prototype.Serialized.Target);
                        foreach ((string field, JsonNode? value) in captured)
                            if (!JsonNode.DeepEquals(prototype.Fields[field], value))
                                driver.SetField(actor.Path, component.Id, field, value?.DeepClone());
                        prototype.Fields = captured;
                    }
                    if (component.Data.Count > 0)
                        Gui.Label($"{component.Data.Count} data element(s): edit them on an instance, then Apply.");
                    if (Gui.Button("Remove Component"))
                        remove = component.Id;
                }
                Gui.Space(2.0f);
            }
            if (remove is not null)
                driver.RemoveComponent(actor.Path, remove);
            if (Gui.Button("Add Component"))
            {
                ComponentCatalog.Invalidate();
                _search.Text = string.Empty;
                Rect button = Gui.ItemRect;
                _popupAt = new Vector2(button.min.x, button.max.y + 2.0f);
                Gui.OpenPopup(AddComponentId);
            }
            DrawAddComponent(driver, actor);
        }

        private FieldPrototype? Prototype(string path, SceneComponentAsset component, Type type)
        {
            string key = $"{path}|{component.Id}|{type.FullName}";
            string stored = component.Fields.ToJsonString();
            if (_prototypes.TryGetValue(key, out FieldPrototype? cached) && cached.Stored == stored)
                return cached;
            object instance;
            try
            {
                instance = Activator.CreateInstance(type)!;
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                return null;
            }
            ReloadState.ApplyFields(instance, component.Fields);
            FieldPrototype prototype = new() { Serialized = new SerializedObject(instance), Stored = stored, Fields = ReloadState.CaptureFields(instance) };
            _prototypes[key] = prototype;
            return prototype;
        }

        private void DrawAddComponent(PrefabEditorDriver driver, PrefabResolvedActor actor)
        {
            using var popup = Gui.Popup(AddComponentId, _popupAt, new Vector2(240.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            Gui.SearchField("##component_search", _search, 0.0f);
            string filter = _search.Text.Trim();
            foreach (ComponentType type in ComponentCatalog.Types.Where(t => t.Type != typeof(Transform)
                && (filter.Length == 0 || t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))).Take(40))
            {
                if (!Gui.Button(type.Name))
                    continue;
                JsonObject fields;
                try
                {
                    fields = ReloadState.CaptureFields(Activator.CreateInstance(type.Type)!);
                }
                catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
                {
                    fields = new JsonObject();
                }
                driver.AddComponent(actor.Path, type.Key, fields);
                Gui.ClosePopup();
            }
        }

        // Every parameter and lock of the prefab (its own and its bases'), with the actor and field.
        private static void DrawExposed(PrefabEditorDriver driver)
        {
            PrefabResolved resolved = driver.Resolved;
            void List(string title, Icon icon, IReadOnlyList<PrefabFieldRef> refs, bool parameters)
            {
                using var card = Gui.Card("##prefab_" + title, title, icon, null, Style.Color(StyleColor.Icon));
                if (refs.Count == 0)
                    Gui.Label(parameters ? "None. Right-click a field and choose Parameter: instances show it first." : "None. Right-click a field and choose Locked: instances can't change it.");
                for (int i = 0; i < refs.Count; i++)
                {
                    PrefabFieldRef r = refs[i];
                    using (Gui.Id(i))
                    using (Gui.Horizontal(4.0f))
                    {
                        Gui.Label($"{resolved.Find(r.Target)?.Name ?? r.Target} · {r.Field}");
                        Gui.FlexibleSpace();
                        bool own = parameters ? driver.IsParameter(r.Target, r.Component, r.Field) : driver.IsLocked(r.Target, r.Component, r.Field);
                        using (Gui.Disabled(!own))
                        {
                            if (Gui.Button("Remove"))
                            {
                                if (parameters)
                                    driver.SetParameter(r.Target, r.Component, r.Field, false);
                                else
                                    driver.SetLocked(r.Target, r.Component, r.Field, false);
                            }
                        }
                        if (!own)
                            Gui.Tooltip("Set by a base prefab");
                    }
                }
            }
            List("Parameters", Icon.Star, resolved.Parameters, true);
            Gui.Space(EditorStyle.BarGap);
            List("Locked", Icon.Lock, resolved.Locked, false);
        }

        private void DrawFieldMenu(PrefabEditorDriver driver)
        {
            if (_openFieldMenu)
            {
                _openFieldMenu = false;
                Gui.OpenPopup(FieldMenuId);
            }
            using var popup = Gui.Popup(FieldMenuId, _popupAt, new Vector2(220.0f, 0.0f), 4.0f);
            if (!popup.IsOpen || _fieldMenu is not { } menu)
                return;
            using (Gui.Font(FontStyle.Bold))
                Gui.Label(menu.Field);
            bool parameter = driver.IsParameter(menu.Path, menu.Component, menu.Field);
            bool locked = driver.IsLocked(menu.Path, menu.Component, menu.Field);
            if (Gui.Button(parameter ? "Not a Parameter" : "Parameter"))
            {
                driver.SetParameter(menu.Path, menu.Component, menu.Field, !parameter);
                Gui.ClosePopup();
            }
            Gui.Tooltip("Parameters show first on every instance");
            if (Gui.Button(locked ? "Unlock" : "Locked"))
            {
                driver.SetLocked(menu.Path, menu.Component, menu.Field, !locked);
                Gui.ClosePopup();
            }
            Gui.Tooltip("Instances and variants can't change a locked field");
            using (Gui.Disabled(!driver.Overrides(menu.Path, menu.Component, menu.Field)))
            {
                if (Gui.Button("Revert"))
                {
                    driver.RevertField(menu.Path, menu.Component, menu.Field);
                    Gui.ClosePopup();
                }
            }
        }

        // Field rows in the Prefab Editor: the layer strip, the ◆ notch on values this prefab overrides (a variant's or a
        // nested prefab's), parameter dots and locks; right-click opens Parameter / Locked / Revert.
        private sealed class EditorRows : IPropertyRowDecorator
        {
            private readonly PrefabEditorView _view;
            private PrefabEditorDriver? _driver;
            private string _path = string.Empty;
            private string _component = string.Empty;

            public EditorRows(PrefabEditorView view) => _view = view;

            public void Begin(PrefabEditorDriver driver, string path, string component)
            {
                _driver = driver;
                _path = path;
                _component = component;
            }

            public bool Decorate(SerializedProperty property, Rect row, bool rightClicked)
            {
                if (_driver is null)
                    return false;
                string path = property.PropertyPath;
                int cut = path.IndexOfAny(new[] { '.', '[' });
                return Mark(_driver, _path, _component, cut > 0 ? path[..cut] : path, row, rightClicked);
            }

            public bool Mark(PrefabEditorDriver driver, string path, string component, string field, Rect row, bool rightClicked)
            {
                PrefabResolved resolved = driver.Resolved;
                bool own = driver.Overrides(path, component, field);
                PrefabLayer? layer = resolved.LayerOf(path, component, field);
                Painter draw = Gui.Draw;
                if (own || layer is PrefabLayer.Variant or PrefabLayer.Nested)
                {
                    Color32 color = own ? (driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab) : PrefabStyle.Of(layer!.Value);
                    draw.RectFilled(Rect.FromXYWH(row.min.x - 5.0f, row.min.y + 1.0f, 2.0f, row.Height - 2.0f), color);
                    if (own)
                        draw.RectFilled(Rect.FromXYWH(row.min.x + row.Width * 0.42f, row.min.y, row.Width * 0.58f, row.Height), PrefabStyle.Fade(color, 22), 3.0f);
                }
                if (resolved.IsParameter(path, component, field))
                    draw.Icon(Icon.Star, new Vector2(row.min.x + 3.0f, row.min.y + 5.0f), 8.0f, PrefabStyle.Prefab);
                if (resolved.IsLocked(path, component, field))
                    draw.Icon(Icon.Lock, new Vector2(row.max.x - 20.0f, row.min.y + row.Height * 0.5f), 10.0f, Style.Color(StyleColor.TextDim));
                if (own)
                {
                    Vector2 c = new(row.max.x - 6.0f, row.min.y + row.Height * 0.5f);
                    Result hit;
                    using (Gui.Id(component + "|" + field))
                        hit = Gui.HitArea("##prefab_notch", Rect.FromCenterSize(c, new Vector2(12.0f, 14.0f)));
                    float r = hit.Hovered() ? 5.0f : 4.0f;
                    Color32 color = driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab;
                    draw.TriangleFilled(new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), new Vector2(c.x - r, c.y), color);
                    draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), color);
                    Gui.Tooltip(PrefabOverlay.ChainText(resolved, path, component, field) + "\nClick to revert");
                    if (hit.Clicked())
                    {
                        driver.RevertField(path, component, field);
                        return true;
                    }
                }
                if (!rightClicked)
                    return false;
                _view._fieldMenu = (path, component, field);
                _view._popupAt = Gui.MousePosition;
                _view._openFieldMenu = true;
                return true;
            }
        }
    }
}
