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
            if (!_openSwitch || _pendingPath is not string pending)
                return;
            _openSwitch = false;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved Prefab",
                Message = $"{Driver?.Name} has unsaved changes.",
                Detail = $"Save them before opening {AssetNames.DisplayName(pending)}?",
                YesLabel = "Save",
                NoLabel = "Cancel",
                AltLabel = "Discard",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Prefab, rect.Center, 28.0f, PrefabStyle.Prefab),
                Confirm = () =>
                {
                    Driver?.Apply();
                    Switch(pending);
                },
                Alt = () => Switch(pending),
            });
            _pendingPath = null;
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
        private const string PrefabPickerId = "prefab_pick";
        private const int ComponentTabs = 3;

        private static readonly string[] _tabNames = { "All", "Actor", "Parameters and Locks" };
        private static readonly Icon[] _tabIcons = { Icon.Cards, Icon.Info, Icon.Star };

        private readonly HashSet<string> _collapsed = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(PrefabResolvedActor Actor, int Depth, bool HasChildren)> _rows = new();
        private readonly Dictionary<string, FieldPrototype> _prototypes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DataPrototype> _dataPrototypes = new(StringComparer.Ordinal);
        private readonly TextBuffer _name = new(128);
        private readonly TextBuffer _search = new(64);
        private readonly EditorRows _decorator;
        private readonly ContextMenuHost _menu = new("##prefab_editor_menu");
        private readonly TagField _tags = new("##prefab_tags", TagFieldMode.Asset);
        private readonly ComponentPicker _componentPicker = new();
        private readonly PrefabPicker _prefabPicker = new(PrefabPickerId);
        private bool _pickRebase;
        private bool _openPrefabPicker;
        private Rect _addTab;
        private ListState _list;
        private string? _nameFor;
        private string? _nameSeen;
        private Vector2 _popupAt;
        private int _hookFrames;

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

        private sealed class DataPrototype
        {
            public required object Value { get; set; }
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
                        DrawTags(driver);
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
                PrefabResolvedActor? shown = driver?.Resolved.Find(Selected ?? string.Empty);
                List<SceneComponentAsset> components = shown is { Removed: false, Placeholder: PrefabPlaceholder.None } ? shown.Actor.Components : new List<SceneComponentAsset>();
                for (int i = 0; i < components.Count; i++)
                {
                    (string name, ComponentIcon icon, ComponentType? type) = Describe(components[i]);
                    tabs.Add(new SideTab(name, type is not null ? icon.Icon : Icon.Script, type is not null ? icon.Color : Style.Color(StyleColor.IconData)) { DividerBefore = i == 0 });
                }
                if (Tab >= tabs.Count)
                    Tab = 0;
                int tab = Tab;
                SideTab? add = shown is { Removed: false, Placeholder: PrefabPlaceholder.None } ? new SideTab("Add Component", Icon.Plus) : null;
                SideTabsResult result = SideTabs.Draw("##prefab_tabs", bodyHeight, TabEdge.Left, tabs, ref tab, add);
                Tab = tab;
                _addTab = result.TrailingRect;
                if (result.TrailingClicked)
                    _componentPicker.Open();
                if (driver is not null && shown is not null && result.RightClicked >= ComponentTabs && result.RightClicked - ComponentTabs < components.Count)
                    OpenComponentMenu(driver, shown.Path, components[result.RightClicked - ComponentTabs]);
                using (var right = Gui.ScrollArea("##prefab_right", new Vector2(RightWidth, bodyHeight), ScrollAreaFlags.Padded))
                {
                    if (right.IsOpen)
                    {
                        FillBackground();
                        DrawProperties(driver);
                        _menu.OnGUI();
                    }
                }
            }
            if (driver is not null && driver.Resolved.Find(Selected ?? string.Empty) is { } target)
                DrawComponentPicker(driver, target);
        }

        private static (string Name, ComponentIcon Icon, ComponentType? Type) Describe(SceneComponentAsset component)
        {
            string key = ComponentTypeKeys.Current(component.Type);
            ComponentType? type = ComponentCatalog.Types.FirstOrDefault(t => t.Key == key);
            return (type?.Name ?? key, type is not null ? ComponentIcons.Get(type.Type) : default, type);
        }

        private void OpenComponentMenu(PrefabEditorDriver driver, string path, SceneComponentAsset component) =>
            _menu.Open(new ContextMenuContext(PrefabEditorComponentMenu.Source,
                new object[] { new PrefabEditorComponentTarget(driver, path, component.Id, Describe(component).Type?.Type) }, driver));

        private void DrawComponentPicker(PrefabEditorDriver driver, PrefabResolvedActor actor)
        {
            List<object> present = new();
            foreach (SceneComponentAsset component in actor.Actor.Components)
                if (Describe(component).Type is { } type && Prototype(actor.Path, component, type.Type) is { } prototype)
                    present.Add(prototype.Serialized.Target);
            Vector2 position = new(_addTab.max.x + 2.0f, _addTab.min.y);
            if (_componentPicker.Draw(position, present) is not { } picked || picked.Type == typeof(Transform))
                return;
            JsonObject fields;
            try
            {
                fields = ReloadState.CaptureFields(Activator.CreateInstance(picked.Type)!);
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                fields = new JsonObject();
            }
            if (driver.AddComponent(actor.Path, picked.Key, fields) is null)
                Tab = ComponentTabs + actor.Actor.Components.Count;
        }

        private static void FillBackground()
        {
            Vector2 avail = Gui.AvailableSize;
            Gui.Draw.RectFilled(new Rect(new Vector2(-6.0f, -6.0f), new Vector2(avail.x + 6.0f, 100000.0f)), Style.Color(StyleColor.ToolbarBg));
        }

        // XG_UI_TEST_PREFAB_EDIT=<.xcf>[:select=<name>][:tab=<n>][:addprefab][:rebase][:addcomponent][:save]
        // (tabs: 0 All, 1 Actor, 2 Parameters and Locks, 3+ the selected actor's components)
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
                else if (part == "addprefab" || part == "rebase")
                {
                    _pickRebase = part == "rebase";
                    _openPrefabPicker = true;
                }
                else if (part == "addcomponent")
                    _componentPicker.Open();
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
                bool saveAs = ToggleButton.Draw(draw, "##save_as", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.File, null, "Save As...", null,
                    "Save the prefab as a new file and edit the copy", false, driver is not null && driver.Error is null, ToggleDot.None).Clicked();
                bool createVariant = ToggleButton.Draw(draw, "##variant", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Prefab, PrefabStyle.Variant,
                    "Create Variant", null, "Create a prefab based on this one that records only what it changes", false, driver is not null && !dirty, ToggleDot.None).Clicked();
                y += step;
                bool rebase = ToggleButton.Draw(draw, "##rebase", Rect.FromXYWH(1.0f, y, half - 2.0f, RowHeight), Icon.Branch, null, "Rebase...", null,
                    variant ? "Base this variant on another prefab" : "Only a variant has a base", false, variant, ToggleDot.None).Clicked();
                bool flatten = ToggleButton.Draw(draw, "##flatten", Rect.FromXYWH(half + 1.0f, y, half - 2.0f, RowHeight), Icon.Stack, null, "Flatten...", null,
                    "Bake the base and nested prefabs into this prefab (it stops following them)", false, driver is not null && (variant || driver.Draft.Instances.Count > 0), ToggleDot.None).Clicked();
                if (driver is null)
                    return;
                if (_openPrefabPicker)
                {
                    _openPrefabPicker = false;
                    _popupAt = new Vector2(1.0f, y + RowHeight + 2.0f);
                    OpenPrefabPicker(driver, _pickRebase);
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
                    OpenPrefabPicker(driver, false);
                }
                if (remove && selected is not null)
                {
                    if (restore)
                        driver.Restore(selected.Path);
                    else
                        driver.Remove(selected.Path);
                }
                if (saveAs)
                    PrefabCreate.SaveAs(driver);
                if (createVariant)
                    PrefabCreate.Variant(driver.Path);
                if (rebase)
                {
                    _popupAt = new Vector2(1.0f, y + RowHeight + 2.0f);
                    OpenPrefabPicker(driver, true);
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
                DrawPrefabPicker(driver);
            }
            Gui.Space(EditorStyle.BarGap);
        }

        private static string Find(PrefabEditorDriver driver, string id) =>
            driver.Resolved.Actors.FirstOrDefault(a => a.Path == id || a.Path.EndsWith("/" + id, StringComparison.OrdinalIgnoreCase))?.Path ?? id;

        // Add Prefab and Rebase pick through the shared picker; prefabs that would make a loop (or go too deep) are left
        // out with the reason in the hidden note's tooltip.
        private void OpenPrefabPicker(PrefabEditorDriver driver, bool rebase)
        {
            _pickRebase = rebase;
            if (rebase)
                _prefabPicker.Open(driver.RebaseBlockedReason, "rebase");
            else
                _prefabPicker.Open(driver.AddPrefabBlockedReason, "add");
        }

        private void DrawPrefabPicker(PrefabEditorDriver driver)
        {
            if (_prefabPicker.Draw(_popupAt) is not string guid)
                return;
            if (_pickRebase)
                driver.Rebase(guid);
            else if (Selected is not null && driver.AddPrefab(Selected, guid, out string id) is null)
                Selected = Find(driver, id);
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

        // The prefab's own tags (kept in its embedded meta), saved with the prefab.
        private void DrawTags(PrefabEditorDriver? driver)
        {
            if (driver is null || ProjectService.Assets is not { } assets)
                return;
            Gui.Space(EditorStyle.BarGap);
            using (Gui.Card("##prefab_tags_card", "Tags", Icon.Tag, null, Style.Color(StyleColor.Icon)))
                _tags.OnDraftGUI(assets.Tags, assets.Index, driver.Tags);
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
            Gui.PropertyLabel("Kind", driver.Draft.IsVariant ? "Variant" : "Prefab");
            if (driver.Draft.IsVariant)
                Gui.Tooltip($"Variant of {PrefabCache.NameOf(driver.Draft.Base)}");
            Gui.PropertyLabel("Actors", resolved.Live.Count().ToString());
            Gui.Tooltip($"{driver.Draft.Actors.Count} of its own, the rest from its base and nested prefabs");
            Gui.PropertyLabel("Nested", driver.Draft.Instances.Count.ToString());
            if (driver.Draft.Instances.Count > 0)
                Gui.Tooltip(string.Join("\n", driver.Draft.Instances.Select(n => PrefabCache.NameOf(n.Prefab))));
            if (driver.Draft.IsVariant)
                Gui.PropertyLabel("Overrides", driver.Draft.Overrides.Count.ToString());
            Gui.PropertyLabel("Parameters", driver.Draft.Parameters.Count.ToString());
            Gui.PropertyLabel("Locked", driver.Draft.Locked.Count.ToString());
            int instances = PrefabInstances.All.Count(i => i.Uses.Contains(driver.Guid));
            Gui.PropertyLabel("Instances", instances.ToString());
            Gui.Tooltip("Instances in the open scenes");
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
            if (Tab == 2)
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
                if (Tab == 0 || Tab >= ComponentTabs)
                    DrawComponents(driver, actor, Tab >= ComponentTabs ? Tab - ComponentTabs : -1);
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
            Gui.SetCursorX(Gui.CursorPosition.x + EditorRows.Lead);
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
            Span<float> v = stackalloc float[3];
            foreach ((string field, string label, float[] value, float speed) in rows)
            {
                if (isRoot && field == "position")
                {
                    Gui.SetCursorX(Gui.CursorPosition.x + EditorRows.Lead);
                    Gui.PropertyLabel("Position", "Set by each instance");
                    continue;
                }
                Vector2 at = Gui.CursorPosition;
                float width = Gui.AvailableSize.x;
                value.AsSpan(0, 3).CopyTo(v);
                Gui.TakeRowRightClick();
                Gui.SetCursorX(at.x + EditorRows.Lead);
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

        private void DrawComponents(PrefabEditorDriver driver, PrefabResolvedActor actor, int only)
        {
            Gui.Space(EditorStyle.BarGap);
            DrawLegend(driver);
            List<SceneComponentAsset> components = actor.Actor.Components;
            for (int i = 0; i < components.Count; i++)
            {
                if (only >= 0 && i != only)
                    continue;
                SceneComponentAsset component = components[i];
                (string name, ComponentIcon icon, ComponentType? type) = Describe(component);
                using (Gui.Id(component.Id))
                {
                    Gui.CardMenu("Component options");
                    if (actor.ComponentOrigins.TryGetValue(component.Id, out var origin) && origin.Layer != driver.OwnLayer && origin.Layer != PrefabLayer.Base)
                        Gui.CardBadge(PrefabStyle.NameOf(origin.Layer), PrefabStyle.Of(origin.Layer), $"From {PrefabStyle.NameOf(origin.Layer)} {PrefabCache.NameOf(origin.Prefab)}");
                    using var card = Gui.Card("##prefab_component", name, type is not null ? icon.Icon : Icon.Script, type is not null ? icon.Texture : null,
                        type is not null ? icon.Color : Style.Color(StyleColor.IconData));
                    if (Gui.TakeCardRightClick() || Gui.TakeCardMenu())
                        OpenComponentMenu(driver, actor.Path, component);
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
                        if (component.Data.Count > 0)
                            DrawData(driver, actor.Path, component, prototype.Serialized.Target);
                    }
                }
                Gui.Space(2.0f);
            }
        }

        // The marks before each field: ◆ set by this prefab (click reverts), ☆ Parameter, the padlock Locked.
        private static void DrawLegend(PrefabEditorDriver driver)
        {
            float width = MathF.Max(Gui.AvailableSize.x, 120.0f);
            using var canvas = Gui.Canvas("##prefab_legend", new Vector2(width, 18.0f));
            Painter draw = canvas.Draw;
            Color32 dim = Style.Color(StyleColor.TextDim);
            Color32 own = driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab;
            float x = 4.0f;
            float cy = 9.0f;
            void Item(Action<Vector2> mark, string text)
            {
                mark(new Vector2(x + 5.0f, cy));
                draw.Text(new Vector2(x + 13.0f, MathF.Round(cy - Gui.MeasureText(text).y * 0.5f)), dim, text);
                x += 13.0f + Gui.MeasureText(text).x + 12.0f;
            }
            Item(c =>
            {
                draw.TriangleFilled(new Vector2(c.x, c.y - 4.0f), new Vector2(c.x + 4.0f, c.y), new Vector2(c.x - 4.0f, c.y), own);
                draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y), new Vector2(c.x + 4.0f, c.y), new Vector2(c.x, c.y + 4.0f), own);
            }, driver.Draft.IsVariant ? "Set in this variant" : "Set here");
            Item(c => draw.Icon(Icon.Star, c, 11.0f, PrefabStyle.Prefab), "Parameter");
            Item(c => draw.Icon(Icon.Lock, c, 11.0f, Style.Color(StyleColor.IconWarning)), "Locked for instances");
            if (Gui.HitArea("##legend_hit", Rect.FromXYWH(0.0f, 0.0f, width, 18.0f)).Hovered())
                Gui.Tooltip("Click a row's diamond to revert its value; click its star or padlock to toggle Parameter or Locked; right-click a row for its menu");
        }

        private void DrawData(PrefabEditorDriver driver, string path, SceneComponentAsset component, object prototype)
        {
            if (DataSetAccess.Of(prototype) is not { } set)
                return;
            int count = Math.Min(set.Count, component.Data.Count);
            for (int i = 0; i < count; i++)
            {
                if (Data(path, component, i, set.DataType(i)) is not { } data)
                    continue;
                _decorator.BeginData(i);
                IComponentDataEditor? editor = ComponentEditors.DataEditor(set.DataType(i));
                using (Gui.Id(1000 + i))
                {
                    if (editor is not null)
                        data.Value = editor.OnGUI(default, data.Value);
                    else
                    {
                        using (Gui.Font(FontStyle.Bold))
                            Gui.Label(SerializedProperty.Nicify(set.DataType(i).Name));
                        EditorGUI.ObjectFields(new SerializedObject(data.Value));
                    }
                }
                _decorator.EndData();
                JsonObject captured = ReloadState.CaptureFields(data.Value);
                foreach ((string field, JsonNode? value) in captured)
                    if (!JsonNode.DeepEquals(data.Fields[field], value))
                        driver.SetField(path, component.Id, $"data[{i}].{field}", value?.DeepClone());
                data.Fields = captured;
            }
        }

        private DataPrototype? Data(string path, SceneComponentAsset component, int index, Type type)
        {
            string key = $"{path}|{component.Id}|{index}|{type.FullName}";
            string stored = component.Data[index].ToJsonString();
            if (_dataPrototypes.TryGetValue(key, out DataPrototype? cached) && cached.Stored == stored)
                return cached;
            object value;
            try
            {
                value = Activator.CreateInstance(type)!;
            }
            catch (Exception e) when (e is MissingMethodException or TargetInvocationException or MemberAccessException)
            {
                return null;
            }
            ReloadState.ApplyFields(value, component.Data[index]);
            DataPrototype prototype = new() { Value = value, Stored = stored, Fields = ReloadState.CaptureFields(value) };
            _dataPrototypes[key] = prototype;
            return prototype;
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

        // Field rows in the Prefab Editor. Before the label: the layer strip and a ◆ on values this prefab overrides (a
        // variant's or a nested prefab's; click reverts). At the end of the label column: Parameter (star) and Locked
        // toggles, shown while the row is hovered or when on. Right-click opens the standard field menu.
        private sealed class EditorRows : IPropertyRowDecorator
        {
            private const float ToggleSize = 14.0f;
            private const float ToggleStep = 17.0f;

            // The mark column before a row's label: the override ◆, then the Parameter ☆ and Locked toggles.
            public const float Lead = PrefabOverlay.MarkWidth + ToggleStep * 2.0f + 2.0f;

            private readonly PrefabEditorView _view;
            private PrefabEditorDriver? _driver;
            private string _path = string.Empty;
            private string _component = string.Empty;
            private string _prefix = string.Empty;

            public EditorRows(PrefabEditorView view) => _view = view;

            public void Begin(PrefabEditorDriver driver, string path, string component)
            {
                _driver = driver;
                _path = path;
                _component = component;
                _prefix = string.Empty;
            }

            public void BeginData(int index) => _prefix = $"data[{index}].";

            public void EndData() => _prefix = string.Empty;

            public float LabelIndent(SerializedProperty property) => Lead;

            public float FieldIndent(string field) => Lead;

            public bool Decorate(SerializedProperty property, Rect row, bool rightClicked)
            {
                if (_driver is null)
                    return false;
                string path = property.PropertyPath;
                int cut = path.IndexOfAny(new[] { '.', '[' });
                return Mark(_driver, _path, _component, _prefix + (cut > 0 ? path[..cut] : path), row, rightClicked);
            }

            public bool DecorateField(string field, Rect row, bool rightClicked) =>
                _driver is not null && Mark(_driver, _path, _component, _prefix + field, row, rightClicked);

            public bool Mark(PrefabEditorDriver driver, string path, string component, string field, Rect row, bool rightClicked)
            {
                PrefabResolved resolved = driver.Resolved;
                bool own = driver.Overrides(path, component, field);
                PrefabLayer? layer = resolved.LayerOf(path, component, field);
                Painter draw = Gui.Draw;
                float lineHeight = MathF.Min(row.Height, 22.0f);
                Color32 ownColor = driver.Draft.IsVariant ? PrefabStyle.Variant : PrefabStyle.Prefab;
                if (own || layer is PrefabLayer.Variant or PrefabLayer.Nested)
                {
                    Color32 color = own ? ownColor : PrefabStyle.Of(layer!.Value);
                    draw.RectFilled(Rect.FromXYWH(row.min.x, row.min.y + 1.0f, 2.0f, row.Height - 2.0f), color);
                    if (own)
                        draw.RectFilled(Rect.FromXYWH(row.min.x + row.Width * 0.42f, row.min.y, row.Width * 0.58f, row.Height), PrefabStyle.Fade(color, 22), 3.0f);
                }
                using var id = Gui.Id(component + "|" + field);
                if (own)
                {
                    Vector2 c = new(row.min.x + 9.0f, row.min.y + lineHeight * 0.5f);
                    Result hit = Gui.HitArea("##prefab_notch", Rect.FromXYWH(row.min.x - 1.0f, row.min.y, PrefabOverlay.MarkWidth, lineHeight));
                    float r = hit.Hovered() ? 5.0f : 4.0f;
                    draw.TriangleFilled(new Vector2(c.x, c.y - r), new Vector2(c.x + r, c.y), new Vector2(c.x - r, c.y), ownColor);
                    draw.TriangleFilled(new Vector2(c.x - r, c.y), new Vector2(c.x + r, c.y), new Vector2(c.x, c.y + r), ownColor);
                    Gui.Tooltip(PrefabOverlay.ChainText(resolved, path, component, field) + "\nClick to revert; right-click for more");
                    if (hit.Clicked())
                    {
                        driver.RevertField(path, component, field);
                        return true;
                    }
                }
                bool parameter = resolved.IsParameter(path, component, field);
                bool locked = resolved.IsLocked(path, component, field);
                bool ownParameter = driver.IsParameter(path, component, field);
                bool ownLocked = driver.IsLocked(path, component, field);
                Vector2 mouse = Gui.MousePosition;
                bool hovered = mouse.x >= row.min.x && mouse.x < row.max.x && mouse.y >= row.min.y && mouse.y < row.min.y + lineHeight;
                float cy = row.min.y + lineHeight * 0.5f;
                float toggleX = row.min.x + PrefabOverlay.MarkWidth + ToggleStep * 0.5f;
                if (Toggle("##prefab_param", new Vector2(toggleX, cy), Icon.Star, parameter, ownParameter || !parameter, hovered, PrefabStyle.Prefab,
                    parameter ? (ownParameter ? "A parameter: instances show it first (click to stop)" : "A parameter of a base prefab") : "Make it a parameter: instances show it first"))
                    driver.SetParameter(path, component, field, !ownParameter);
                if (Toggle("##prefab_lock", new Vector2(toggleX + ToggleStep, cy), locked ? Icon.Lock : Icon.Unlock, locked, ownLocked || !locked, hovered, Style.Color(StyleColor.IconWarning),
                    locked ? (ownLocked ? "Locked: instances and variants can't change it (click to unlock)" : "Locked by a base prefab") : "Lock it: instances and variants can't change it"))
                    driver.SetLocked(path, component, field, !ownLocked);
                if (!rightClicked)
                    return false;
                _view._menu.Open(new ContextMenuContext(PrefabEditorFieldMenu.Source, new object[] { new PrefabEditorFieldTarget(driver, path, component, field) }, driver));
                return true;
            }

            private static bool Toggle(string id, Vector2 center, Icon icon, bool on, bool enabled, bool rowHovered, Color32 onColor, string tooltip)
            {
                Rect rect = Rect.FromCenterSize(center, new Vector2(ToggleSize + 2.0f, ToggleSize + 4.0f));
                Result hit = Gui.HitArea(id, rect);
                Painter draw = Gui.Draw;
                if (hit.Hovered() && enabled)
                    draw.RectFilled(rect, Style.Color(StyleColor.ButtonHover), 2.0f);
                Color32 color = on ? onColor : PrefabStyle.Fade(Style.Color(StyleColor.TextDim), rowHovered || hit.Hovered() ? (byte)230 : (byte)90);
                draw.Icon(icon, center, on ? 11.0f : 10.0f, enabled ? color : PrefabStyle.Fade(color, 110));
                Gui.Tooltip(tooltip);
                return enabled && hit.Clicked();
            }
        }
    }
}
