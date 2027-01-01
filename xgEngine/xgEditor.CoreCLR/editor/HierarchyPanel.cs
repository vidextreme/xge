// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.imui;
using xg.math;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Editor Hierarchy: the engine's actor tree (every module's actors, read through ActorTree), with expand/collapse,
    // selection and a name search that shows matches as a flat list. Roots are grouped under a header per loaded scene
    // (its members; amber dot while unsaved), then "Not saved (runtime)" for actors no scene owns (script and test
    // actors). Scenes hold editor-only groups (SceneGroup) that group actors and other groups, at the scene root or
    // attached to an actor (holding some of its children). State columns on
    // the right (lock, then visibility; more can be added to _columns) are pinned while the name column clips and
    // scrolls sideways. A hidden or locked scene, group or actor overrides its descendants, which keep their own state
    // (shown subdued). Layers, traits and the filter by them are in HierarchyLabels.cs. The + button and right-click open the scene menu (SceneContextMenu, VisibilityContextMenu).
    [PanelTool("Hierarchy", Icon = "Hierarchy", Unique = true, Priority = 10, Tooltip = "Actor tree of the scene")]
    public sealed partial class HierarchyPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 20.0f;
        // Where XG_ImUIBeginTreeRow puts the row's draw origin: after a 4 px margin, the depth indent and the 16 px arrow.
        private const float TreeArrowOffset = 20.0f;
        private const float TreeIndent = 14.0f;
        private const float CellWidth = 22.0f;
        private const float HeaderHeight = 20.0f;
        private const float ScrollBarHeight = 12.0f;
        private const float FooterHeight = 22.0f;
        // Tree lines start at this depth (scene headers and their direct rows draw none).
        private const int FirstLineDepth = 2;
        private const int MaxLineDepth = 63;

        private const string RuntimeKey = "runtime";

        private enum RowKind
        {
            Actor,
            Group,
            Scene,
            // A removed prefab actor: Id = the instance root, Key = the actor's path in the instance.
            Ghost,
        }

        private struct Row
        {
            public RowKind Kind;
            public ulong Id;
            public int Depth;
            public bool HasChildren;
            // A header row: a scene (Scene set) or the runtime group.
            public EditorScene? Scene;
            public string? Key;
            public SceneGroup? Group;
            // Hidden or locked by an ancestor, group or the scene (the row's own flag not included).
            public bool ParentHidden;
            public bool ParentLocked;
            // Index of the last visible row under this one (itself when it has none shown).
            public int LastDescendant;
            // No later sibling (its parent's tree line ends at this row), and the levels whose lines pass through it.
            public bool LastSibling;
            public ulong Guides;
        }

        // A state column on the right of every row: drawn into its cell, which also owns the click.
        private sealed class Column
        {
            public required Icon Icon;
            public required string Tooltip;
            public required bool IsLock;
            public float Width = CellWidth;
        }

        private readonly List<Row> _rows = new();
        private readonly List<ActorID> _roots = new();
        private readonly List<List<ActorID>> _childLists = new();
        private readonly HashSet<ulong> _expanded = new();
        private readonly HashSet<string> _collapsedScenes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _collapsedGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly ContextMenuHost _contextMenu = new("hierarchy_context");
        private readonly IconPicker _iconPicker = new("hierarchy_icons");
        private readonly int[] _chain = new int[MaxLineDepth + 2];
        private readonly HashSet<ulong> _belowActors = new();
        private readonly HashSet<string> _belowGroups = new();
        private readonly HashSet<string> _belowScenes = new();
        private readonly TextBuffer _search = new(128);
        private readonly Column[] _columns =
        {
            new() { Icon = Icon.Lock, Tooltip = "Locked: selectable and browsable, but nothing edits it", IsLock = true },
            new() { Icon = Icon.Eye, Tooltip = "Visible in the Scene view (the game always draws it)", IsLock = false },
        };
        private ListState _list;
        private ulong _selected;
        private ulong _revealed;
        private int _pingVersion;
        private bool _pingScroll;
        // What the rows were built from (RowVersion), and set when a fold changes or the next rows must be rebuilt.
        private int _rowVersion;
        private bool _rowsStale = true;
        // The actors that hold groups, per scene, while the rows are built.
        private readonly HashSet<ulong> _groupOwners = new();

        public System.Text.Json.Nodes.JsonObject? SaveState()
        {
            System.Text.Json.Nodes.JsonObject state = new()
            {
                ["collapsedScenes"] = LayoutState.Array(_collapsedScenes),
                ["collapsedGroups"] = LayoutState.Array(_collapsedGroups),
                ["showRemoved"] = _showRemoved,
                ["overriddenOnly"] = _overriddenOnly,
            };
            SaveLabelState(state);
            return state;
        }

        public void LoadState(System.Text.Json.Nodes.JsonObject state)
        {
            foreach (string scene in LayoutState.Texts(state, "collapsedScenes"))
                _rowsStale |= _collapsedScenes.Add(scene);
            foreach (string group in LayoutState.Texts(state, "collapsedGroups"))
                _rowsStale |= _collapsedGroups.Add(group);
            _showRemoved = state["showRemoved"]?.GetValue<bool>() ?? true;
            _overriddenOnly = state["overriddenOnly"]?.GetValue<bool>() ?? false;
            LoadLabelState(state);
            _rowsStale = true;
        }

        private bool _showRemoved = true;
        private bool _overriddenOnly;
        private bool _openPrefabFilter;
        private Vector2 _prefabFilterAt;

        // The search the rows use: the typed text, else "@overrides" while Overridden Only is on.
        private string ActiveSearch => _search.Text.Length > 0 ? _search.Text : _overriddenOnly ? "@overrides" : string.Empty;
        private bool _expandAll;
        private string? _selectName;
        private string? _laterName;
        private int _laterFrames;
        private int _contextHookFrames;
        private static string? _pendingScene;
        // The selected scene (GUID) while no actor or group is selected; one of them is selected while a scene is open.
        private string? _selectedScene;
        // Where a Shift+click range starts: the last row clicked without Shift (an ActorID or a GroupRef).
        private object? _anchor;
        private int _hoveredRow = -1;
        private float _listWidth;
        private float _nameWidth;
        private float _maxExtent;
        private float _scrollX;
        // Height of everything under the list (scroll bar, footer and the spacing between them), from the last frame.
        private float _belowList = FooterHeight;

        public override string Title => "Hierarchy";

        public int InstanceIndex { get; set; }

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;
        public override string? MenuPath => "General/Hierarchy";
        public override DockSlot Slot => DockSlot.Left;
        public override Icon PanelIcon => Icon.Hierarchy;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public ActorID Selected => Selection.ActiveActor;

        private float ColumnsWidth => _columns.Sum(c => c.Width);

        // Makes the actor the whole selection (InvalidID clears it). The editor selection lives in Selection, which also
        // raises the select/deselect events.
        public void Select(ActorID actor)
        {
            if (actor == ActorID.InvalidID)
                Selection.Clear();
            else
                Selection.Set(actor);
            _selected = Selection.ActiveActor;
        }

        // Expands every actor with children on the next frame (used by the XG_UI_TEST_FOCUS=hierarchy hook).
        public void ExpandAll() => _expandAll = true;

        // Selects the first actor with this name on the next frame (used by the XG_UI_TEST_FOCUS=hierarchy hook).
        public void SelectByName(string name) => _selectName = name;

        // Selects the first actor with this name ("@scene": the active scene) after delayFrames frames (test hook).
        public void SelectByNameLater(string name, int delayFrames)
        {
            _laterName = name;
            _laterFrames = Math.Max(delayFrames, 0);
        }

        protected override void OnGUI()
        {
            if (_laterName is not null && _laterFrames-- <= 0)
            {
                _selectName = _laterName;
                _laterName = null;
            }
            _selected = Selection.ActiveActor;
            if (_pendingScene is not null)
            {
                _selectedScene = _pendingScene;
                _pendingScene = null;
            }
            SyncScene();
            if (_selected != 0 && _selected != _revealed)
                Reveal(new ActorID(_selected));
            if (ActorPing.Version != _pingVersion)
            {
                _pingVersion = ActorPing.Version;
                if (ActorPing.IsActive)
                {
                    foreach (ActorID pinged in ActorPing.Actors)
                        RevealPath(pinged);
                    _pingScroll = true;
                }
            }
            DrawToolbar();
            DrawPrefabFilter();

            UpdateRows();
            UpdateDrag();
            DrawFilterLine();
            DrawHeader();
            DrawTree();
            UpdateAssetDrop();
            DrawDragGhost();
            float listBottom = Gui.ItemRect.max.y;
            DrawScrollBar();
            DrawFooter();
            _belowList = Gui.ItemRect.max.y - listBottom;
            SyncScene();
            ++_contextHookFrames;
            if (_contextHookFrames == 160 && Environment.GetEnvironmentVariable("XG_UI_TEST_HIERARCHY_SEARCH") is { Length: > 0 } searchHook)
                _search.Text = searchHook;
            if (_contextHookFrames == 150 && Environment.GetEnvironmentVariable("XG_UI_TEST_HIERARCHY_CONTEXT") is { Length: > 0 } hook)
                OpenContextHook(hook);
            if (_contextHookFrames == 170 && IconPicker.ParseHook() is { Target: "hierarchy" } iconHook)
                OpenIconHook(iconHook.Search, iconHook.Pick);
            _contextMenu.OnGUI();
            _iconPicker.OnGUI();
            DrawLabelMenus();
        }

        // Opens the icon picker for an actor (the whole selection when the actor is part of it) at the mouse cursor, or
        // at position (the panel's draw space).
        public void OpenIconPicker(ActorID actor, Vector2? position = null)
        {
            if (!EditorIcons.CanEdit(actor))
                return;
            ActorID[] targets = Selection.Contains(actor) ? Selection.Actors.ToArray() : new[] { actor };
            _iconPicker.Open(ActorEditorState.GetIcon(actor), Icon.Actor, icon => EditorIcons.SetActors(targets, icon), position);
        }

        public void OpenIconPicker(EditorScene scene, SceneGroup group, Vector2? position = null)
        {
            if (SceneManager.IsGroupLocked(scene, group.Id))
                return;
            _iconPicker.Open(group.Icon, Icon.Group, icon => EditorIcons.SetGroup(scene, group, icon), position);
        }

        // Test hook (XG_UI_TEST_ICON_PICKER=hierarchy[:search=<text>][:pick=<name>]): opens the picker for the selected
        // actor, else the selected group, at a fixed spot.
        private void OpenIconHook(string? search, string? pick)
        {
            Vector2 position = new(60.0f, 120.0f);
            if (Selection.ActiveActor is { } actor && actor.Value != 0)
                OpenIconPicker(actor, position);
            else if (SceneManager.SelectedGroup is { } target)
                OpenIconPicker(target.Scene, target.Group, position);
            else
            {
                Debug.LogWarning("[Debug] Icon picker hook: nothing selected in the Hierarchy");
                return;
            }
            _iconPicker.Hook(search, pick);
            Debug.Log("[Debug] Icon picker opened from the Hierarchy");
        }

        private void DrawToolbar()
        {
            using (Gui.Toolbar())
            {
                Gui.SearchField("##hierarchy_search", _search, 0.0f);
                if (ActorEditorState.ShowHidden)
                    DrawShownChip();
                DrawLabelButtons();
                if (Gui.IconButton("##hierarchy_prefab", Icon.Prefab, 22.0f, _overriddenOnly || !_showRemoved ? Style.Color(StyleColor.Accent) : PrefabStyle.Prefab))
                {
                    _openPrefabFilter = true;
                    _prefabFilterAt = Gui.ItemRect.min + new Vector2(0.0f, 24.0f);
                }
                Gui.Tooltip(_overriddenOnly ? "Prefab view: only actors with overrides" : "Prefab view: removed actors, overrides only");
                if (Gui.IconButton("##hierarchy_group", Icon.Group, 22.0f, HierarchyStyle.GroupIcon))
                    NewGroup();
                Gui.Tooltip("Add a group to the active scene (inside the selected group)");
                if (Gui.IconButton("##hierarchy_add", Icon.Plus, 22.0f, Style.Color(StyleColor.Text)))
                    _contextMenu.Open(new ContextMenuContext(SceneContextMenu.BackgroundSource, Array.Empty<object>(), this));
                Gui.Tooltip("Add actors to the scene");
            }
        }

        // The prefab view flyout: Show Removed Actors (ghost rows) and Overridden Only (a flat list of actors with overrides).
        private void DrawPrefabFilter()
        {
            if (_openPrefabFilter)
            {
                _openPrefabFilter = false;
                Gui.OpenPopup("##hierarchy_prefab_filter");
            }
            using var popup = Gui.Popup("##hierarchy_prefab_filter", _prefabFilterAt, new Vector2(200.0f, 0.0f), 4.0f);
            if (!popup.IsOpen)
                return;
            using var canvas = Gui.Canvas("##prefab_filter_rows", new Vector2(192.0f, 48.0f));
            Painter draw = canvas.Draw;
            if (ToggleButton.Draw(draw, "##show_removed", Rect.FromXYWH(0.0f, 0.0f, 192.0f, 22.0f), Icon.Prefab, PrefabStyle.Removed, "Show Removed Actors", null,
                "Removed prefab actors show as struck-through rows under their parent (right-click to restore)", _showRemoved, true, ToggleDot.Check).Clicked())
                _showRemoved = !_showRemoved;
            if (ToggleButton.Draw(draw, "##overridden_only", Rect.FromXYWH(0.0f, 26.0f, 192.0f, 22.0f), Icon.Filter, PrefabStyle.Instance, "Overridden Only", null,
                "List only actors with prefab overrides (same as searching @overrides)", _overriddenOnly, true, ToggleDot.Check).Clicked())
                _overriddenOnly = !_overriddenOnly;
        }

        // The amber "hidden shown" chip while Show Hidden Actors is on.
        private static void DrawShownChip()
        {
            const string text = "hidden shown";
            float width = Gui.MeasureText(text).x + 30.0f;
            using var canvas = Gui.Canvas("##hidden_chip", new Vector2(width, 22.0f));
            Painter draw = canvas.Draw;
            Rect chip = Rect.FromXYWH(0.0f, 3.0f, width, 16.0f);
            draw.RectFilled(chip, new Color32(224, 168, 60, 46), 8.0f);
            Color32 amber = Style.Color(StyleColor.IconWarning);
            draw.Icon(Icon.Eye, new Vector2(11.0f, chip.Center.y), 11.0f, amber);
            draw.Text(new Vector2(20.0f, MathF.Round(chip.Center.y - Gui.MeasureText("A").y * 0.5f)), amber, text);
            Gui.Tooltip("Show Hidden Actors is on (Tools > Scene > Visibility): the Scene view draws hidden actors");
        }

        // Keeps one thing selected: an actor or group makes its scene the active one; with neither (nothing picked yet, or
        // the selected one is gone) the active scene is selected.
        private void SyncScene()
        {
            if (Selection.Actors.Count > 0 || Selection.Groups.Count > 0)
            {
                _selectedScene = null;
                SceneManager.SyncSelection();
                return;
            }
            if (Selection.ActiveObject is SceneRef selected)
                _selectedScene = selected.Scene;
            if (_selectedScene is null || SceneManager.Scenes.All(s => s.Guid != _selectedScene))
                _selectedScene = SceneManager.Active?.Guid;
        }

        private void SelectScene(EditorScene scene)
        {
            Selection.Set(SceneManager.RefOf(scene));
            _selected = 0;
            _anchor = null;
            _selectedScene = scene.Guid;
            SceneManager.SetActive(scene);
        }

        private void NewGroup()
        {
            EditorScene? scene = SceneManager.Active;
            SceneGroup? parent = null;
            if (SceneManager.SelectedGroup is { } selected)
            {
                scene = selected.Scene;
                parent = selected.Group;
            }
            if (scene is not null)
                VisibilityContextMenu.PromptGroup(scene, parent, created => Selection.Set(SceneManager.RefOf(scene, created)));
        }

        // Test hook (XG_UI_TEST_HIERARCHY_CONTEXT=<actor name>|group:<name>|scene:<name>|background|rename:<actor name>, ":bottom" opens
        // the menu below the window's bottom edge, so it must move up): opens the scene menu at a
        // fixed spot, or the Rename dialog for an actor.
        private void OpenContextHook(string target)
        {
            float y = 120.0f;
            if (target.EndsWith(":bottom", StringComparison.Ordinal))
            {
                target = target[..^":bottom".Length];
                y = 2000.0f;
            }
            if (target.StartsWith("rename:", StringComparison.Ordinal))
            {
                foreach (Row row in _rows)
                    if (row.Kind == RowKind.Actor && ActorTree.GetName(new ActorID(row.Id)) == target[7..])
                        SceneContextMenu.RenameActor(new ActorID(row.Id));
                return;
            }
            if (target.StartsWith("group:", StringComparison.Ordinal) && FindGroup(target[6..]) is { } hooked)
            {
                _contextMenu.Open(new ContextMenuContext(VisibilityContextMenu.GroupSource, new object[] { hooked.Group, hooked.Scene }, this), new Vector2(60.0f, y));
                return;
            }
            if (target.StartsWith("scene:", StringComparison.Ordinal) && SceneManager.Scenes.FirstOrDefault(s => s.Name == target[6..]) is { } hookedScene)
            {
                _contextMenu.Open(new ContextMenuContext(SceneContextMenu.BackgroundSource, new object[] { hookedScene }, this), new Vector2(60.0f, y));
                return;
            }
            ActorID? actor = null;
            foreach (Row row in _rows)
                if (row.Kind == RowKind.Actor && ActorTree.GetName(new ActorID(row.Id)) == target)
                    actor = new ActorID(row.Id);
            object[] targets = actor is { } found ? new object[] { found } : Array.Empty<object>();
            _contextMenu.Open(new ContextMenuContext(actor is null ? SceneContextMenu.BackgroundSource : SceneContextMenu.ItemSource, targets, this), new Vector2(60.0f, y));
        }

        // Test hook (XG_UI_TEST_HIERARCHY_STATE=hide:<actor>,lock:<actor>,select:<actor>,showhidden,group:<group>=<actor>,
        // groupunder:<actor>=<group>,ingroup:<group>=<actor>,drag|dragshow:<item>[+<item>]=<into|before|after>:<target>,
        // order:<actor|group|scene>,moveup|movedown:<actor|group>,ref:<actor>=<component type>.<field>,note:<group>=<text (\n = line break)>,
        // hidegroup:<group>,lockgroup:<group>,selectgroup:<group>,lockscene,hidescene,create:<name>,removeactor:<actor>,
        // removegroup:<group>,converttoprefab:<Assets/...xcf>=<actor>[+<actor>] (writes the file),convertdialog:<actor>[+<actor>] (opens Convert to Prefab),removecomponent:<actor>=<type name>,movecomponent:<actor>=<type name>:<index>,icon:<actor>=<icon name or path>,save), applied in order 120 frames
        // after start (SceneManager.Update); '|' starts a stage that runs 120 frames after the previous one. save writes the
        // active scene, so restore it. Also copy, paste, pastein, duplicate (as the ribbon and the menu do, on the selection)
        // and tree (logs the scenes' groups and actors).
        public static void StateHook(string spec)
        {
            foreach (string raw in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = raw.IndexOf(':');
                string verb = colon < 0 ? raw : raw[..colon];
                string arg = colon < 0 ? string.Empty : raw[(colon + 1)..];
                EditorScene? active = SceneManager.Active;
                switch (verb)
                {
                    case "hide" when FindActor(arg) is { } hidden:
                        ActorEditorState.SetHidden(new[] { hidden }, true);
                        break;
                    case "inactive" or "active" when FindActor(arg) is { } toggled:
                        ComponentsInspectorTool.SetActive(toggled, verb == "active");
                        break;
                    case "lock" when FindActor(arg) is { } locked:
                        ActorEditorState.SetLocked(new[] { locked }, true);
                        break;
                    case "select" when FindActor(arg) is { } chosen:
                        Selection.Set(chosen);
                        SceneManager.SyncSelection();
                        break;
                    case "showhidden":
                        ActorEditorState.ShowHidden = true;
                        break;
                    case "group" when arg.Split('=') is [var groupName, var actorName]:
                    {
                        ActorID? root = FindActor(actorName);
                        EditorScene? scene = root is { } r ? SceneManager.SceneOf(r) ?? active : active;
                        if (scene is null)
                            break;
                        SceneGroup? group = scene.Groups.FirstOrDefault(f => f.Name == groupName) ?? SceneManager.CreateGroup(scene, null, groupName);
                        if (group is not null && root is { } moved)
                            SceneManager.MoveToGroup(moved, group.Id);
                        break;
                    }
                    case "groupunder" when arg.Split('=') is [var ownerActor, var underName] && FindActor(ownerActor) is { } groupOwner
                        && SceneManager.SceneOf(groupOwner) is { } ownerScene:
                    {
                        SceneGroup? made = SceneManager.CreateGroup(ownerScene, null, underName, groupOwner);
                        Debug.Log($"[Debug] Hierarchy group {underName} under {ownerActor}: {(made is null ? "refused" : "created")}");
                        break;
                    }
                    case "ingroup" when arg.Split('=') is [var intoName, var memberName] && FindGroup(intoName) is { } into && FindActor(memberName) is { } member:
                    {
                        bool moved = SceneManager.MoveToGroup(member, into.Group.Id);
                        string parentName = ActorTree.GetParent(member) is { } mp && mp.Value != 0 ? ActorTree.GetName(mp) : "none";
                        Debug.Log($"[Debug] Hierarchy moved {memberName} into group {intoName}: {(moved ? "done" : "refused")}, parent {parentName}");
                        break;
                    }
                    case "drag":
                        DragHook(arg, false);
                        break;
                    case "convertdialog":
                    {
                        List<ActorID> picked = arg.Split('+').Select(FindActor).OfType<ActorID>().ToList();
                        if (picked.Count > 0)
                            PrefabCreate.FromActors(PrefabCreate.ConvertTargets(picked.Cast<object>(), picked[^1]),
                                ImUI.RegisteredPanels.OfType<NavigatorPanel>().FirstOrDefault()?.Folder ?? AssetIndex.RootFolder);
                        if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOLDER_FIELD") is { Length: > 0 } folderHook)
                            SaveAsDialog.Folder.OpenLater(30, folderHook is "newfolder" or "create", folderHook == "create");
                        Debug.Log($"[Debug] Hierarchy convert dialog: {picked.Count} actor(s)");
                        break;
                    }
                    case "converttoprefab" when arg.Split('=', 2) is [var prefabPath, var prefabActors]:
                    {
                        List<ActorID> picked = prefabActors.Split('+').Select(FindActor).OfType<ActorID>().ToList();
                        List<ActorID> targets = picked.Count > 0 ? PrefabCreate.ConvertTargets(picked.Cast<object>(), picked[^1]) : picked;
                        string? why = PrefabCreate.FromActorsBlockedReason(targets);
                        string? written = why is null ? PrefabCreate.WriteFromActors(targets, prefabPath) : null;
                        Debug.Log($"[Debug] Hierarchy convert to prefab {prefabPath}: {targets.Count} actor(s), {written ?? why ?? "failed"}");
                        break;
                    }
                    case "note" when arg.Split('=', 2) is [var noteGroup, var noteText] && FindGroup(noteGroup) is { } noted:
                        Debug.Log($"[Debug] Hierarchy note {noteGroup}: {(SceneManager.SetGroupNote(noted.Scene, noted.Group, noteText.Replace("\\n", "\n")) ? "set" : "refused")}");
                        break;
                    case "ref" when arg.Split('=') is [var refActor, var refPath] && refPath.Split('.') is [var refType, var refField] && FindActor(refActor) is { } holder:
                    {
                        List<object> held = new();
                        ActorTree.GetComponents(holder, held);
                        object? owner = held.FirstOrDefault(c => c.GetType().Name == refType);
                        object? reference = owner?.GetType().GetField(refField)?.GetValue(owner);
                        object? resolved = reference?.GetType().GetProperty("Value")?.GetValue(reference);
                        Debug.Log($"[Debug] Hierarchy ref {refActor}.{refPath}: {reference?.ToString() ?? "missing"}, resolves to {resolved?.GetType().Name ?? "nothing"}");
                        break;
                    }
                    case "dragshow":
                        DragHook(arg, true);
                        break;
                    case "order":
                        OrderHook(arg);
                        break;
                    case "moveup" or "movedown" when FindActor(arg) is { } shifted && SceneManager.SceneOf(shifted) is { } shiftScene:
                        Debug.Log($"[Debug] Hierarchy {verb} {arg}: {(SceneManager.MoveOrder(shiftScene, shifted, verb == "moveup" ? -1 : 1) ? "done" : "refused")}");
                        break;
                    case "moveup" or "movedown" when FindGroup(arg) is { } shiftedGroup:
                        Debug.Log($"[Debug] Hierarchy {verb} {arg}: {(SceneManager.MoveOrder(shiftedGroup.Scene, shiftedGroup.Group, verb == "moveup" ? -1 : 1) ? "done" : "refused")}");
                        break;
                    case "hidegroup" when FindGroup(arg) is { } hide:
                        SceneManager.SetGroupHidden(hide.Scene, hide.Group, true);
                        break;
                    case "lockgroup" when FindGroup(arg) is { } lockGroup:
                        SceneManager.SetGroupLocked(lockGroup.Scene, lockGroup.Group, true);
                        break;
                    case "loadscene" when arg.Length > 0:
                        SceneManager.LoadAdditive(arg);
                        break;
                    case "openscene" when arg.Length > 0:
                        SceneManager.Open(arg);
                        break;
                    case "unloadscene" when SceneManager.Scenes.FirstOrDefault(s => s.Name == arg) is { } unloaded:
                        SceneDialogs.ConfirmUnload(unloaded);
                        break;
                    case "selectscene" when SceneManager.Scenes.FirstOrDefault(s => s.Name == arg) is { } pickedScene:
                        Selection.Clear();
                        _pendingScene = pickedScene.Guid;
                        SceneManager.SetActive(pickedScene);
                        break;
                    case "deselect":
                        Selection.Clear();
                        break;
                    case "selectadd" when FindActor(arg) is { } added:
                        Selection.Add(added);
                        break;
                    case "selectaddgroup" when FindGroup(arg) is { } addedGroup:
                        Selection.Add(SceneManager.RefOf(addedGroup.Scene, addedGroup.Group));
                        break;
                    case "destroy" when FindActor(arg) is { } doomed:
                        SceneManager.Destroy(doomed);
                        Selection.Validate();
                        break;
                    case "copy":
                        SceneCommands.CopySelected();
                        break;
                    case "paste":
                        SceneCommands.PasteCopied();
                        break;
                    case "pastein" when SceneManager.CurrentInside() is { } pasteInside:
                        SceneCommands.Paste(pasteInside);
                        break;
                    case "duplicate":
                        SceneCommands.DuplicateSelected();
                        break;
                    case "tree":
                        LogTree();
                        break;
                    case "createhere":
                        LogPlace(SceneManager.CreateActor(arg.Length > 0 ? arg : "Here", SceneManager.CurrentPlace()));
                        break;
                    case "createin":
                        LogPlace(SceneManager.CurrentInside() is { } inside ? SceneManager.CreateActor(arg.Length > 0 ? arg : "Inside", inside) : null);
                        break;
                    case "ping" when FindActor(arg) is { } pingActor:
                        ActorPing.Ping(pingActor);
                        break;
                    case "focus" when FindActor(arg) is { } focusActor:
                        ActorPing.Focus(focusActor);
                        break;
                    case "pinggroup" or "focusgroup" when FindGroup(arg) is { } pingGroup:
                        PingGroup(pingGroup.Scene, pingGroup.Group, verb == "focusgroup");
                        break;
                    case "selectgroup" when FindGroup(arg) is { } select:
                        Selection.Set(SceneManager.RefOf(select.Scene, select.Group));
                        SceneManager.SetActive(select.Scene);
                        break;
                    case "lockscene" when active is not null:
                        SceneManager.SetSceneLocked(active, true);
                        break;
                    case "hidescene" when active is not null:
                        SceneManager.SetSceneHidden(active, true);
                        break;
                    case "icon" when arg.Split('=') is [var iconActor, var iconName] && FindActor(iconActor) is { } iconTarget:
                        EditorIcons.SetActors(new[] { iconTarget }, iconName.Length > 0 ? new EditorIcon(iconName, null) : null);
                        break;
                    case "save" when active is not null:
                        SceneManager.Save(active);
                        break;
                    case "removeactor" when FindActor(arg) is { } removed:
                        SceneCommands.ConfirmRemoveActors(SceneCommands.RemovableActors(new[] { removed }));
                        break;
                    case "removegroup" when FindGroup(arg) is { } removedGroup:
                        SceneCommands.ConfirmRemoveGroup(removedGroup.Scene, removedGroup.Group);
                        break;
                    case "removecomponent" when arg.Split('=') is [var ownerName, var typeName] && FindActor(ownerName) is { } owner:
                    {
                        List<object> components = new();
                        ActorTree.GetComponents(owner, components);
                        if (components.FirstOrDefault(c => c.GetType().Name == typeName) is { } component)
                            ComponentContextMenu.ConfirmRemove(owner, component);
                        break;
                    }
                    case "movecomponent" when arg.Split('=') is [var moveOwner, var moveSpec] && moveSpec.Split(':') is [var moveType, var moveIndex]
                        && FindActor(moveOwner) is { } mover && int.TryParse(moveIndex, out int moveTo):
                    {
                        List<object> components = new();
                        ActorTree.GetComponents(mover, components);
                        ComponentOrder.Sort(mover, components);
                        int from = components.FindIndex(c => c.GetType().Name == moveType);
                        if (from >= 0)
                            ComponentOrder.Move(mover, components, from, moveTo);
                        break;
                    }
                    case "createsibling" when FindActor(arg) is { } sibling:
                    {
                        Selection.Set(sibling);
                        Actor? made = SceneManager.CreateActor("Sibling", ActorPlace.Beside(sibling));
                        LogPlace(made);
                        break;
                    }
                    case "createchild" when FindActor(arg) is { } parentActor:
                        LogPlace(SceneManager.CreateActor("Child of " + arg, parentActor));
                        break;
                    case "create" when arg.Length > 0:
                    {
                        Actor? created = SceneManager.SelectedGroup is { } into
                            ? SceneManager.CreateActor(arg, ActorPlace.In(into.Scene, into.Group))
                            : SceneManager.CreateActor(arg);
                        if (created is not null && SceneManager.SceneOf(created.ID) is { } createdScene)
                            Debug.Log($"[Debug] Hierarchy created {arg} in group {(createdScene.GroupIdOf(created.ID) is { } id ? createdScene.FindGroup(id)?.Name : "none")}");
                        break;
                    }
                    case var _ when LabelHook(verb, arg):
                        break;
                    default:
                        Debug.LogWarning($"[Debug] Hierarchy state hook: nothing done for \"{raw}\"");
                        continue;
                }
                Debug.Log($"[Debug] Hierarchy state hook: {raw}");
            }
        }

        private static void LogTree()
        {
            void Walk(EditorScene scene, ulong owner, string group, string indent)
            {
                foreach (object item in SceneManager.Siblings(scene, owner, group))
                {
                    if (item is SceneGroup nested)
                    {
                        Debug.Log($"[Tree] {indent}[{nested.Name}]{(nested.Locked ? " locked" : string.Empty)}");
                        Walk(scene, owner, nested.Id, indent + "  ");
                    }
                    else if (item is ActorID actor)
                    {
                        string pose = Transform.Exists(actor) ? $" at {Transform.Of(actor).Position}" : string.Empty;
                        Debug.Log($"[Tree] {indent}{ActorTree.GetName(actor)}{pose}{(ActorEditorState.IsLocked(actor) ? " locked" : string.Empty)}{(PrefabInstances.IsRoot(actor) ? " prefab" : string.Empty)}");
                        Walk(scene, actor.Value, string.Empty, indent + "  ");
                    }
                }
            }
            foreach (EditorScene scene in SceneManager.Scenes)
            {
                Debug.Log($"[Tree] scene {scene.Name}: {scene.Members.Count} actor(s), {scene.Groups.Count} group(s)");
                Walk(scene, 0, string.Empty, "  ");
            }
        }

        private static void LogPlace(Actor? made)
        {
            if (made is null || SceneManager.SceneOf(made.ID) is not { } scene)
            {
                Debug.Log("[Debug] Hierarchy placed nothing");
                return;
            }
            string parent = ActorTree.GetParent(made.ID) is { } p && p.Value != 0 ? ActorTree.GetName(p) : "none";
            Debug.Log($"[Debug] Hierarchy placed {ActorTree.GetName(made.ID)}: scene {scene.Name}, parent {parent}, group {scene.FindGroup(scene.GroupIdOf(made.ID))?.Name ?? "none"}");
        }

        private static ActorID? FindActor(string name)
        {
            List<ActorID> roots = new();
            ActorTree.GetRoots(roots);
            Queue<ActorID> queue = new(roots);
            List<ActorID> children = new();
            while (queue.Count > 0)
            {
                ActorID actor = queue.Dequeue();
                if (ActorTree.GetName(actor) == name)
                    return actor;
                ActorTree.GetChildren(actor, children);
                foreach (ActorID child in children)
                    queue.Enqueue(child);
            }
            return null;
        }

        private static (EditorScene Scene, SceneGroup Group)? FindGroup(string name)
        {
            foreach (EditorScene scene in SceneManager.Scenes)
                if (scene.Groups.FirstOrDefault(f => f.Name == name) is { } group)
                    return (scene, group);
            return null;
        }

        // Expands the ancestors (and groups) of a newly selected actor, so a selection made elsewhere shows in the tree.
        private void Reveal(ActorID actor)
        {
            _revealed = actor.Value;
            RevealPath(actor);
        }

        private void RevealPath(ActorID actor)
        {
            EditorScene? scene = null;
            ActorID? current = actor;
            for (int guard = 0; current is { } c && c.Value != 0 && guard < 256; guard++)
            {
                if (c.Value != actor.Value)
                    _rowsStale |= _expanded.Add(c.Value);
                if (SceneManager.SceneOf(c) is { } owner)
                {
                    scene = owner;
                    for (SceneGroup? group = owner.FindGroup(owner.GroupIdOf(c)); group is not null; group = owner.FindGroup(group.Parent))
                        _rowsStale |= _collapsedGroups.Remove(group.Id);
                }
                current = ActorTree.GetParent(c);
            }
            if (scene is not null)
                _rowsStale |= _collapsedScenes.Remove(scene.Guid);
        }

        // ------------------------------------------------------------
        // Rows
        // ------------------------------------------------------------
        // Rebuilds the rows when something they show changed (names, icons and flags of a row are read when it's drawn).
        private void UpdateRows()
        {
            string search = ActiveSearch;
            GhostHook(search);
            int version = RowVersion(search);
            if (_rowsStale || version != _rowVersion || _expandAll || _selectName is not null)
            {
                _rowVersion = version;
                _rowsStale = false;
                Rebuild(search);
            }
            if (_selected != 0 && ActorTree.GetName(new ActorID(_selected)).Length == 0)
                Select(ActorID.InvalidID);
        }

        private int RowVersion(string search)
        {
            HashCode hash = new();
            hash.Add(ActorTree.Version);
            hash.Add(ActorEditorState.Version);
            hash.Add(PrefabInstances.Version);
            hash.Add(search);
            hash.Add(_showRemoved);
            foreach (EditorScene scene in SceneManager.Scenes)
            {
                hash.Add(scene);
                hash.Add(scene.Guid);
                hash.Add(scene.Revision);
                hash.Add(scene.Members.Count);
                hash.Add(scene.GroupOf.Count);
                hash.Add(scene.Groups.Count);
            }
            return hash.ToHashCode();
        }

        private void Rebuild(string search)
        {
            _rows.Clear();
            _groupOwners.Clear();
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach (SceneGroup group in scene.Groups)
                    if (group.Parent.Length == 0 && group.Owner != 0)
                        _groupOwners.Add(group.Owner);
            ActorTree.GetRoots(_roots);
            UpdateFilter();
            if (search.Length > 0)
            {
                foreach (EditorScene scene in SceneManager.Scenes)
                    foreach (SceneGroup group in scene.Groups)
                        if (!IsFiltering && group.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                        {
                            (bool parentHidden, bool parentLocked) = scene.GroupState(group.Parent);
                            if (scene.OwnerOf(group) is var owner && owner != 0)
                            {
                                parentHidden |= ActorEditorState.IsHiddenInHierarchy(new ActorID(owner));
                                parentLocked |= ActorEditorState.IsLockedInHierarchy(new ActorID(owner));
                            }
                            AddRow(new Row { Kind = RowKind.Group, Scene = scene, Group = group, ParentHidden = parentHidden, ParentLocked = parentLocked });
                        }
                foreach (ActorID root in _roots)
                    Visit(root, 0, true, search, false, false);
            }
            else
            {
                foreach (EditorScene scene in SceneManager.Scenes)
                {
                    bool open = IsFiltering || !_collapsedScenes.Contains(scene.Guid);
                    int index = AddRow(new Row { Kind = RowKind.Scene, Depth = 0, HasChildren = true, Scene = scene, Key = scene.Guid });
                    VisitGroup(scene, 0, string.Empty, ByGroup(scene, _roots.Where(scene.Contains)), 1, open, scene.Hidden, scene.Locked);
                    CloseFiltered(index);
                }
                List<ActorID> runtime = _roots.Where(r => !SceneManager.IsMember(r)).ToList();
                if (runtime.Count > 0)
                {
                    bool open = IsFiltering || !_collapsedScenes.Contains(RuntimeKey);
                    int index = AddRow(new Row { Kind = RowKind.Scene, Depth = 0, HasChildren = true, Key = RuntimeKey });
                    foreach (ActorID root in runtime)
                        Visit(root, 1, open, search, false, false);
                    CloseFiltered(index);
                }
            }
            if (search.Length == 0)
                ComputeTreeLines();
            _expandAll = false;
            if (_selectName == "@scene" && SceneManager.Active is { } active)
                SelectScene(active);
            _selectName = null;
        }

        // XG_UI_TEST_HIERARCHY_GHOSTS=[only][,hide][,filter]: Overridden Only, hide removed actors, open the prefab view
        // flyout at frame 160; logs the ghost rows every 120 frames.
        private void GhostHook(string search)
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_HIERARCHY_GHOSTS") is not { Length: > 0 } hook)
                return;
            int frame = ++_ghostHookFrames;
            if (frame == 1)
            {
                _overriddenOnly = hook.Contains("only");
                _showRemoved = !hook.Contains("hide");
            }
            if (frame == 160 && hook.Contains("filter"))
            {
                _openPrefabFilter = true;
                _prefabFilterAt = new Vector2(120.0f, 30.0f);
            }
            if (frame % 120 == 0)
                Debug.Log($"[Debug] Hierarchy ghosts: {_rows.Count(r => r.Kind == RowKind.Ghost)} of {_rows.Count} row(s), search '{search}'");
        }

        private int _ghostHookFrames;

        // Last-sibling flags (backward pass) and the levels whose lines continue through each row (forward pass).
        private void ComputeTreeLines()
        {
            Span<bool> laterSibling = stackalloc bool[MaxLineDepth + 2];
            for (int i = _rows.Count - 1; i >= 0; i--)
            {
                Row row = _rows[i];
                int depth = Math.Min(row.Depth, MaxLineDepth);
                for (int d = depth + 1; d < laterSibling.Length; d++)
                    laterSibling[d] = false;
                row.LastSibling = !laterSibling[depth];
                laterSibling[depth] = true;
                _rows[i] = row;
            }
            ulong mask = 0;
            for (int i = 0; i < _rows.Count; i++)
            {
                Row row = _rows[i];
                int depth = Math.Min(row.Depth, MaxLineDepth);
                mask &= (1UL << depth) - 1;
                row.Guides = mask;
                if (row.LastSibling)
                    mask &= ~(1UL << depth);
                else
                    mask |= 1UL << depth;
                _rows[i] = row;
            }
        }

        private int AddRow(Row row)
        {
            row.LastDescendant = _rows.Count;
            _rows.Add(row);
            return _rows.Count - 1;
        }

        private void CloseRow(int index)
        {
            if (index < 0)
                return;
            Row row = _rows[index];
            row.LastDescendant = _rows.Count - 1;
            _rows[index] = row;
        }

        // The actors of one owner by the group they're in (empty = none).
        private static ILookup<string, ActorID> ByGroup(EditorScene scene, IEnumerable<ActorID> actors) =>
            actors.ToLookup(a => scene.GroupIdOf(a) ?? string.Empty, StringComparer.OrdinalIgnoreCase);

        // A group level of a scene (parentId empty = the top of owner, the scene root when owner is 0): its groups and the
        // actors (the owner's children, or the scene's roots) that sit at this level, in the scene's display order.
        private void VisitGroup(EditorScene scene, ulong owner, string parentId, ILookup<string, ActorID> actors, int depth, bool visible, bool parentHidden, bool parentLocked)
        {
            if (!visible && SkipsHidden)
                return;
            foreach (object item in scene.Sorted(scene.GroupsIn(parentId, owner), actors[parentId]))
            {
                if (item is ActorID actor)
                {
                    Visit(actor, depth, visible, string.Empty, parentHidden, parentLocked);
                    continue;
                }
                SceneGroup group = (SceneGroup)item;
                bool open = IsFiltering || !_collapsedGroups.Contains(group.Id);
                bool hasChildren = scene.Groups.Any(f => string.Equals(f.Parent, group.Id, StringComparison.OrdinalIgnoreCase))
                    || actors.Contains(group.Id);
                int index = visible
                    ? AddRow(new Row { Kind = RowKind.Group, Depth = depth, HasChildren = hasChildren, Scene = scene, Group = group, ParentHidden = parentHidden, ParentLocked = parentLocked })
                    : -1;
                VisitGroup(scene, owner, group.Id, actors, depth + 1, visible && open, parentHidden || group.Hidden, parentLocked || group.Locked);
                CloseFiltered(index);
            }
        }

        // Folded branches are only walked to find an actor by name or to unfold them all.
        private bool SkipsHidden => !_expandAll && _selectName is null;

        private void Visit(ActorID id, int depth, bool visible, string search, bool parentHidden, bool parentLocked)
        {
            if (!visible && search.Length == 0 && SkipsHidden)
                return;
            if (IsFiltering && _selectName is null && !_filterKept.Contains(id.Value))
                return;
            List<ActorID> children = ChildList(depth);
            ActorTree.GetChildren(id, children);
            EditorScene? groupScene = search.Length == 0 ? SceneManager.SceneOf(id) : null;
            bool ownsGroups = groupScene is not null && _groupOwners.Contains(id.Value);
            List<PrefabResolvedActor>? removed = search.Length == 0 && _showRemoved && !IsFiltering && PrefabInstances.Of(id) is not null ? PrefabHierarchy.RemovedUnder(id) : null;
            bool hasChildren = children.Count > 0 || ownsGroups || removed is { Count: > 0 };
            if (_expandAll && hasChildren)
                _expanded.Add(id);

            if (_selectName is not null || search.Length > 0)
            {
                string name = ActorTree.GetName(id);
                if (_selectName is not null && name == _selectName)
                {
                    Select(id);
                    _selectName = null;
                }
                if (search.Length > 0 && (!IsFiltering || PassesFilter(id)) && (PrefabHierarchy.Matches(id, search) ?? MatchesLabel(id, search) ?? name.Contains(search, StringComparison.OrdinalIgnoreCase)))
                    AddRow(new Row { Kind = RowKind.Actor, Id = id, ParentHidden = ActorEditorState.IsHiddenByParent(id), ParentLocked = ActorEditorState.IsLockedByParent(id) });
                if (search.Length > 0 && !IsFiltering && PrefabInstances.OfRoot(id) is { } instance)
                    foreach (PrefabResolvedActor ghost in PrefabHierarchy.RemovedMatching(instance, search))
                        AddRow(new Row { Kind = RowKind.Ghost, Id = id.Value, Key = ghost.Path });
            }

            int index = search.Length == 0 && visible
                ? AddRow(new Row { Kind = RowKind.Actor, Id = id, Depth = depth, HasChildren = hasChildren, ParentHidden = parentHidden, ParentLocked = parentLocked })
                : -1;

            bool childrenVisible = visible && (IsFiltering || _expanded.Contains(id));
            bool hidden = parentHidden || ActorEditorState.IsHidden(id);
            bool locked = parentLocked || ActorEditorState.IsLocked(id);
            ActorID[] list = children.Count > 0 ? children.ToArray() : [];
            if (groupScene is not null && ownsGroups)
                VisitGroup(groupScene, id.Value, string.Empty, ByGroup(groupScene, list), depth + 1, childrenVisible, hidden, locked);
            else if (groupScene is not null && list.Length > 1)
                foreach (object child in groupScene.Sorted([], list))
                    Visit((ActorID)child, depth + 1, childrenVisible, search, hidden, locked);
            else
                foreach (ActorID child in list)
                    Visit(child, depth + 1, childrenVisible, search, hidden, locked);
            if (childrenVisible && removed is { Count: > 0 } && PrefabInstances.Of(id) is { } owner)
                foreach (PrefabResolvedActor ghost in removed)
                    AddRow(new Row { Kind = RowKind.Ghost, Id = owner.Root.Value, Key = ghost.Path, Depth = depth + 1, ParentHidden = hidden, ParentLocked = locked });
            CloseFiltered(index);
        }

        private List<ActorID> ChildList(int depth)
        {
            while (_childLists.Count <= depth)
                _childLists.Add(new List<ActorID>());
            return _childLists[depth];
        }

        // ------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------
        private void DrawHeader()
        {
            using var canvas = Gui.Canvas("##hierarchy_header", new Vector2(0.0f, HeaderHeight));
            Painter draw = canvas.Draw;
            float width = canvas.Size.x;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, HeaderHeight), Style.Color(StyleColor.PanelHeaderBg));
            draw.Line(new Vector2(0.0f, HeaderHeight - 0.5f), new Vector2(width, HeaderHeight - 0.5f), Style.Color(StyleColor.Border));
            Color32 dim = Style.Color(StyleColor.TextDim);
            draw.Text(new Vector2(8.0f, MathF.Round((HeaderHeight - Gui.MeasureText("A").y) * 0.5f)), dim, "Name");
            float x = (_listWidth > 0.0f ? _listWidth : width) - ColumnsWidth;
            for (int i = 0; i < _columns.Length; i++)
            {
                Column column = _columns[i];
                Rect cell = Rect.FromXYWH(x, 0.0f, column.Width, HeaderHeight);
                draw.Line(new Vector2(x + 0.5f, 2.0f), new Vector2(x + 0.5f, HeaderHeight - 2.0f), HierarchyStyle.CellDivider);
                draw.Icon(column.Icon, cell.Center, 12.0f, dim);
                using (Gui.Id(i))
                    Gui.HitArea("##column", cell);
                Gui.Tooltip(column.Tooltip);
                x += column.Width;
            }
        }

        private void DrawTree()
        {
            _list.Count = _rows.Count;
            _list.RowHeight = RowHeight;
            _list.Flags = ListFlags.None;
            if (_pingScroll)
            {
                _pingScroll = false;
                int pinged = ActorPing.GroupId is { } pingedGroup
                    ? _rows.FindIndex(r => r.Kind == RowKind.Group && r.Group!.Id == pingedGroup)
                    : _rows.FindIndex(r => r.Kind == RowKind.Actor && r.Id == ActorPing.Actor.Value);
                if (pinged >= 0 && (pinged < _list.First || pinged >= _list.Last - 1))
                {
                    _list.First = pinged;
                    _list.Flags = ListFlags.ScrollToFirst;
                }
            }

            Vector2 avail = Gui.AvailableSize;
            Vector2 size = new(0.0f, MathF.Max(avail.y - _belowList, RowHeight));
            using ListScope list = Gui.List("##hierarchy_list", ref _list, size);
            if (!list.IsOpen)
                return;

            if (IsFiltering && _rows.Count == 0)
                using (CanvasScope empty = Gui.Canvas("##no_match", new Vector2(0.0f, RowHeight)))
                    empty.Draw.Text(new Vector2(8.0f, 2.0f), Style.Color(StyleColor.TextDim), "No actor matches");

            _listWidth = Gui.AvailableSize.x;
            float listHeight = size.y;
            int activeRow = SceneManager.Scenes.Count > 1 ? _rows.FindIndex(r => r.Kind == RowKind.Scene && r.Scene is not null && r.Scene == SceneManager.Active) : -1;
            _nameWidth = MathF.Max(_listWidth - ColumnsWidth, 40.0f);
            float maxScroll = MathF.Max(0.0f, _maxExtent - _nameWidth);
            _scrollX = Math.Clamp(_scrollX, 0.0f, maxScroll);

            int selectedContainerRow = -1;
            if (SceneManager.SelectedGroup is { } activeGroup)
                selectedContainerRow = _rows.FindIndex(r => r.Kind == RowKind.Group && r.Group == activeGroup.Group);
            else if (_selectedScene is not null && (Selection.Count == 0 || Selection.ActiveObject is SceneRef))
                selectedContainerRow = _rows.FindIndex(r => r.Kind == RowKind.Scene && r.Scene?.Guid == _selectedScene);
            int hoveredGroupRow = _hoveredRow >= 0 && _hoveredRow < _rows.Count && _rows[_hoveredRow].Kind == RowKind.Group ? _hoveredRow : -1;
            int hovered = -1;
            float maxExtent = 0.0f;
            float textY = (RowHeight - Gui.MeasureText("A").y) * 0.5f;
            int[] chain = _chain;
            FillSelectedChain(chain, selectedContainerRow);
            FillSelectedBelow();
            object? activeItem = Selection.ActiveObject;
            bool focused = ImUI.FocusedPanel == this;

            for (int i = _list.First; i < _list.Last && i < _rows.Count; ++i)
            {
                Row row = _rows[i];
                if (row.Kind == RowKind.Ghost)
                {
                    maxExtent = MathF.Max(maxExtent, DrawGhostRow(row, i, textY, chain, ref hovered));
                    if (i == _rows.Count - 1)
                        HandleEmptyArea(Rect.FromXYWH(-(TreeArrowOffset + row.Depth * TreeIndent), RowHeight, _listWidth, listHeight - _rows.Count * RowHeight - 1.0f));
                    continue;
                }
                bool selected = row.Kind switch
                {
                    RowKind.Actor => Selection.Contains(new ActorID(row.Id)),
                    RowKind.Group => Selection.Contains(SceneManager.RefOf(row.Scene!, row.Group!)),
                    _ => i == selectedContainerRow,
                };
                bool expanded = IsFiltering || row.Kind switch
                {
                    RowKind.Actor => _expanded.Contains(row.Id),
                    RowKind.Group => !_collapsedGroups.Contains(row.Group!.Id),
                    _ => !_collapsedScenes.Contains(row.Key!),
                };
                TreeRowFlags flags = (row.HasChildren ? TreeRowFlags.HasChildren : TreeRowFlags.None)
                    | (expanded ? TreeRowFlags.Expanded : TreeRowFlags.None)
                    | (selected ? TreeRowFlags.Selected : TreeRowFlags.None);

                using TreeRowScope scope = Gui.TreeRow(i, row.Depth, flags);
                bool rowHovered = scope.Interaction.Hovered();
                if (rowHovered)
                    hovered = i;
                float left = -(TreeArrowOffset + row.Depth * TreeIndent);
                HandleRowInput(scope, row);
                if (scope.Clicked && !scope.Toggled && (Gui.KeyModifiers & KeyModifiers.Alt) == 0 && ItemOf(row) is { } pressed)
                    PressRow(pressed, Gui.MousePosition, left, i);

                Painter draw = scope.Draw;
                Rect full = Rect.FromXYWH(left, 0.0f, _listWidth, RowHeight);
                bool active = selected && row.Kind switch
                {
                    RowKind.Actor => activeItem is ActorID a && a.Value == row.Id,
                    RowKind.Group => activeItem is GroupRef g && g == SceneManager.RefOf(row.Scene!, row.Group!),
                    _ => true,
                };
                if (row.Kind == RowKind.Group && !selected)
                    draw.RectFilled(full, HierarchyStyle.GroupRow);
                if (selected)
                    draw.RectFilled(full, active ? (focused ? HierarchyStyle.SelectedActive : HierarchyStyle.SelectedActiveUnfocused) : HierarchyStyle.SelectedOther);
                if (ActorPing.IsActive && (row.Kind == RowKind.Actor ? ActorPing.IsPinged(row.Id) : row.Kind == RowKind.Group && row.Group!.Id == ActorPing.GroupId))
                {
                    float pulse = ActorPing.Pulse;
                    Color32 ping = ActorPing.Color;
                    float fade = ActorPing.Fade;
                    draw.RectFilled(full, new Color32(ping.r, ping.g, ping.b, (byte)((25 + 75 * pulse) * fade)));
                    draw.Rect(Rect.FromXYWH(left + 0.5f, 0.5f, _listWidth - 1.0f, RowHeight - 1.0f), new Color32(ping.r, ping.g, ping.b, (byte)((90 + 165 * pulse) * fade)), 0.0f, 1.5f);
                }
                if (selectedContainerRow >= 0 && i > selectedContainerRow && i <= _rows[selectedContainerRow].LastDescendant && !selected)
                {
                    draw.RectFilled(full, HierarchyStyle.DescendantSelected);
                    draw.RectFilled(Rect.FromXYWH(left, 0.0f, EditorStyle.SelectionBarWidth, RowHeight), HierarchyStyle.DescendantBar);
                }
                else if (hoveredGroupRow >= 0 && i > hoveredGroupRow && i <= _rows[hoveredGroupRow].LastDescendant && !selected)
                {
                    draw.RectFilled(full, HierarchyStyle.DescendantHover);
                }
                if (active)
                    draw.RectFilled(Rect.FromXYWH(left, 0.0f, EditorStyle.SelectionBarWidth, RowHeight), focused ? HierarchyStyle.SelectedActiveBar : HierarchyStyle.SelectedActiveUnfocusedBar);
                else if (!selected && activeRow >= 0 && i >= activeRow && i <= _rows[activeRow].LastDescendant)
                    draw.RectFilled(Rect.FromXYWH(left, 0.0f, EditorStyle.SelectionBarWidth, RowHeight), HierarchyStyle.ActiveEdge);
                if (ActiveSearch.Length == 0)
                    DrawTreeLines(draw, row, i, expanded, chain);
                TrackDrag(draw, i, left);

                draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(_nameWidth + left, 0.0f), RowHeight));
                float extent = row.Kind == RowKind.Scene ? DrawSceneRow(draw, row, textY, rowHovered) : DrawName(draw, row, i, textY, selected, rowHovered);
                if (!expanded && ActiveSearch.Length == 0 && HasSelectedBelow(row))
                {
                    draw.CircleFilled(new Vector2(-_scrollX + extent + 1.0f, RowHeight * 0.5f), 2.5f, HierarchyStyle.SelectedBelowDot);
                    extent += 10.0f;
                    if (rowHovered)
                        Gui.Tooltip("A selected item is inside");
                }
                draw.PopClip();
                maxExtent = MathF.Max(maxExtent, -left + extent);

                float x = left + _listWidth - ColumnsWidth;
                for (int c = 0; c < _columns.Length; c++)
                {
                    Rect cell = Rect.FromXYWH(x, 0.0f, _columns[c].Width, RowHeight);
                    draw.Line(new Vector2(x + 0.5f, 0.0f), new Vector2(x + 0.5f, RowHeight), HierarchyStyle.CellDivider);
                    using (Gui.Id(i))
                    using (Gui.Id(c))
                        DrawCell(draw, cell, _columns[c], row, rowHovered);
                    x += _columns[c].Width;
                }
                if (i == _rows.Count - 1)
                    HandleEmptyArea(Rect.FromXYWH(left, RowHeight, _listWidth, listHeight - _rows.Count * RowHeight - 1.0f));
            }
            _hoveredRow = hovered;
            _maxExtent = maxExtent;
        }

        // A removed prefab actor (ghost) row: not selectable or draggable; right-click opens Restore.
        private float DrawGhostRow(Row row, int index, float textY, int[] chain, ref int hovered)
        {
            using TreeRowScope scope = Gui.TreeRow(index, row.Depth, TreeRowFlags.None);
            bool rowHovered = scope.Interaction.Hovered();
            if (rowHovered)
                hovered = index;
            float left = -(TreeArrowOffset + row.Depth * TreeIndent);
            Painter draw = scope.Draw;
            draw.RectFilled(Rect.FromXYWH(left, 0.0f, _listWidth, RowHeight), PrefabStyle.Fade(PrefabStyle.Removed, 14));
            if (ActiveSearch.Length == 0)
                DrawTreeLines(draw, row, index, false, chain);
            if (PrefabInstances.OfRoot(new ActorID(row.Id)) is not { } instance)
                return 0.0f;
            draw.PushClip(Rect.FromXYWH(0.0f, 0.0f, MathF.Max(_nameWidth + left, 0.0f), RowHeight));
            float extent = PrefabHierarchy.DrawGhost(draw, instance, row.Key!, -_scrollX, textY, RowHeight, rowHovered);
            draw.PopClip();
            if ((scope.Interaction & Result.RightClicked) != 0)
                PrefabHierarchy.OpenRemovedMenu(_contextMenu, instance, row.Key!, this);
            return -left + extent;
        }

        // The list below the last row (rect in that row's space): a click selects the active scene, a right-click opens its menu.
        private void HandleEmptyArea(Rect rect)
        {
            if (rect.Height <= 0.0f || SceneManager.Active is not { } scene)
                return;
            Result hit = Gui.HitArea("##hierarchy_empty", rect);
            if (hit.Clicked())
                SelectScene(scene);
            if ((hit & Result.RightClicked) != 0)
                _contextMenu.Open(new ContextMenuContext(SceneContextMenu.BackgroundSource, new object[] { scene }, this));
        }

        // Where Create Actor puts new actors for the current selection; amber with a lock when that place is locked.
        private void DrawFooter()
        {
            ActorPlace place = SceneManager.CurrentPlace();
            bool locked = place.IsLocked;
            using var canvas = Gui.Canvas("##hierarchy_footer", new Vector2(0.0f, FooterHeight));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, FooterHeight), Style.Color(StyleColor.PanelHeaderBg));
            draw.Line(new Vector2(0.0f, 0.5f), new Vector2(canvas.Size.x, 0.5f), Style.Color(StyleColor.Border));
            const string label = "New actors:";
            float textY = MathF.Round((FooterHeight - Gui.MeasureText("A").y) * 0.5f);
            draw.Icon(locked ? Icon.Lock : Icon.Plus, new Vector2(13.0f, FooterHeight * 0.5f), 11.0f, locked ? HierarchyStyle.Lock : Style.Color(StyleColor.Accent));
            draw.Text(new Vector2(24.0f, textY), Style.Color(StyleColor.TextDim), label);
            float x = 24.0f + Gui.MeasureText(label).x + 5.0f;
            string path = place.Path;
            string shown = path;
            for (int cut = 1; cut < path.Length && Gui.MeasureText(shown).x > canvas.Size.x - x - 4.0f; cut++)
                shown = "..." + path[cut..];
            draw.Text(new Vector2(x, textY), locked ? HierarchyStyle.Lock : Style.Color(StyleColor.Text), shown);
            if (Gui.HitArea("##footer_hit", Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, FooterHeight)).Hovered())
                Gui.Tooltip(locked ? $"{path} is locked: unlock it to add actors" : $"Create Actor adds to {path}");
        }

        // Every actor, group and scene that holds a selected item, for the collapsed-row dot.
        private void FillSelectedBelow()
        {
            _belowActors.Clear();
            _belowGroups.Clear();
            _belowScenes.Clear();
            foreach (object item in Selection.Objects)
            {
                if (item is ActorID actor)
                    AddActorChain(SceneManager.SceneOfTree(actor), actor, false);
                else if (item is GroupRef groupRef && SceneManager.Resolve(groupRef) is { } resolved)
                {
                    _belowScenes.Add(resolved.Scene.Guid);
                    AddGroupChain(resolved.Scene, resolved.Group.Parent);
                    ulong owner = resolved.Scene.OwnerOf(resolved.Group.Id);
                    if (owner != 0)
                        AddActorChain(resolved.Scene, new ActorID(owner), true);
                }
            }
        }

        private void AddActorChain(EditorScene? scene, ActorID actor, bool includeSelf)
        {
            if (scene is not null)
                _belowScenes.Add(scene.Guid);
            for (int guard = 0; guard < 256 && actor.Value != 0; guard++)
            {
                if (includeSelf)
                    _belowActors.Add(actor.Value);
                includeSelf = true;
                if (scene is not null)
                    AddGroupChain(scene, scene.GroupIdOf(actor));
                actor = ActorTree.GetParent(actor) ?? ActorID.InvalidID;
            }
        }

        private void AddGroupChain(EditorScene scene, string? id)
        {
            for (int guard = 0; guard < 64 && scene.FindGroup(id) is { } group; guard++)
            {
                if (!_belowGroups.Add(group.Id))
                    return;
                id = group.Parent;
            }
        }

        private bool HasSelectedBelow(Row row) => row.Kind switch
        {
            RowKind.Actor => _belowActors.Contains(row.Id),
            RowKind.Group => _belowGroups.Contains(row.Group!.Id),
            RowKind.Scene => row.Scene is not null && _belowScenes.Contains(row.Scene.Guid),
            _ => false,
        };

        // The rows on the path from the selected row up to its depth-0 header, by depth (-1 = none).
        private void FillSelectedChain(int[] chain, int selectedContainerRow)
        {
            Array.Fill(chain, -1);
            int selectedRow = selectedContainerRow;
            if (selectedRow < 0 && _selected != 0)
                selectedRow = _rows.FindIndex(r => r.Kind == RowKind.Actor && r.Id == _selected);
            if (selectedRow < 0 || ActiveSearch.Length > 0)
                return;
            int depth = Math.Min(_rows[selectedRow].Depth, MaxLineDepth);
            chain[depth] = selectedRow;
            for (int i = selectedRow - 1; i >= 0 && depth > 0; i--)
                if (_rows[i].Depth < depth)
                {
                    depth = Math.Min(_rows[i].Depth, MaxLineDepth);
                    chain[depth] = i;
                }
        }

        // Elbow tree lines in row space (origin after the row's arrow; arrows don't scroll sideways, names do): the
        // row's own level line and elbow, the levels passing through, and a stub under an expanded row's arrow. The
        // selected row's path is drawn brighter.
        private void DrawTreeLines(Painter draw, Row row, int index, bool expanded, int[] chain)
        {
            int depth = Math.Min(row.Depth, MaxLineDepth);
            float cy = MathF.Floor(RowHeight * 0.5f) + 0.5f;
            bool OnPath(int level, int i) => level >= 1 && chain[level] >= 0 && chain[level - 1] >= 0 && i > chain[level - 1] && i <= chain[level];
            float LevelX(int level) => -(depth - level + 1) * TreeIndent - 8.0f + 0.5f;

            if (row.HasChildren && expanded && depth + 1 >= FirstLineDepth && index + 1 < _rows.Count && _rows[index + 1].Depth == row.Depth + 1)
            {
                bool path = chain[depth] == index && depth + 1 < chain.Length && chain[depth + 1] >= 0;
                draw.Line(new Vector2(-7.5f, cy + 4.0f), new Vector2(-7.5f, RowHeight), path ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine);
            }
            if (depth < FirstLineDepth)
                return;
            for (int level = FirstLineDepth; level < depth; level++)
                if ((row.Guides & (1UL << level)) != 0)
                    draw.Line(new Vector2(LevelX(level), 0.0f), new Vector2(LevelX(level), RowHeight), OnPath(level, index) ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine);
            Color32 own = OnPath(depth, index) ? HierarchyStyle.TreeLineBranch : HierarchyStyle.TreeLine;
            float x = LevelX(depth);
            draw.Line(new Vector2(x, 0.0f), new Vector2(x, row.LastSibling ? cy + 0.5f : RowHeight), own);
            float end = row.HasChildren ? (expanded ? -13.0f : -12.0f) : MathF.Max(-_scrollX - 0.5f, x + 1.0f);
            draw.Line(new Vector2(x, cy), new Vector2(end, cy), own);
        }

        private void HandleRowInput(TreeRowScope scope, Row row)
        {
            bool rightClicked = (scope.Interaction & Result.RightClicked) != 0;
            if (IsFiltering && scope.Toggled)
                return;
            switch (row.Kind)
            {
                case RowKind.Actor:
                    if (scope.Toggled)
                    {
                        _rowsStale = true;
                        if (!_expanded.Remove(row.Id))
                            _expanded.Add(row.Id);
                    }
                    else if (scope.DoubleClicked)
                        ActorPing.Focus(new ActorID(row.Id));
                    else if (scope.Clicked && (Gui.KeyModifiers & KeyModifiers.Alt) != 0)
                        ActorPing.Ping(new ActorID(row.Id));
                    else if (scope.Clicked)
                    {
                        _selectedScene = null;
                        ClickItem(new ActorID(row.Id));
                    }
                    if (rightClicked)
                    {
                        if (!Selection.Contains(new ActorID(row.Id)))
                            ClickItem(new ActorID(row.Id), plain: true);
                        _contextMenu.Open(new ContextMenuContext(SceneContextMenu.ItemSource, new object[] { new ActorID(row.Id) }, this));
                    }
                    break;
                case RowKind.Group:
                    SceneGroup group = row.Group!;
                    if (scope.Toggled)
                    {
                        _rowsStale = true;
                        if (!_collapsedGroups.Remove(group.Id))
                            _collapsedGroups.Add(group.Id);
                    }
                    else if (scope.DoubleClicked)
                        PingGroup(row.Scene!, group, true);
                    else if (scope.Clicked && (Gui.KeyModifiers & KeyModifiers.Alt) != 0)
                        PingGroup(row.Scene!, group, false);
                    else if (scope.Clicked)
                    {
                        _selectedScene = null;
                        ClickItem(SceneManager.RefOf(row.Scene!, group));
                    }
                    if (rightClicked && !Selection.Contains(SceneManager.RefOf(row.Scene!, group)))
                        ClickItem(SceneManager.RefOf(row.Scene!, group), plain: true);
                    if (rightClicked)
                        _contextMenu.Open(new ContextMenuContext(VisibilityContextMenu.GroupSource, new object[] { group, row.Scene! }, this));
                    break;
                default:
                    if (scope.Toggled || scope.DoubleClicked)
                    {
                        _rowsStale = true;
                        if (!_collapsedScenes.Remove(row.Key!))
                            _collapsedScenes.Add(row.Key!);
                    }
                    else if (scope.Clicked && row.Scene is { } clickedScene)
                    {
                        SelectScene(clickedScene);
                    }
                    if (rightClicked)
                        _contextMenu.Open(new ContextMenuContext(SceneContextMenu.BackgroundSource, row.Scene is { } scene ? new object[] { scene } : Array.Empty<object>(), this));
                    break;
            }
        }

        // A click on an actor or group row: Ctrl toggles it in the selection, Shift selects the visible rows from the anchor
        // (actors and groups), a plain click selects only it.
        private void ClickItem(object item, bool plain = false)
        {
            KeyModifiers modifiers = plain ? KeyModifiers.None : Gui.KeyModifiers;
            if ((modifiers & KeyModifiers.Shift) != 0 && _anchor is not null && RowIndexOf(_anchor) is int from && from >= 0 && RowIndexOf(item) is int to && to >= 0)
            {
                List<object> range = new();
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                    if (ItemOf(_rows[i]) is { } ranged)
                        range.Add(ranged);
                range.Remove(item);
                range.Add(item);
                if ((modifiers & KeyModifiers.Ctrl) != 0)
                    Selection.Set([.. Selection.Objects.Where(o => o is not SceneRef && !range.Contains(o)), .. range]);
                else
                    Selection.Set([.. range]);
            }
            else if ((modifiers & KeyModifiers.Ctrl) != 0)
            {
                if (Selection.Objects.Any(o => o is SceneRef))
                    Selection.Set([.. Selection.Objects.Where(o => o is not SceneRef && !o.Equals(item)), item]);
                else
                    Selection.Toggle(item);
                _anchor = item;
            }
            else if (!plain && !(Selection.Contains(item) && Selection.Count == 1))
            {
                _pendingPlain = item;
                _anchor = item;
            }
            else
            {
                Selection.Set(item);
                _anchor = item;
            }
            _selected = Selection.ActiveActor;
        }

        // Blinks a group's member actors (and its row) together; focus also moves the Scene view to them.
        public static void PingGroup(EditorScene scene, SceneGroup group, bool focus)
        {
            List<ActorID> members = scene.MembersOf(group.Id, true);
            if (focus)
                ActorPing.Focus(members, group.Name, group.Id);
            else
                ActorPing.Ping(members, group.Name, group.Id);
        }

        private static object? ItemOf(Row row) => row.Kind switch
        {
            RowKind.Actor => new ActorID(row.Id),
            RowKind.Group => SceneManager.RefOf(row.Scene!, row.Group!),
            _ => null,
        };

        private int RowIndexOf(object item) => _rows.FindIndex(r => Equals(ItemOf(r), item));

        // An actor or group: icon and name (dim when effectively hidden, bold when effectively locked). Clicking the icon
        // opens the icon picker. Returns the drawn width from the row origin.
        private float DrawName(Painter draw, Row row, int index, float textY, bool selected, bool rowHovered)
        {
            float x = -_scrollX;
            bool hidden;
            bool locked;
            string name;
            ComponentIcon icon;
            bool editable;
            bool composed = false;
            bool inactive = false;
            if (row.Kind == RowKind.Group)
            {
                SceneGroup group = row.Group!;
                hidden = row.ParentHidden || group.Hidden;
                locked = row.ParentLocked || group.Locked;
                name = group.Name;
                icon = EditorIcons.OfGroup(group, row.HasChildren && !_collapsedGroups.Contains(group.Id));
                editable = !locked;
            }
            else
            {
                ActorID actor = new(row.Id);
                hidden = row.ParentHidden || ActorEditorState.IsHidden(actor);
                locked = row.ParentLocked || ActorEditorState.IsLocked(actor);
                name = ActorTree.GetName(actor);
                composed = ArchetypeDriver.IsCompositionActor(actor);
                icon = composed ? new ComponentIcon(Icon.Actor, null, HierarchyStyle.Composed) : PrefabHierarchy.IconOf(actor) ?? EditorIcons.OfActor(actor);
                editable = !composed && !locked;
                inactive = !ActorTree.IsActiveInHierarchy(actor);
            }
            if (hidden || inactive)
                icon = EditorIcons.WithAlpha(icon, inactive ? (byte)80 : (byte)115);
            icon.Draw(draw, new Vector2(x + 7.0f, RowHeight * 0.5f), 13.0f);
            Color32 text = hidden ? Style.Color(StyleColor.TextDim) : Style.Color(selected ? StyleColor.TextSelected : StyleColor.Text);
            bool context = IsContext(row);
            if (context)
                text = Style.Color(StyleColor.TextDim);
            if (inactive)
                text.a = (byte)(text.a * 45 / 100);
            float width;
            using (Gui.Font(locked ? FontStyle.Bold : FontStyle.Default))
            {
                draw.Text(new Vector2(x + 18.0f, textY), text, name);
                width = Gui.MeasureText(name).x;
            }
            float extent = 18.0f + width + 8.0f;
            if (row.Kind == RowKind.Actor)
            {
                extent = PrefabHierarchy.DrawMarks(draw, new ActorID(row.Id), x, extent, textY, RowHeight, rowHovered);
                if (row.HasChildren && !IsFiltering && !_expanded.Contains(row.Id))
                    extent = PrefabHierarchy.DrawCollapsedMark(draw, new ActorID(row.Id), x, extent, textY, RowHeight);
                using (Gui.Id(index))
                    extent = DrawLabels(draw, row, x, extent, textY, rowHovered, inactive);
            }
            if (row.Kind == RowKind.Group)
            {
                int count = CountChildren(row.Scene!, row.Group!);
                if (count > 0)
                {
                    string label = count.ToString();
                    draw.Text(new Vector2(x + extent - 4.0f, textY), Style.Color(StyleColor.TextDim), label);
                    extent += Gui.MeasureText(label).x + 4.0f;
                }
                if (row.Group!.Note.Length > 0)
                {
                    draw.Icon(Icon.Message, new Vector2(x + extent + 2.0f, RowHeight * 0.5f), 11.0f, Style.Color(StyleColor.Accent));
                    extent += 16.0f;
                }
            }
            if (rowHovered)
            {
                if (composed)
                    Gui.Tooltip("A Composition Actor: added and removed by its object (.xco); its transform follows the composition");
                else if (row.Kind == RowKind.Group)
                    Gui.Tooltip(GroupTooltip(row.Scene!, row.Group!));
            }
            if (editable)
            {
                Rect cell = Rect.FromXYWH(x - 2.0f, 1.0f, 18.0f, RowHeight - 2.0f);
                Result hit;
                using (Gui.Id(index))
                    hit = Gui.HitArea("##icon", cell);
                if (hit.Hovered())
                {
                    draw.Rect(cell, Style.Color(StyleColor.Accent), 2.0f);
                    Gui.Tooltip("Click to change the icon");
                }
                if (hit.Clicked())
                {
                    if (row.Kind == RowKind.Group)
                        OpenIconPicker(row.Scene!, row.Group!);
                    else
                        OpenIconPicker(new ActorID(row.Id));
                }
            }
            return extent;
        }

        private static string GroupTooltip(EditorScene scene, SceneGroup group)
        {
            ulong owner = scene.OwnerOf(group);
            string where = owner != 0 ? $"attached to {ActorTree.GetName(new ActorID(owner))}" : "at the scene root";
            string tooltip = $"A group {where}: organizes actors in the editor only (no actor, nothing at runtime).\nMove, Rotate and Scale on the group transform its actors.";
            if (group.Note.Length == 0)
                return tooltip;
            string[] lines = group.Note.Replace("\r", string.Empty).Split('\n');
            return $"{tooltip}\n\nNotes:\n{string.Join("\n", lines.Take(3))}{(lines.Length > 3 ? "\n..." : string.Empty)}";
        }

        private static int CountChildren(EditorScene scene, SceneGroup group) =>
            scene.Groups.Count(f => string.Equals(f.Parent, group.Id, StringComparison.OrdinalIgnoreCase))
            + scene.GroupOf.Values.Count(v => string.Equals(v, group.Id, StringComparison.OrdinalIgnoreCase));

        // A scene (or runtime) header: icon, bold name and the unsaved dot.
        private float DrawSceneRow(Painter draw, Row row, float textY, bool rowHovered)
        {
            EditorScene? scene = row.Scene;
            float x = -_scrollX;
            draw.Icon(scene is null ? Icon.Game : Icon.Scene, new Vector2(x + 7.0f, RowHeight * 0.5f), 13.0f,
                scene is null ? Style.Color(StyleColor.TextDim) : Style.Color(StyleColor.IconWarning));
            string label = scene?.Name ?? "Not saved (runtime)";
            float width;
            using (Gui.Font(FontStyle.Bold))
            {
                draw.Text(new Vector2(x + 18.0f, textY), Style.Color(scene is null || scene.Hidden || IsContext(row) ? StyleColor.TextDim : StyleColor.Text), label);
                width = Gui.MeasureText(label).x;
            }
            float extent = 18.0f + width + 20.0f;
            if (scene is { IsDirty: true })
                draw.CircleFilled(new Vector2(x + 18.0f + width + 10.0f, RowHeight * 0.5f), 3.5f, Style.Color(StyleColor.IconWarning));
            if (scene is not null && scene == SceneManager.Active && SceneManager.Scenes.Count > 1)
            {
                Vector2 text = Gui.MeasureText("active");
                Rect chip = Rect.FromXYWH(x + extent, 2.0f, text.x + 10.0f, RowHeight - 4.0f);
                draw.Rect(chip, HierarchyStyle.ActiveChipBorder, 3.0f);
                draw.Text(new Vector2(chip.min.x + 5.0f, textY), HierarchyStyle.ActiveChip, "active");
                extent += chip.Width + 6.0f;
            }
            string? waiting = null;
            if (scene is not null && SceneManager.Scenes.Count > 1 && scene.Settings.IsUsed)
            {
                waiting = SceneManager.WaitingReason(scene);
                string state = waiting is null ? "In Use" : "Waiting";
                float chipWidth = Gui.MeasureText(state).x + 10.0f;
                Rect chip = Rect.FromXYWH(x + extent, 2.0f, chipWidth, RowHeight - 4.0f);
                Color32 color = waiting is null ? AssetIndex.MoodColor : Style.Color(StyleColor.TextDim);
                if (x + extent + chipWidth > _nameWidth)
                {
                    draw.Icon(Icon.Lighting, new Vector2(chip.min.x + 6.0f, RowHeight * 0.5f), 12.0f, color);
                    chipWidth = 12.0f;
                }
                else
                {
                    draw.Rect(chip, color, 3.0f);
                    draw.Text(new Vector2(chip.min.x + 5.0f, textY), color, state);
                }
                extent += chipWidth + 6.0f;
            }
            if (rowHovered)
                Gui.Tooltip(scene is null ? "Actors no scene owns (created by scripts or tests); they aren't saved"
                    : (scene.Path ?? "Not saved to a file yet") + (scene == SceneManager.Active ? " (active: new actors go here)" : string.Empty)
                        + (SceneManager.Scenes.Count < 2 || !scene.Settings.IsUsed ? string.Empty : "\n" + (waiting ?? "Its pipeline and mood are in use.")));
            return extent;
        }

        // One state cell (lock or visibility) of a row: the row's own state, subdued when a parent overrides it.
        private void DrawCell(Painter draw, Rect cell, Column column, Row row, bool rowHovered)
        {
            bool own;
            bool overridden;
            switch (row.Kind)
            {
                case RowKind.Actor:
                    ActorID actor = new(row.Id);
                    if (column.IsLock && ArchetypeDriver.IsCompositionActor(actor))
                    {
                        draw.Icon(Icon.Link, cell.Center, 12.0f, HierarchyStyle.Composed);
                        if (Gui.HitArea("##cell", cell).Hovered())
                            Gui.Tooltip("Joined to its archetype by a Jointer; it can't be locked");
                        return;
                    }
                    own = column.IsLock ? ActorEditorState.IsLocked(actor) : ActorEditorState.IsHidden(actor);
                    overridden = column.IsLock ? row.ParentLocked : row.ParentHidden;
                    break;
                case RowKind.Group:
                    own = column.IsLock ? row.Group!.Locked : row.Group!.Hidden;
                    overridden = column.IsLock ? row.ParentLocked : row.ParentHidden;
                    break;
                default:
                    if (row.Scene is not { } scene)
                        return;
                    own = column.IsLock ? scene.Locked : scene.Hidden;
                    overridden = false;
                    break;
            }

            Result hit = Gui.HitArea("##cell", cell);
            bool cellHovered = hit.Hovered();
            Icon on = column.IsLock ? Icon.Lock : Icon.EyeOff;
            Icon off = column.IsLock ? Icon.Unlock : Icon.Eye;
            Rect inset = Rect.FromXYWH(cell.min.x + 1.0f, cell.min.y + 1.0f, cell.Width - 2.0f, cell.Height - 2.0f);
            if (own && !overridden)
            {
                draw.RectFilled(inset, column.IsLock ? HierarchyStyle.LockCell : HierarchyStyle.HiddenCell, 2.0f);
                draw.RectFilled(Rect.FromXYWH(inset.min.x, inset.max.y - 2.0f, inset.Width, 2.0f), column.IsLock ? HierarchyStyle.LockLine : HierarchyStyle.HiddenLine);
                draw.Icon(on, cell.Center, 12.0f, column.IsLock ? HierarchyStyle.Lock : HierarchyStyle.Hidden);
            }
            else if (own)
            {
                draw.RectFilled(inset, column.IsLock ? HierarchyStyle.LockMutedCell : HierarchyStyle.HiddenMutedCell, 2.0f);
                draw.Icon(on, cell.Center, 12.0f, column.IsLock ? HierarchyStyle.LockMuted : HierarchyStyle.HiddenMuted);
            }
            else if (overridden)
            {
                draw.Icon(off, cell.Center, 12.0f, cellHovered ? HierarchyStyle.Unset : HierarchyStyle.Overridden);
            }
            else if (rowHovered || cellHovered)
            {
                draw.Icon(off, cell.Center, 12.0f, cellHovered ? HierarchyStyle.UnsetHover : HierarchyStyle.Unset);
            }
            if (cellHovered)
                Gui.Tooltip(CellTooltip(column, row, own, overridden));
            if (hit.Clicked())
                Toggle(column, row, !own);
        }

        private static string CellTooltip(Column column, Row row, bool own, bool overridden)
        {
            string what = row.Kind switch { RowKind.Group => "group", RowKind.Scene => "scene", _ => "actor" };
            string state = column.IsLock ? (own ? $"Locked {what}: click to unlock" : $"Click to lock the {what}")
                : (own ? $"Hidden {what}: click to show it in the Scene view" : $"Click to hide the {what} in the Scene view");
            return overridden ? state + (column.IsLock ? "\nA parent is locked, which locks it anyway" : "\nA parent is hidden, which hides it anyway") : state;
        }

        private static void Toggle(Column column, Row row, bool on)
        {
            switch (row.Kind)
            {
                case RowKind.Actor:
                    ActorID actor = new(row.Id);
                    IReadOnlyList<ActorID> targets = Selection.Contains(actor) ? Selection.Actors : new[] { actor };
                    if (column.IsLock)
                        ActorEditorState.SetLocked(targets, on);
                    else
                        ActorEditorState.SetHidden(targets, on);
                    break;
                case RowKind.Group:
                    if (column.IsLock)
                        SceneManager.SetGroupLocked(row.Scene!, row.Group!, on);
                    else
                        SceneManager.SetGroupHidden(row.Scene!, row.Group!, on);
                    break;
                default:
                    if (row.Scene is not { } scene)
                        return;
                    if (column.IsLock)
                        SceneManager.SetSceneLocked(scene, on);
                    else
                        SceneManager.SetSceneHidden(scene, on);
                    break;
            }
        }

        // The name column's horizontal scroll bar, shown while the widest row overflows it.
        private void DrawScrollBar()
        {
            float range = _maxExtent - _nameWidth;
            if (range <= 1.0f || _nameWidth <= 0.0f)
                return;
            using var canvas = Gui.Canvas("##hierarchy_hscroll", new Vector2(0.0f, ScrollBarHeight));
            Painter draw = canvas.Draw;
            Rect track = Rect.FromXYWH(0.0f, 0.0f, _nameWidth, ScrollBarHeight);
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, ScrollBarHeight), Style.Color(StyleColor.TopBarBg));
            float thumbWidth = MathF.Max(24.0f, _nameWidth * _nameWidth / _maxExtent);
            float travel = MathF.Max(_nameWidth - thumbWidth, 1.0f);
            Result hit = Gui.HitArea("##track", track);
            if ((hit & Result.Active) != 0)
                _scrollX = Math.Clamp((Gui.MousePosition.x - thumbWidth * 0.5f) / travel, 0.0f, 1.0f) * range;
            float thumbX = _scrollX / range * travel;
            Color32 thumb = Style.Color((hit & Result.Active) != 0 ? StyleColor.Accent : hit.Hovered() ? StyleColor.ButtonHover : StyleColor.Button);
            draw.RectFilled(Rect.FromXYWH(thumbX, 2.0f, thumbWidth, ScrollBarHeight - 4.0f), thumb, 3.0f);
        }
    }
}
