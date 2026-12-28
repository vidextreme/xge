// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.ui;

namespace xgEditor.CoreCLR
{
    // The UI Designer (Center slot): one .xui at a time. Left the palette, the elements and the slots, in the middle the
    // document as the game draws it, right what is selected. Opening another document with unsaved changes asks first.
    [PanelTool("UI Designer", Icon = "UIDocument", Unique = true, Priority = 8, Tooltip = "Edit .xui UI Documents")]
    public sealed partial class UIDesignerPanel : Panel, IPanelTool, IPersistentPanel
    {
        private const float RowHeight = 22.0f;
        private const float BarHeight = 28.0f;
        private const float StatusHeight = 24.0f;
        private const float SplitterWidth = 5.0f;
        private const float DefaultLeft = 262.0f;
        private const float DefaultRight = 370.0f;

        private readonly ContextMenuHost _menu = new("##ui_menu");
        private readonly List<string> _selected = new();
        private float _leftWidth = DefaultLeft;
        private float _rightWidth = DefaultRight;
        private string? _pendingPath;
        private string _state = "Normal";

        public UIDesignerPanel()
        {
            UndoCommands.Override = ChoreoUndoSource.InPlay;
            _graph = new ChoreoGraphView(this, this);
            _graphCards = [new ChoreoHostCards("Elements of the UI Document. Drag one onto the page for the Steps that fit", Icon.Hierarchy, UILook.LayoutColor, () => DrawElements(0.0f))];
        }

        public override string Title => "UI Designer";
        public override string? MenuPath => "General/UI Designer";
        public override DockSlot Slot => DockSlot.Center;
        public override Icon PanelIcon => Icon.UIDocument;
        public override PanelFlags Flags => PanelFlags.NoPadding | PanelFlags.NoScrollbar;

        public int InstanceIndex { get; set; }
        public UIDocumentDriver? Driver { get; private set; }
        private UIDocumentData Document => Driver!.Data;
        private UITheme Theme => Driver!.Theme;

        // The selected elements, the last one clicked at the end.
        private List<UIElementData> Selected => _selected.Select(id => Document.Find(id)).OfType<UIElementData>().ToList();
        private UIElementData? Active => _selected.Count > 0 ? Document.Find(_selected[^1]) : null;

        public ToolUsability OnSelectItems(object[] selection) => ToolUsability.Usable;

        // ------------------------------------------------------------
        // Opening
        // ------------------------------------------------------------

        public static UIDesignerPanel Open(string path)
        {
            bool wasOpen = ImUI.RegisteredPanels.OfType<UIDesignerPanel>().Any(p => p.IsOpen);
            UIDesignerPanel panel = Open<UIDesignerPanel>();
            if (!wasOpen)
                panel.Dock();
            panel.Edit(path);
            panel.Focus();
            return panel;
        }

        public JsonObject? SaveState()
        {
            JsonObject state = new()
            {
                ["leftWidth"] = _leftWidth, ["rightWidth"] = _rightWidth, ["leftTab"] = _leftTab, ["rightTab"] = _rightTab,
                ["resolution"] = _resolution, ["backdrop"] = _backdrop, ["snap"] = _snap,
            };
            if (Driver is { } driver)
                state["asset"] = driver.Path;
            state["graph"] = _graph.SaveState();
            state["showGraph"] = _showGraph;
            return state;
        }

        public void LoadState(JsonObject state)
        {
            _leftWidth = LayoutState.Number(state, "leftWidth", DefaultLeft);
            _rightWidth = LayoutState.Number(state, "rightWidth", DefaultRight);
            _leftTab = LayoutState.Integer(state, "leftTab", 0);
            _rightTab = LayoutState.Integer(state, "rightTab", 0);
            _resolution = Math.Clamp(LayoutState.Integer(state, "resolution", 0), 0, _resolutions.Length - 1);
            _backdrop = Math.Clamp(LayoutState.Integer(state, "backdrop", 0), 0, _backdrops.Length - 1);
            _snap = state["snap"] is not JsonValue snap || !snap.TryGetValue(out bool on) || on;
            string asset = LayoutState.Text(state, "asset");
            if (asset.Length > 0 && ProjectService.Assets is { } assets && File.Exists(assets.FullPath(asset)))
                Edit(asset);
            if (state["graph"] is JsonObject graph)
            {
                graph.Remove("asset");
                _graph.LoadState(graph);
            }
            _showGraph = state["showGraph"] is JsonValue shown && shown.TryGetValue(out bool graphOn) && graphOn;
        }

        public void Edit(string path)
        {
            if (Driver is { } current && string.Equals(current.Path, path, StringComparison.OrdinalIgnoreCase))
                return;
            if (Driver is not { HasPendingChanges: true } unsaved)
            {
                Switch(path);
                return;
            }
            _pendingPath = path;
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Unsaved UI Document",
                Message = $"{unsaved.Name} has unsaved changes.",
                Detail = "Save them before opening the other document?",
                YesLabel = "Save",
                AltLabel = "Discard",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.UIDocument, rect.Center, 28.0f, AssetIndex.UIDocumentColor),
                Confirm = () =>
                {
                    Driver?.Apply();
                    Switch(_pendingPath);
                },
                Alt = () => Switch(_pendingPath),
            });
        }

        private void Switch(string? path)
        {
            if (path is null)
                return;
            CloseDocument();
            Driver = new UIDocumentDriver(path);
            Driver.Restored += Prune;
            _fit = true;
            Select(Document.Root);
            Debug.Log($"[UI] Editing {path}");
        }

        private void CloseDocument()
        {
            DropView();
            DropGraphView();
            _graph.Close();
            _preview = false;
            _selected.Clear();
            _hidden.Clear();
            _previewed.Clear();
            _state = "Normal";
            if (Driver is { } driver)
            {
                driver.Restored -= Prune;
                driver.Dispose();
            }
            Driver = null;
        }

        protected override void OnDestroy() => CloseDocument();
        protected override void OnDisable()
        {
            DropView();
            if (!GraphPreviewsNow)
                DropGraphView();
            ChoreoGraphView.Hide();
        }

        private bool GraphPreviewsNow => Driver is { Error: null } && GraphPreviews;

        // ------------------------------------------------------------
        // Selecting and editing
        // ------------------------------------------------------------

        private void Select(params UIElementData[] elements)
        {
            _selected.Clear();
            _selected.AddRange(elements.Select(e => e.Id));
            _reveal = true;
            if (Active is not { } active || !StatesOf(active).Contains(_state))
                _state = "Normal";
        }

        private void ToggleSelected(UIElementData element)
        {
            if (!_selected.Remove(element.Id))
                _selected.Add(element.Id);
        }

        // Drops what no longer exists from the selection.
        private void Prune()
        {
            _selected.RemoveAll(id => Document.Find(id) is null);
            if (_selected.Count == 0)
                _selected.Add(Document.Root.Id);
        }

        // Selected elements that aren't inside another selected one, without the root.
        private List<UIElementData> Movable()
        {
            List<UIElementData> all = Selected;
            return all.Where(e => !ReferenceEquals(e, Document.Root) && !all.Any(o => !ReferenceEquals(o, e) && o.All().Contains(e))).ToList();
        }

        // Every edit goes through here. It returns why it was refused, or null.
        private void Do(string label, Func<string?> change)
        {
            if (Driver is not { Error: null } driver)
                return;
            using (ChoreoUndoSource.Current?.Group(label))
            {
                if (change() is { } refused)
                    Refuse(refused);
                driver.Changed();
            }
            Prune();
        }

        private void Do(string label, Action change) => Do(label, () =>
        {
            change();
            return null;
        });

        private string _refused = string.Empty;
        private int _refusedAt;

        private void Refuse(string why)
        {
            _refused = char.ToUpperInvariant(why[0]) + why[1..];
            _refusedAt = Environment.TickCount;
        }

        // The same edit on every selected element it fits.
        private void Each(string label, Func<UIElementData, bool> fits, Func<UIElementData, string?> change) => Do(label, () =>
        {
            string? refused = null;
            foreach (UIElementData element in Selected.Where(fits))
                refused = change(element) ?? refused;
            return refused;
        });

        private void SetValue(UIPropertyDef def, JsonNode? value)
        {
            string state = def.Has(UIPropertyFlags.Styled) ? _state : "Normal";
            Each(value is null ? $"Revert {def.Label}" : $"Set {def.Label}", e => def.IsFor(e.Type), e => UIEdit.Set(Document, e, state, def.Name, value, Theme));
        }

        private void AddElement(UIElementType type, UIElementData? into = null, int index = -1, Vector2? at = null, Action<UIElementData>? fill = null)
        {
            UIElementData made = UIEdit.Create(Document, type);
            fill?.Invoke(made);
            if (into is null)
            {
                into = Active ?? Document.Root;
                if (!UICatalog.HoldsChildren(into.Type))
                {
                    UIElementData parent = Document.ParentOf(into) ?? Document.Root;
                    index = parent.Children.IndexOf(into) + 1;
                    into = parent;
                }
            }
            UIElementData target = into;
            Do($"Add {UILook.NameOf(type)}", () =>
            {
                if (target.Type == UIElementType.Canvas && at is { } place)
                    UIEdit.Drag(made, true, false, place.x, place.x, 0.0f);
                if (target.Type == UIElementType.Canvas && at is { } down)
                    UIEdit.Drag(made, true, true, down.y, down.y, 0.0f);
                return UIEdit.Insert(Document, target, made, index);
            });
            if (Document.Find(made.Id) is not null)
                Select(made);
        }

        private void RemoveSelected()
        {
            List<UIElementData> gone = Movable();
            if (gone.Count == 0)
                return;
            UIElementData? next = Document.ParentOf(gone[^1]);
            Do(gone.Count == 1 ? $"Remove {gone[0].Title}" : $"Remove {gone.Count} Elements", () =>
            {
                foreach (UIElementData element in gone)
                    UIEdit.Remove(Document, element);
            });
            if (next is not null && Document.Find(next.Id) is not null)
                Select(next);
        }

        private void DuplicateSelected()
        {
            List<UIElementData> made = new();
            List<UIElementData> sources = Movable();
            if (sources.Count == 0)
                return;
            Do(sources.Count == 1 ? $"Duplicate {sources[0].Title}" : $"Duplicate {sources.Count} Elements", () => made.AddRange(sources.Select(e => UIEdit.Duplicate(Document, e)).OfType<UIElementData>()));
            Select(made.ToArray());
        }

        private static JsonArray? _copied;

        private void CopySelected()
        {
            if (Movable() is { Count: > 0 } elements)
                _copied = new JsonArray(elements.Select(e => (JsonNode?)e.Write()).ToArray());
        }

        private void Paste()
        {
            if (_copied is null)
                return;
            UIElementData into = Active ?? Document.Root;
            if (!UICatalog.HoldsChildren(into.Type))
                into = Document.ParentOf(into) ?? Document.Root;
            List<UIElementData> made = new();
            Do("Paste", () =>
            {
                string? refused = null;
                foreach (JsonNode? json in _copied)
                {
                    UIElementData copy = UIEdit.CopyOf(Document, UIElementData.Read(json!.DeepClone().AsObject()));
                    refused = UIEdit.Insert(Document, into, copy) ?? refused;
                    made.Add(copy);
                }
                return refused;
            });
            Select(made.ToArray());
        }

        private void WrapSelected(UIElementType type)
        {
            UIElementData? wrapper = null;
            Do($"Wrap in {type}", () => UIEdit.Wrap(Document, Movable(), type, out wrapper));
            if (wrapper is not null)
                Select(wrapper);
        }

        private void RenameElement(UIElementData element) => RenameDialog.Open(new RenameRequest
        {
            Title = "Rename Element",
            Context = $"in {Driver!.Name}",
            Name = element.Title,
            DrawPreview = (draw, rect) => draw.Icon(UILook.IconOf(element.Type), rect.Center, 28.0f, UILook.ColorOf(element.Type)),
            Validate = name => name.Trim().Length == 0 ? "Enter a name" : Document.Elements.Any(e => e.Id != element.Id && e.Name == name.Trim()) ? "This name is taken" : null,
            Commit = name =>
            {
                Do($"Rename {element.Title}", () => UIEdit.Rename(Document, element, name));
                return null;
            },
        });

        // Puts an element and what is in it into a document of its own, which takes its place.
        private void SaveAsDocument(UIElementData element)
        {
            int slash = Driver!.Path.LastIndexOf('/');
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save as UI Document",
                Context = element.Title,
                Name = element.Title,
                Extension = UIFiles.DocumentExtension,
                Folder = slash > 0 ? Driver.Path[..slash] : AssetIndex.RootFolder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.UIDocument, rect.Center, 28.0f, AssetIndex.UIDocumentColor),
                Commit = path =>
                {
                    if (CreateDocument(path, UIEdit.Extract(Document, element)) is not { Length: > 0 } guid)
                        return "The document couldn't be saved (see the Console)";
                    Do($"Save {element.Title} as UI Document", () => UIEdit.UseDocument(Document, element, guid));
                    return null;
                },
            });
        }

        private static string? CreateDocument(string path, UIDocumentData data)
        {
            int slash = path.LastIndexOf('/');
            string? made = ProjectService.Assets?.CreateAsset(path[..slash], path[(slash + 1)..], UIAssetFiles.ToText(data.Write()));
            return made is null ? null : ProjectService.Assets?.GuidOf(made);
        }

        private void OpenMenu(string source, ContextMenuTarget target, Action<ContextMenu> fill) =>
            _menu.Open(new ContextMenuContext(source, Array.Empty<object>(), new ChoreoMenu(target, fill)));

        private void ElementMenu(ContextMenu menu)
        {
            bool root = Active is null || ReferenceEquals(Active, Document.Root);
            List<UIElementData> movable = Movable();
            bool neighbours = movable.Count > 0 && movable.All(e => Document.ParentOf(e) == Document.ParentOf(movable[0]));
            menu.Item("Rename...", Icon.Font, () => RenameElement(Active!), enabled: Active is not null, tooltip: "Scripts find an element by its name");
            menu.Item("Duplicate", Icon.Duplicate, DuplicateSelected, enabled: !root, shortcut: "Ctrl+D");
            menu.Item("Copy", Icon.Copy, CopySelected, enabled: !root, shortcut: "Ctrl+C");
            menu.Item("Paste", Icon.Paste, Paste, enabled: _copied is not null, shortcut: "Ctrl+V");
            menu.Separator();
            foreach (UIElementType type in new[] { UIElementType.Row, UIElementType.Column, UIElementType.Stack, UIElementType.Canvas })
                menu.Item($"Wrap in {type}", UILook.IconOf(type), () => WrapSelected(type), enabled: neighbours,
                    tooltip: neighbours ? $"Puts the selected elements into a new {type}" : "Select elements of the same container");
            menu.Item("Save as UI Document...", Icon.UIDocument, () => SaveAsDocument(movable[0]), enabled: movable.Count == 1,
                tooltip: "Saves it as a document of its own, which can be used in other documents too");
            if (Active is { Type: UIElementType.Document, Document.Length: > 0 } nested && ProjectService.Assets?.PathOf(nested.Document) is { } path)
                menu.Item("Open Its Document", Icon.UIDocument, () => Edit(path));
            menu.Separator();
            menu.Item("Remove", Icon.Trash, RemoveSelected, enabled: !root, shortcut: "Del");
        }

        private void OpenElementMenu()
        {
            if (Active is { } active)
                OpenMenu("ui.element", _selected.Count > 1 ? new ContextMenuTarget(Icon.Stack, $"{_selected.Count} Elements")
                    : new ContextMenuTarget(UILook.IconOf(active.Type), active.Title, UILook.NameOf(active.Type), UILook.ColorOf(active.Type)), ElementMenu);
        }

        // ------------------------------------------------------------
        // Frame
        // ------------------------------------------------------------

        protected override void OnGUI()
        {
            if (Driver is { } gone && ProjectService.Assets is { } assets && assets.GuidOf(gone.Path) is null && !File.Exists(assets.FullPath(gone.Path)))
                CloseDocument();
            if (Gui.AvailableSize.x <= 1.0f || Gui.AvailableSize.y <= 1.0f)
                return;
            ChoreoUndoSource.SampleInput();
            if (Driver is not null)
                RunHookStep();
            _showGraph = ChoreoGraphView.Tabs("##ui_modes", _showGraph ? 1 : 0, "Canvas", "Choreo Graph") == 1;
            if (_showGraph)
            {
                DrawGraph();
                _menu.OnGUI();
                ReleaseDrag();
                return;
            }
            DrawToolbar();
            float bodyHeight = MathF.Max(Gui.AvailableSize.y - StatusHeight - 4.0f, 160.0f);
            float total = Gui.AvailableSize.x;
            float left = Math.Clamp(_leftWidth, 200.0f, MathF.Max(total * 0.35f, 200.0f));
            using (var body = Gui.ScrollArea("##ui_body", new Vector2(0.0f, bodyHeight), ScrollAreaFlags.NoScrollbars))
            using (Gui.Horizontal(0.0f))
            {
                DrawLeft(left - SideTabs.StripSize, bodyHeight);
                if (Gui.SplitterVertical("##ui_split_left", ref left, 200.0f, MathF.Max(total * 0.35f, 200.0f)))
                    _leftWidth = left;
                float rest = total - left - SplitterWidth;
                float center = MathF.Max(rest - _rightWidth - SplitterWidth, 200.0f);
                using (var area = Gui.ScrollArea("##ui_center", new Vector2(center, bodyHeight), ScrollAreaFlags.NoScrollbars))
                {
                    if (area.IsOpen)
                        DrawCenter(new Vector2(Gui.AvailableSize.x, bodyHeight));
                }
                if (Gui.SplitterVertical("##ui_split_right", ref center, 200.0f, MathF.Max(rest - SplitterWidth - 280.0f, 200.0f)))
                    _rightWidth = MathF.Max(rest - center - SplitterWidth, 280.0f);
                DrawRight(bodyHeight);
            }
            DrawStatus();
            _menu.OnGUI();
            ReleaseDrag();
            if (Driver is { Error: null } && ImUI.FocusedPanel == this)
                Keys();
        }

        private void ReleaseDrag()
        {
            if (!_draggingPalette || Gui.MouseDown())
                return;
            _draggingPalette = false;
            DragPayload.Release();
        }

        private void DrawToolbar()
        {
            using var canvas = Gui.Canvas("##ui_toolbar", new Vector2(Gui.AvailableSize.x, BarHeight));
            Painter draw = canvas.Draw;
            float width = canvas.Size.x;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, BarHeight), Style.Color(StyleColor.ToolbarBg));
            float x = EditorToolbar.Name(draw, Icon.UIDocument, AssetIndex.UIDocumentColor, Driver?.Name ?? "UI Designer", Driver?.Path, Driver?.HasPendingChanges == true);
            if (Driver is not { Error: null } driver)
                return;
            EditorToolbar.File(draw, ref x, driver.HasPendingChanges, "the document", driver.Apply, driver.Revert, SaveAs);
            ChoreoGraphView.ToolbarGap(draw, ref x);
            (string name, int w, int h) = _resolutions[_resolution];
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##resolution", Icon.TwoD, $"{w} x {h}, {name}", "The screen it is shown on"))
                OpenMenu("ui.resolution", new ContextMenuTarget(Icon.TwoD, "Resolution"), menu => menu.List("Screens", _resolutions.Select((r, i) =>
                    new ContextMenu.ListItem($"{r.Width} x {r.Height}", Icon.TwoD, () => (_resolution, _fit) = (i, true), Tooltip: i == _resolution ? "Shown now" : null, Hint: r.Name)).ToList(), 12));
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##backdrop", Icon.Image, _backdrops[_backdrop].Name, "What is behind the UI here. The game shows its scene"))
                OpenMenu("ui.backdrop", new ContextMenuTarget(Icon.Image, "Backdrop"), menu => menu.List("Backdrops", _backdrops.Select((b, i) =>
                    new ContextMenu.ListItem(b.Name, Icon.Image, () => _backdrop = i, Tooltip: b.Tooltip)).ToList()));
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##safe", Icon.None, "Safe Area", "Shows a screen with a notch and rounded corners. Elements with Safe Area on keep clear of them", _safeArea, dot: ToggleDot.Check))
                _safeArea = !_safeArea;
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##snap", Icon.Magnet, "Snap", "Dragged edges and centers stick to those of the neighbours. Hold Ctrl for the opposite", _snap, dot: ToggleDot.Check))
                _snap = !_snap;
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##fit", Icon.None, "Fit View", "Shows the whole screen (F)"))
                _fit = true;
            float right = width - MathF.Ceiling(Gui.MeasureText("Preview").x) - 42.0f;
            if (right > x && ChoreoGraphView.ToolbarButton(draw, ref right, "##preview", Icon.Play, "Preview", "Mouse and keys go to the UI, as in the game. Its events are only named below", _preview, dot: ToggleDot.Check))
                SetPreview(!_preview);
        }

        private void SetPreview(bool on)
        {
            _preview = on;
            _lastEvent = string.Empty;
            _ui?.ClearFocus();
            _shownVersion = -1;
        }

        public void SaveAs()
        {
            if (Driver is not { Error: null } driver)
                return;
            int slash = driver.Path.LastIndexOf('/');
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save UI Document As",
                Context = driver.Path,
                Name = driver.Name + " copy",
                Extension = UIFiles.DocumentExtension,
                Folder = slash > 0 ? driver.Path[..slash] : AssetIndex.RootFolder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.UIDocument, rect.Center, 28.0f, AssetIndex.UIDocumentColor),
                Commit = path => driver.SaveAs(path) ? null : "The document couldn't be saved (see the Console)",
            });
        }

        private void DrawStatus()
        {
            using var canvas = Gui.Canvas("##ui_status", new Vector2(Gui.AvailableSize.x, StatusHeight - 2.0f));
            Painter draw = canvas.Draw;
            draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, canvas.Size.x, canvas.Size.y), Style.Color(StyleColor.HeaderBg));
            if (Driver is not { Error: null })
                return;
            float y = MathF.Round((canvas.Size.y - Gui.MeasureText("A").y) * 0.5f);
            bool refused = _refused.Length > 0 && Environment.TickCount - _refusedAt < 4000;
            string text = refused ? _refused : _preview ? _lastEvent.Length > 0 ? _lastEvent : "Preview: the mouse and the arrow keys, Enter and Esc go to the UI"
                : _selected.Count > 1 ? $"{_selected.Count} selected" : Active is { } active ? $"{active.Title}, {UILook.NameOf(active.Type)}" : "Ready";
            draw.Text(new Vector2(10.0f, y), Style.Color(refused ? StyleColor.IconWarning : StyleColor.TextDim), text);
            string keys = $"Wheel: zoom    Middle or right drag: pan    {_zoom * 100.0f:0}%";
            float w = Gui.MeasureText(keys).x;
            if (w + Gui.MeasureText(text).x + 40.0f < canvas.Size.x)
                draw.Text(new Vector2(canvas.Size.x - w - 10.0f, y), Style.Color(StyleColor.TextDim), keys);
        }

        private void Keys()
        {
            InputState input = Gui.InputState;
            if (input.WantTextInput || input.PopupOpen || _menu.IsOpen)
                return;
            if (_preview)
            {
                PreviewKeys();
                return;
            }
            KeyModifiers mods = Gui.KeyModifiers;
            if (mods == KeyModifiers.Ctrl)
            {
                if (Gui.KeyPressed(Key.C, false))
                    CopySelected();
                else if (Gui.KeyPressed(Key.X, false))
                {
                    CopySelected();
                    RemoveSelected();
                }
                else if (Gui.KeyPressed(Key.V, false))
                    Paste();
                else if (Gui.KeyPressed(Key.D, false))
                    DuplicateSelected();
                return;
            }
            if (mods is not (KeyModifiers.None or KeyModifiers.Shift))
                return;
            float step = mods == KeyModifiers.Shift ? 10.0f : 1.0f;
            Vector2 nudge = new((Gui.KeyPressed(Key.Right) ? step : 0.0f) - (Gui.KeyPressed(Key.Left) ? step : 0.0f), (Gui.KeyPressed(Key.Down) ? step : 0.0f) - (Gui.KeyPressed(Key.Up) ? step : 0.0f));
            if (nudge.x != 0.0f || nudge.y != 0.0f)
                Nudge(nudge);
            if (mods != KeyModifiers.None)
                return;
            if (Gui.KeyPressed(Key.Delete, false))
                RemoveSelected();
            else if (Gui.KeyPressed(Key.F2, false) && Active is { } named)
                RenameElement(named);
            else if (Gui.KeyPressed(Key.F, false))
                _fit = true;
            else if (Gui.KeyPressed(Key.Escape, false) && _drag == DragKind.None && Active is { } active && Document.ParentOf(active) is { } parent)
                Select(parent);
        }

        // Arrow keys: in a Canvas they move, elsewhere they change the order.
        private void Nudge(Vector2 by)
        {
            List<UIElementData> elements = Movable();
            if (elements.Count == 0)
                return;
            Do(elements.Count == 1 ? $"Move {elements[0].Title}" : $"Move {elements.Count} Elements", () =>
            {
                foreach (UIElementData element in elements)
                {
                    if (Document.ParentOf(element) is not { } parent)
                        continue;
                    if (parent.Type == UIElementType.Canvas)
                    {
                        float x = Document.RightToLeft ? -by.x : by.x;
                        UIEdit.Drag(element, true, false, x, x, 0.0f);
                        UIEdit.Drag(element, true, true, by.y, by.y, 0.0f);
                    }
                    else if (elements.Count == 1)
                        UIEdit.Move(Document, element, parent, Math.Max(parent.Children.IndexOf(element) + (by.x + by.y > 0.0f ? 1 : -1), 0));
                }
            });
        }
    }

    // The start of the toolbar of an asset editor: what is open, and saving it.
    internal static class EditorToolbar
    {
        public static float Name(Painter draw, Icon icon, Color32 color, string name, string? path, bool unsaved)
        {
            draw.Icon(icon, new Vector2(16.0f, 14.0f), 15.0f, color);
            float x = 28.0f;
            using (Gui.Font(FontStyle.Bold))
            {
                Vector2 size = Gui.MeasureText(name);
                draw.Text(new Vector2(x, MathF.Round(14.0f - size.y * 0.5f)), Style.Color(StyleColor.Text), name);
                if (path is not null && Gui.HitArea("##name", Rect.FromXYWH(4.0f, 2.0f, x + size.x, 24.0f)).Hovered())
                    Gui.Tooltip(unsaved ? $"{path}\nUnsaved changes" : path);
                x += size.x + 6.0f;
            }
            if (unsaved)
                draw.CircleFilled(new Vector2(x + 3.0f, 14.0f), 3.5f, Style.Color(StyleColor.IconWarning));
            return x + 14.0f;
        }

        public static void File(Painter draw, ref float x, bool unsaved, string what, Action save, Action revert, Action saveAs)
        {
            ChoreoGraphView.ToolbarGap(draw, ref x);
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##save", Icon.Save, "Save", unsaved ? $"Write {what}" : "No unsaved changes", false, unsaved, dot: unsaved ? ToggleDot.Accent : ToggleDot.None))
                save();
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##revert", Icon.None, "Revert", "Drop the unsaved changes. Undo brings them back", false, unsaved))
                using (ChoreoUndoSource.Current?.Group("Revert"))
                    revert();
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##save_as", Icon.None, "Save As...", "Save a copy and edit it"))
                saveAs();
            ChoreoGraphView.ToolbarGap(draw, ref x);
            UndoSystem? undo = ChoreoUndoSource.Current;
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##undo", Icon.Undo, null, undo is { Cursor: > 0 } ? $"Undo {undo.Entries[undo.Cursor - 1].Label} (Ctrl+Z)" : "Nothing to undo", false, undo?.CanUndo == true))
                undo!.Undo();
            if (ChoreoGraphView.ToolbarButton(draw, ref x, "##redo", Icon.Redo, null, undo is { CanRedo: true } && undo.Cursor < undo.Entries.Count ? $"Redo {undo.Entries[undo.Cursor].Label} (Ctrl+Shift+Z)" : "Nothing to redo", false, undo?.CanRedo == true))
                undo!.Redo();
        }
    }
}
