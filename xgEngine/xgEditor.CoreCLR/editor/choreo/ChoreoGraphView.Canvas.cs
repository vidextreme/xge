// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The graph itself: its nodes and wires as the canvas shows them, selection, and the actions on them.
    public sealed partial class ChoreoGraphView
    {
        private const int RebuildMs = 500;
        // The canvas id of a Lives With link, before the id of the node that has it.
        private const string LifePrefix = "lives:";

        private enum ItemKind
        {
            None,
            Slot,
            Entry,
            Page,
        }

        // What is selected in the left column; it takes the Inspector while no node is.
        private readonly record struct Item(ItemKind Kind, string Id);

        // A slot dragged from the left column onto a Step.
        private sealed record SlotDrag(string Slot);

        private readonly ChoreoPlayView _play = new();
        private (int Version, int Catalog, string Page) _builtFor = (-1, -1, string.Empty);
        private long _builtAt;
        private Item _item;
        private (string[] Nodes, string? Wire, string? Area, Item Item, string Page) _selected = (Array.Empty<string>(), null, null, default, string.Empty);
        private bool _quiet;
        private bool _boxSelected;

        // ------------------------------------------------------------
        // Selection
        // ------------------------------------------------------------

        private void SilentSelect(IEnumerable<string> nodes, string? wire = null, string? area = null)
        {
            _quiet = true;
            _canvas.Select(nodes, wire, area);
            _quiet = false;
            _selected = (_canvas.SelectedNodes.ToArray(), _canvas.SelectedWire, _canvas.SelectedArea, _item, _page);
        }

        private void SelectItem(ItemKind kind, string id)
        {
            _quiet = true;
            _canvas.ClearSelection();
            _quiet = false;
            _item = new Item(kind, id);
            _rightTab = 0;
            RecordSelection();
        }

        // Selecting is an undo step of the panel, like in the rest of the editor.
        private void RecordSelection()
        {
            var before = _selected;
            var after = (_canvas.SelectedNodes.ToArray(), _canvas.SelectedWire, _canvas.SelectedArea, _item, _page);
            _selected = after;
            if (Driver is not { } driver)
                return;
            string label = after.Item1.Length == 1 ? $"Select {TitleOf(after.Item1[0])}" : after.Item1.Length > 1 ? $"Select {after.Item1.Length} Nodes"
                : after.SelectedWire is not null ? "Select Wire" : after.SelectedArea is not null ? "Select Comment" : _item.Kind != ItemKind.None ? $"Select {_item.Kind}" : "Clear Selection";
            void Restore((string[] Nodes, string? Wire, string? Area, Item Item, string Page) to)
            {
                if (!ReferenceEquals(Driver, driver))
                    return;
                if (Graph.FindPage(to.Page) is not null)
                    ShowPage(to.Page);
                _item = to.Item;
                SilentSelect(to.Nodes, to.Wire, to.Area);
                Prune();
            }
            ChoreoUndoSource.Current?.Record(label, () => Restore(before), () => Restore(after));
        }

        // Changes the graph as one named undo step, with what it selects.
        private void Do(string label, Action<ChoreoGraphData> change, Func<IEnumerable<string>>? select = null)
        {
            using (ChoreoUndoSource.Current?.Group(label))
            {
                Edit(change);
                if (select is not null)
                    _canvas.Select(select());
            }
        }

        private ChoreoNode? SelectedNode => _canvas.SelectedNodes.Count == 1 ? Graph.FindNode(_canvas.SelectedNodes.First()) : null;

        // ------------------------------------------------------------
        // How nodes look
        // ------------------------------------------------------------

        private static readonly Color32 _stepTile = new(75, 83, 94, 255);
        private static readonly Color32 _compositionTile = new(70, 96, 127, 255);
        private static readonly Color32 _signalTile = new(47, 110, 99, 255);
        private static readonly Color32 _pageTile = new(95, 86, 160, 255);
        private static readonly Color32 _assetTile = new(107, 83, 155, 255);
        private static readonly Color32 _startTile = new(76, 122, 86, 255);

        private static Icon KindIcon(ChoreoNodeKind kind) => kind switch
        {
            ChoreoNodeKind.Start => Icon.Play,
            ChoreoNodeKind.Entry => Icon.Mount,
            ChoreoNodeKind.Terminus => Icon.Subpage,
            ChoreoNodeKind.GraphSignal => Icon.Signal,
            ChoreoNodeKind.Sequence => Icon.Sequence,
            ChoreoNodeKind.Selector => Icon.Selector,
            ChoreoNodeKind.Pick => Icon.Pick,
            ChoreoNodeKind.Parallel => Icon.Parallel,
            ChoreoNodeKind.Repeat => Icon.Repeat,
            ChoreoNodeKind.Join => Icon.Join,
            ChoreoNodeKind.SetValue => Icon.Data,
            _ => Icon.Script,
        };

        private static Icon StepIcon(ChoreoStepDesc? desc) => desc is null ? Icon.Script
            : Enum.TryParse(desc.Icon, out Icon icon) && icon != Icon.None ? icon : desc.IsFunction ? Icon.Code : Icon.Script;

        private Icon IconOf(ChoreoNode node) => node.Kind != ChoreoNodeKind.Step ? KindIcon(node.Kind) : node.Asset.Length > 0 ? Icon.StepAsset : StepIcon(Scope.DescOf(node));

        private static Color32 TileOf(ChoreoNode node) => node.Kind switch
        {
            ChoreoNodeKind.Start => _startTile,
            ChoreoNodeKind.Entry or ChoreoNodeKind.Terminus => _pageTile,
            ChoreoNodeKind.GraphSignal => _signalTile,
            ChoreoNodeKind.Step => node.Asset.Length > 0 ? _assetTile : _stepTile,
            ChoreoNodeKind.SetValue => _stepTile,
            _ => _compositionTile,
        };

        private Color32 SlotColor(string slot)
        {
            int at = Graph.Slots.FindIndex(s => s.Id == slot);
            return at <= 0 ? Style.Color(StyleColor.Icon) : _slotColors[(at - 1) % _slotColors.Length];
        }

        private string NoteOf(ChoreoNode node) => node.Note ?? Scope.DescOf(node)?.Note ?? string.Empty;

        // The name of an element the graph's UI Document has, for the id a Step keeps.
        private string? ElementName(string text) =>
            text.Length == 8 && text.All(char.IsAsciiHexDigit) && UIGraphs.DocumentOf(Guid)?.Find(text) is { } element ? element.Name.Length > 0 ? element.Name : element.Title : null;

        // A saved value as people read it.
        private string ValueText(JsonNode? value)
        {
            switch (value)
            {
                case null:
                    return "None";
                case JsonArray array:
                    return string.Join(", ", array.Select(ValueText));
                case JsonObject { Count: > 0 } moves when moves.All(m => m.Value is JsonObject && xg.ui.UICatalog.Find(m.Key) is not null):
                    return string.Join(", ", moves.Select(m => xg.ui.UICatalog.Find(m.Key)!.Label));
                case JsonObject { Count: 1 } asset when asset["Guid"] is not null:
                    return ChoreoValues.Read(asset, typeof(AssetReference), default(AssetReference))?.ToString() is { Length: > 0 } guid ? AssetBrowser.NameOf(guid) : "None";
                case JsonObject json:
                    return string.Join(", ", json.Select(m => ValueText(m.Value)));
                case JsonValue single when single.TryGetValue(out bool flag):
                    return flag ? "Yes" : "No";
                case JsonValue single when single.TryGetValue(out double number):
                    return number.ToString("0.###", CultureInfo.InvariantCulture);
                case JsonValue single when single.TryGetValue(out string? text):
                    return ElementName(text) is { } element ? element : text.Length == 32 && text.All(char.IsAsciiHexDigit) ? AssetBrowser.NameOf(text) : text;
                default:
                    return value.ToJsonString();
            }
        }

        private string SummaryOf(ChoreoNode node, out bool bad)
        {
            bad = false;
            switch (node.Kind)
            {
                case ChoreoNodeKind.Step:
                {
                    ChoreoScope scope = Scope;
                    if (node.Asset.Length > 0 && scope.Asset(node.Asset) is null)
                    {
                        bad = true;
                        return "Step asset missing";
                    }
                    if (scope.DescOf(node) is not { } desc)
                    {
                        bad = true;
                        return "missing";
                    }
                    return string.Join("  ", desc.Params.Where(p => !p.IsSlot).Take(4).Select(p => ChoreoScope.LinkOf(node.Links, p) is { } link
                        ? Graph.FindEntry(link)?.Name ?? "missing" : ValueText((scope.ValueOf(node, p) as JsonObject)?["value"])).Where(t => t.Length > 0));
                }
                case ChoreoNodeKind.Sequence:
                    return "one by one";
                case ChoreoNodeKind.Selector:
                    return "until one succeeds";
                case ChoreoNodeKind.Pick:
                    return node.ChooseBy switch { ChoreoPickBy.Weight => "one, by weight", ChoreoPickBy.Condition => "the first that is true", _ => "one at random" };
                case ChoreoNodeKind.Parallel:
                    return "all at once";
                case ChoreoNodeKind.Repeat:
                    return node.Count > 0 ? $"{node.Count} times" : "until stopped";
                case ChoreoNodeKind.Join:
                    return "waits for all";
                case ChoreoNodeKind.GraphSignal:
                    bad = node.Signal.Length == 0 || !Scope.SignalExists(node.Signal);
                    return node.Signal.Length == 0 ? "No signal" : node.Signal;
                case ChoreoNodeKind.SetValue:
                    bad = Graph.FindEntry(node.Entry) is null;
                    return bad ? "No entry" : $"{Graph.FindEntry(node.Entry)!.Name} = {ValueText(node.Value)}";
                case ChoreoNodeKind.Terminus:
                    bad = Graph.FindPage(node.Subpage) is null;
                    int steps = Graph.Nodes.Count(n => n.Page == node.Subpage && !ChoreoEdit.IsFixed(n));
                    return bad ? "Subpage missing" : $"Subpage, {steps} {(steps == 1 ? "Step" : "Steps")}";
                default:
                    return string.Empty;
            }
        }

        private void Build()
        {
            long now = Environment.TickCount64;
            (int, int, string) key = (Driver!.Version, ChoreoScripts.CatalogChanges, _page);
            if (_builtFor == key && now - _builtAt < RebuildMs)
                return;
            _builtFor = key;
            _builtAt = now;
            ChoreoScope scope = Scope;
            ChoreoUserGraph user = User;
            _canvas.Nodes.Clear();
            _canvas.Wires.Clear();
            _canvas.Areas.Clear();
            foreach (ChoreoComment comment in Graph.Comments)
                if (comment.Page == _page)
                    _canvas.Areas.Add(new GraphArea
                    {
                        Id = comment.Id,
                        Rect = Rect.FromXYWH(comment.X, comment.Y, comment.Width, comment.Height),
                        Text = comment.Text,
                        Color = ChoreoEdit.ColorOf(comment.Color) is { } hex ? ComponentIcons.Resolve(null, hex, Icon.None).Color : null,
                    });
            foreach (ChoreoNode node in Graph.Nodes)
                if (node.Page == _page)
                    _canvas.Nodes.Add(Look(node, scope, user));
            foreach (ChoreoNode node in Graph.Nodes)
            {
                if (node.Page != _page)
                    continue;
                if (node.LivesWith.Length > 0)
                    _canvas.Wires.Add(new GraphWire { Id = LifePrefix + node.Id, From = node.LivesWith, Pin = NodeGraph.LivesPin, To = node.Id });
                foreach (IGrouping<string, ChoreoWire> pin in Graph.Wires.Where(w => w.From == node.Id).GroupBy(w => w.Pin))
                {
                    int count = pin.Count(), order = 0;
                    foreach (ChoreoWire wire in pin)
                        _canvas.Wires.Add(new GraphWire
                        {
                            Id = wire.Id,
                            From = wire.From,
                            Pin = wire.Pin,
                            To = wire.To,
                            IsSignal = wire.Pin.StartsWith(ChoreoWire.SignalPrefix, StringComparison.Ordinal),
                            Points = new List<float>(wire.Points),
                            Order = count > 1 ? ++order : 0,
                        });
                }
            }
        }

        private GraphNode Look(ChoreoNode node, ChoreoScope scope, ChoreoUserGraph user)
        {
            ChoreoStepDesc? desc = scope.DescOf(node);
            GraphNode look = new()
            {
                Id = node.Id,
                Position = new Vector2(node.X, node.Y),
                Shape = node.Kind switch
                {
                    ChoreoNodeKind.Start => GraphNodeShape.Start,
                    ChoreoNodeKind.Entry => GraphNodeShape.Entry,
                    ChoreoNodeKind.Terminus => GraphNodeShape.Terminus,
                    ChoreoNodeKind.GraphSignal => GraphNodeShape.Signal,
                    ChoreoNodeKind.Join => GraphNodeShape.Join,
                    _ => node.HasBranches ? GraphNodeShape.Composition : GraphNodeShape.Card,
                },
                Title = scope.TitleOf(node),
                Icon = IconOf(node),
                Tile = TileOf(node),
                Overrides = scope.Overrides(node),
                HasInput = node.HasInput,
                HasLives = node.TakesTime,
                Concurrent = node.Kind == ChoreoNodeKind.Step && node.Play == StepPlayMode.Concurrent,
                NextLabel = node.HasBranches || node.Kind == ChoreoNodeKind.Terminus ? "Done" : null,
                Note = NoteOf(node),
                NoteIsDefault = node.Note is null,
                Issues = string.Join("\n", scope.IssuesOf(node)),
                Bookmarked = node.Bookmark,
                CanBreak = !ChoreoEdit.IsFixed(node),
            };
            look.Summary = SummaryOf(node, out bool bad);
            look.SummaryIsBad = bad;
            if (desc?.UsesSlot == true && node.Slot != ChoreoSlot.SelfId && Graph.FindSlot(node.Slot) is { } slot)
                look.Chip = new GraphChip(slot.Name, SlotColor(slot.Id));
            int mark = user.Breakpoints.FindIndex(b => b.Node == node.Id);
            look.Breakpoint = mark < 0 ? GraphMark.None : user.Breakpoints[mark].On ? GraphMark.On : GraphMark.Off;
            for (int i = 0; i < node.Branches.Count; i++)
            {
                ChoreoBranch branch = node.Branches[i];
                string label = (i + 1).ToString(CultureInfo.InvariantCulture);
                if (node.Kind == ChoreoNodeKind.Repeat)
                    label = "Each Round";
                else if (node.Kind == ChoreoNodeKind.Pick && node.ChooseBy == ChoreoPickBy.Weight)
                    label = $"{i + 1}  weight {branch.Weight.ToString("0.##", CultureInfo.InvariantCulture)}";
                else if (node.Kind == ChoreoNodeKind.Pick && node.ChooseBy == ChoreoPickBy.Condition)
                    label = $"{i + 1}  {ConditionText(branch.Condition)}";
                look.Pins.Add(new GraphPin { Key = ChoreoWire.BranchPin(i), Label = label });
            }
            foreach (ChoreoSignalPin signal in node.Signals)
            {
                bool lost = !scope.SignalExists(signal.Name);
                GraphPin pin = new() { Key = ChoreoWire.SignalPin(signal.Name), Label = signal.Name, IsSignal = true, IsBad = lost, Tooltip = lost ? $"{signal.Name} is not a signal of this graph" : null };
                if (Graph.FindSlot(signal.PutContextIn) is { } into)
                    pin.Chip = new GraphChip(into.Name, SlotColor(into.Id));
                look.Pins.Add(pin);
            }
            return look;
        }

        private string ConditionText(ChoreoCondition? condition)
        {
            if (condition is null || condition.Key.Length == 0)
                return "otherwise";
            string name = Scope.Catalog.Condition(condition.Key)?.Title ?? SerializedProperty.Nicify(ChoreoCatalog.ShortName(condition.Key));
            return condition.Invert ? $"not {name}" : name;
        }

        // The play over the nodes: states, progress and lit wires.
        private void Overlay()
        {
            foreach (GraphNode node in _canvas.Nodes)
            {
                JsonObject? run = _play.Node(node.Id);
                string state = run?["state"]?.GetValue<string>() ?? string.Empty;
                string result = run?["result"]?.GetValue<string>() ?? string.Empty;
                bool over = !_play.IsRunning;
                node.State = run is null ? GraphNodeState.None : state switch
                {
                    "held" => GraphNodeState.Held,
                    "running" when !over => GraphNodeState.Running,
                    "winding down" when !over => GraphNodeState.WindingDown,
                    "suspended" when !over => GraphNodeState.Suspended,
                    "waiting" when !over => GraphNodeState.Waiting,
                    _ => result.StartsWith("fail", StringComparison.OrdinalIgnoreCase) ? GraphNodeState.Failed
                        : (run["starts"]?.GetValue<int>() ?? 0) > 0 ? GraphNodeState.Done : GraphNodeState.None,
                };
                float duration = (float)(run?["duration"]?.GetValue<double>() ?? 0.0), elapsed = (float)(run?["elapsed"]?.GetValue<double>() ?? 0.0);
                node.Progress = duration > 0.0f ? Math.Clamp(elapsed / duration, 0.0f, 1.0f) : -1.0f;
                node.Muted = _play.IsMuted && node.State == GraphNodeState.Running;
                node.ActedOut = run?["actedOut"]?.GetValue<bool>() == true;
            }
            foreach (GraphWire wire in _canvas.Wires)
                wire.Lit = _play.Wire(wire.Id) is { Count: > 0 };
        }

        // ------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------

        private void DrawCanvas(Vector2 size)
        {
            Build();
            Overlay();
            if (_center is { } center && _canvas.Size.x > 40.0f)
            {
                _center = null;
                if (_canvas.Nodes.Find(n => n.Id == center) is { } node)
                    _canvas.CenterOn(node.Bounds.Center);
            }
            _canvas.ShowMinimap = ChoreoUserState.Minimap;
            _canvas.NotesFrom = ChoreoUserState.NotesFrom;
            using CanvasScope canvas = Gui.Canvas("##cg_graph", size);
            _canvas.OnGUI(canvas);
            if (_boxSelected && !_canvas.IsBoxSelecting)
            {
                _boxSelected = false;
                RecordSelection();
            }
            Painter draw = canvas.Draw;
            TakeDrop(size);
            DrawPlayFrame(draw, size);
            DrawCorner(size);
            DrawHover();
        }

        private void DrawPlayFrame(Painter draw, Vector2 size)
        {
            if (_play.Shown is not { IsOver: false } shown)
                return;
            Color32 color = shown.Preview ? PreviewColor : GameColor;
            draw.Rect(Rect.FromXYWH(1.0f, 1.0f, size.x - 2.0f, size.y - 2.0f), color, 0.0f, 2.0f);
            string tag = shown.Preview ? "Preview" : "Game";
            float width = Gui.MeasureText(tag).x + 14.0f;
            Rect chip = Rect.FromXYWH(size.x - width - 2.0f, 2.0f, width, 18.0f);
            draw.RectFilled(chip, color);
            draw.Text(new Vector2(chip.min.x + 7.0f, MathF.Round(chip.Center.y - Gui.MeasureText(tag).y * 0.5f)), new Color32(20, 20, 20, 255), tag);
        }

        private List<ChoreoNode> Bookmarks() => Graph.Nodes.Where(n => n.Bookmark)
            .OrderBy(n => Graph.Pages.FindIndex(p => p.Id == n.Page)).ThenBy(n => n.Y).ThenBy(n => n.X).ToList();

        private static string NotesLabel(float from) => from <= 0.0f ? "Always" : from > 4.0f ? "Never" : $"From {from * 100.0f:0}%";

        // Bookmarks at the upper left, the zoom and Notes at the lower left, the minimap's switch at the lower right.
        private void DrawCorner(Vector2 size)
        {
            List<ChoreoNode> marked = Bookmarks();
            using (Gui.Region("##marks", Rect.FromXYWH(6.0f, 6.0f, 96.0f, 24.0f), out _))
            using (CanvasScope canvas = Gui.Canvas("##marks_canvas", new Vector2(96.0f, 24.0f)))
            {
                Painter draw = canvas.Draw;
                bool any = marked.Count > 0;
                if (ToggleButton.Draw(draw, "##previous", Rect.FromXYWH(0.0f, 1.0f, 20.0f, RowHeight), Icon.None, null, "<", null, "Previous bookmark", false, any, ToggleDot.None).Clicked() && any)
                    StepBookmark(marked, -1);
                if (ToggleButton.Draw(draw, "##list", Rect.FromXYWH(22.0f, 1.0f, 44.0f, RowHeight), Icon.Bookmark, BookmarkColor, marked.Count.ToString(CultureInfo.InvariantCulture), null,
                        "Bookmarks. 1 to 9 jump to them, B bookmarks the selected node", false, any, ToggleDot.None).Clicked() && any)
                    OpenMenu("choreo.bookmarks", new ContextMenuTarget(Icon.Bookmark, "Bookmarks", null, BookmarkColor), menu => menu.List("Bookmarks",
                        marked.Select((node, i) => new ContextMenu.ListItem(TitleOf(node.Id), IconOf(node), () => GoTo(node.Id), Hint: i < 9 ? $"{PageName(node.Page)}  {i + 1}" : PageName(node.Page))).ToList()));
                if (ToggleButton.Draw(draw, "##next_mark", Rect.FromXYWH(68.0f, 1.0f, 20.0f, RowHeight), Icon.None, null, ">", null, "Next bookmark", false, any, ToggleDot.None).Clicked() && any)
                    StepBookmark(marked, 1);
            }
            using (Gui.Region("##zoom", Rect.FromXYWH(6.0f, size.y - 30.0f, 150.0f, 24.0f), out _))
            using (CanvasScope canvas = Gui.Canvas("##zoom_canvas", new Vector2(150.0f, 24.0f)))
            {
                Painter draw = canvas.Draw;
                if (ToggleButton.Draw(draw, "##level", Rect.FromXYWH(0.0f, 1.0f, 48.0f, RowHeight), Icon.None, null, $"{_canvas.Zoom * 100.0f:0}%", null, "Back to 100%", false, true, ToggleDot.None).Clicked())
                    _canvas.SetZoom(1.0f, new Vector2(size.x * 0.5f, size.y * 0.5f));
                if (ToggleButton.Draw(draw, "##notes", Rect.FromXYWH(50.0f, 1.0f, 50.0f, RowHeight), Icon.None, null, "Notes", null, $"Notes under the nodes show: {NotesLabel(ChoreoUserState.NotesFrom)}", false, true, ToggleDot.None).Clicked())
                    OpenMenu("choreo.notes", new ContextMenuTarget(Icon.MarkdownFile, "Show Notes"), menu =>
                    {
                        foreach (float from in new[] { 0.0f, 0.5f, 0.75f, 1.0f, 10.0f })
                            menu.Toggle(NotesLabel(from), Icon.None, ChoreoUserState.NotesFrom == from, _ => ChoreoUserState.SetNotesFrom(from));
                    });
                if (ToggleButton.Draw(draw, "##map", Rect.FromXYWH(102.0f, 1.0f, 40.0f, RowHeight), Icon.None, null, "Map", null, "The minimap (M)", ChoreoUserState.Minimap, true, ToggleDot.None).Clicked())
                    ChoreoUserState.SetMinimap(!ChoreoUserState.Minimap);
            }
        }

        private void StepBookmark(List<ChoreoNode> marked, int offset)
        {
            int at = marked.FindIndex(n => _canvas.SelectedNodes.Contains(n.Id));
            GoTo(marked[at < 0 ? offset > 0 ? 0 : marked.Count - 1 : (at + offset + marked.Count) % marked.Count].Id);
        }

        // What is under the mouse: a node's issues and live values, or what passed a wire.
        private void DrawHover()
        {
            if (_canvas.IsDragging || _menu.IsOpen)
                return;
            List<string> lines = new();
            if (_canvas.HoveredNode is { } id && Graph.FindNode(id) is { } node && _canvas.HoveredPin is null or "in" or NodeGraph.NextPin && _canvas.HoveredNode is not null)
            {
                string hovered = _canvas.HoveredNode!;
                if (_canvas.Nodes.Find(n => n.Id == hovered)?.Issues is { Length: > 0 } issues)
                    lines.Add(issues);
                if (_play.Shown is not null)
                {
                    string state = _play.StateOf(hovered);
                    List<(string Name, string Value)> values = _play.ValuesOf(hovered);
                    if (state.Length > 0)
                        lines.Add(state == "held" ? "Paused before it starts" : char.ToUpperInvariant(state[0]) + state[1..]);
                    lines.AddRange(values.Select(v => $"{v.Name} = {v.Value}"));
                }
            }
            else if (LifeOf(_canvas.HoveredWire) is { } linked)
                lines.Add($"{TitleOf(linked.Id)} ends when {TitleOf(linked.LivesWith)} ends or is stopped");
            else if (_canvas.HoveredWire is { } wire && _play.Shown is not null)
                lines.Add(WireText(wire));
            if (lines.Count > 0)
                Gui.Tooltip(string.Join("\n", lines));
        }

        private string WireText(string wire) => _play.Wire(wire) is { Count: > 0 } passed
            ? $"Passed {passed.Count} {(passed.Count == 1 ? "time" : "times")}, last at {passed.Last.ToString("0.00", CultureInfo.InvariantCulture)} s\n{(passed.About.Length > 0 ? $"Carried {passed.About}" : "Carries only the order")}"
            : "No flow has passed yet";

        // A Step asset dropped from the Navigator adds it; a slot dropped from the left column on a Step sets it.
        private void TakeDrop(Vector2 size)
        {
            if (DragPayload.Items is null)
                return;
            Vector2 mouse = Gui.MousePosition;
            if (!Rect.FromXYWH(0.0f, 0.0f, size.x, size.y).Contains(mouse))
                return;
            Vector2 at = _canvas.ToGraph(mouse);
            if (DragPayload.Items is [SlotDrag slot])
            {
                ChoreoNode? target = Graph.Nodes.LastOrDefault(n => n.Page == _page && Scope.DescOf(n)?.UsesSlot == true && _canvas.Nodes.Find(g => g.Id == n.Id)?.Bounds.Contains(at) == true);
                string name = Graph.FindSlot(slot.Slot)?.Name ?? string.Empty;
                DragPayload.Hover(Owner, target is null ? "Drop on a Step that acts on a slot" : $"Put {TitleOf(target.Id)} on {name}", target is not null);
                if (DragPayload.IsDropping && target is not null)
                {
                    DragPayload.Take();
                    Do($"Set Slot of {TitleOf(target.Id)}", _ => target.Slot = slot.Slot);
                }
                return;
            }
            if (_host?.Dragged is { } dragged)
            {
                TakeHostDrop(dragged, at);
                return;
            }
            if (DragPayload.Asset is not { } asset)
                return;
            bool step = ChoreoStepAsset.IsStep(asset.Path);
            DragPayload.Hover(Owner, step ? $"Add {asset.DisplayName}" : "Only Step assets go into a Choreo Graph", step);
            if (!DragPayload.IsDropping || !step)
                return;
            DragPayload.Take();
            PlaceAsset(asset.Guid, at, null);
        }

        // On a Step that takes it: sets the value. Elsewhere: offers the Steps that take it.
        private void TakeHostDrop(ChoreoHostDrag dragged, Vector2 at)
        {
            ChoreoNode? target = Graph.Nodes.LastOrDefault(n => n.Page == _page && _canvas.Nodes.Find(g => g.Id == n.Id)?.Bounds.Contains(at) == true);
            ChoreoParamDesc? param = target is null ? null : Scope.DescOf(target)?.Params.Find(p => dragged.Takes(p));
            DragPayload.Hover(Owner, target is null ? $"Add a Step for {dragged.Name}" : param is null ? $"{TitleOf(target.Id)} doesn't take it" : $"Put {TitleOf(target.Id)} on {dragged.Name}", target is null || param is not null);
            if (!DragPayload.IsDropping || target is not null && param is null)
                return;
            DragPayload.Take();
            System.Text.Json.Nodes.JsonObject Value(ChoreoParamDesc p) => new() { ["type"] = p.Type, ["value"] = dragged.Value };
            if (target is not null)
            {
                Do($"Set {param!.Label} of {TitleOf(target.Id)}", _ => ChoreoEdit.SetValue(target, param, Value(param)));
                return;
            }
            OpenMenu("choreo.host", new ContextMenuTarget(dragged.Icon, dragged.Name, null, dragged.Color), menu =>
            {
                foreach (ChoreoStepDesc desc in Scope.Catalog.Steps.Where(s => s.Params.Exists(p => dragged.Takes(p))).OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase))
                    menu.Item(desc.Title, StepIcon(desc), () => AskSlot(desc, desc.Title, slot => PlaceStep(desc, string.Empty, desc.Title, slot, at, null, (desc.Params.Find(p => dragged.Takes(p))!, dragged.Value))),
                        tooltip: desc.Tooltip.Length > 0 ? desc.Tooltip : null);
            });
        }

        // ------------------------------------------------------------
        // Actions
        // ------------------------------------------------------------

        // The wire a new node was dropped from: an output (Pin set), or an input (Pin null).
        private sealed record DroppedWire(string Node, string? Pin);

        private ChoreoNode Place(ChoreoGraphData graph, ChoreoNodeKind kind, Vector2 at, DroppedWire? from)
        {
            ChoreoNode node = ChoreoEdit.Create(graph, _page, kind, at.x, at.y);
            if (from is not null)
            {
                if (from.Pin is { } pin)
                    ChoreoEdit.Link(graph, from.Node, pin, node.Id);
                else
                    ChoreoEdit.Link(graph, node.Id, ChoreoWire.NextPin, from.Node);
            }
            return node;
        }

        private void PlaceKind(ChoreoNodeKind kind, Vector2 at, DroppedWire? from)
        {
            string id = string.Empty;
            Do($"Add {ChoreoScope.KindName(kind)}", graph =>
            {
                ChoreoNode node = Place(graph, kind, at, from);
                if (kind == ChoreoNodeKind.SetValue && graph.Blackboard.FirstOrDefault() is { } entry)
                {
                    node.Entry = entry.Id;
                    node.Value = entry.Value?.DeepClone();
                }
                if (kind == ChoreoNodeKind.GraphSignal)
                    node.Signal = Scope.Catalog.SignalEnum(graph.Signals)?.Values.Select(v => v.Name).FirstOrDefault(v => !graph.Nodes.Exists(n => n.Signal == v)) ?? string.Empty;
                id = node.Id;
            }, () => new[] { id });
        }

        private void PlaceStep(ChoreoStepDesc desc, Vector2 at, DroppedWire? from) => AskSlot(desc, desc.Title, slot => PlaceStep(desc, string.Empty, desc.Title, slot, at, from));

        private void PlaceAsset(string guid, Vector2 at, DroppedWire? from)
        {
            string name = ChoreoGraphDriver.StepName(guid);
            ChoreoStepDesc? desc = Driver!.StepAsset(guid) is { } asset ? Scope.Catalog.Step(asset.Step) : null;
            if (desc is null)
                PlaceStep(null, guid, name, ChoreoSlot.SelfId, at, from);
            else
                AskSlot(desc, name, slot => PlaceStep(desc, guid, name, slot, at, from));
        }

        // slot: the slot it goes on, or null to add one of the type it needs.
        private void PlaceStep(ChoreoStepDesc? desc, string asset, string name, string? slot, Vector2 at, DroppedWire? from, (ChoreoParamDesc Param, string Value)? given = null)
        {
            string id = string.Empty;
            Do($"Add {name}", graph =>
            {
                if (slot is null)
                {
                    string type = ChoreoCatalog.ShortName(desc!.SlotType);
                    ChoreoSlot added = new() { Name = ChoreoEdit.UniqueName(type, graph.Slots.Select(s => s.Name)), Type = desc.SlotType };
                    graph.Slots.Add(added);
                    slot = added.Id;
                }
                ChoreoNode node = Place(graph, ChoreoNodeKind.Step, at, from);
                node.Asset = asset;
                node.Step = asset.Length > 0 ? string.Empty : desc?.Key ?? string.Empty;
                node.Slot = slot;
                foreach (ChoreoParamDesc param in desc?.Params ?? new List<ChoreoParamDesc>())
                    if (param.IsSlot && graph.Slots.Find(s => param.SlotType.Length > 0 && s.Type == param.SlotType) is { } fits)
                        node.SlotLinks[param.Name] = fits.Id;
                if (given is { } value)
                    ChoreoEdit.SetValue(node, value.Param, new System.Text.Json.Nodes.JsonObject { ["type"] = value.Param.Type, ["value"] = value.Value });
                id = node.Id;
            }, () => new[] { id });
        }

        // Asks "Add a Door slot?" when no slot has the type the Step needs.
        private void AskSlot(ChoreoStepDesc desc, string name, Action<string?> place)
        {
            if (!desc.UsesSlot || Scope.HasSlotFor(desc.SlotType))
            {
                place(Scope.SlotFor(desc.UsesSlot ? desc.SlotType : string.Empty));
                return;
            }
            string type = ChoreoCatalog.ShortName(desc.SlotType);
            string slot = ChoreoEdit.UniqueName(type, Graph.Slots.Select(s => s.Name));
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = $"Add a {type} slot?",
                Message = $"{name} needs an actor with a {type}, and no slot of this graph has one.",
                Detail = $"Add Slot adds the slot {slot}, filled by the Choreo Driver. Use Self puts the Step on Self, where it fails without a {type}.",
                YesLabel = "Add Slot",
                AltLabel = "Use Self",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(StepIcon(desc), rect.Center, 28.0f, Style.Color(StyleColor.Icon)),
                Confirm = () => place(null),
                Alt = () => place(ChoreoSlot.SelfId),
            });
        }

        private void PlaceComment(Vector2 at)
        {
            string id = string.Empty;
            Do("Add Comment", graph =>
            {
                ChoreoComment comment = new() { Page = _page, X = ChoreoEdit.Snap(at.x), Y = ChoreoEdit.Snap(at.y) };
                GraphNode[] around = _canvas.Nodes.Where(n => _canvas.SelectedNodes.Contains(n.Id)).ToArray();
                if (around.Length > 0)
                {
                    Rect all = around[0].Bounds;
                    foreach (GraphNode node in around)
                        all.Encapsulate(Rect.FromXYWH(node.Position.x, node.Position.y, node.Width, _canvas.HeightWithNote(node)));
                    comment.X = ChoreoEdit.Snap(all.min.x - 30.0f);
                    comment.Y = ChoreoEdit.Snap(all.min.y - 40.0f);
                    comment.Width = ChoreoEdit.Snap(all.Width + 60.0f);
                    comment.Height = ChoreoEdit.Snap(all.Height + 70.0f);
                }
                graph.Comments.Add(comment);
                id = comment.Id;
            });
            _canvas.Select(Array.Empty<string>(), null, id);
        }

        private void PromptSubpage(string title, Action<string> create)
        {
            ChoreoGraphData graph = Graph;
            CreateDialog.Open(new CreateRequest
            {
                Title = title,
                Context = $"in {PageName(_page)}",
                Name = CreateDialog.FreeName("New Subpage", n => graph.Pages.Exists(p => string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase))),
                DrawPreview = (draw, rect) => draw.Icon(Icon.Subpage, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Validate = name => ChoreoEdit.PageNameProblem(graph, name),
                Commit = name =>
                {
                    create(name.Trim());
                    return null;
                },
            });
        }

        private void PlaceTerminus(Vector2 at, DroppedWire? from) => PromptSubpage("Create Subpage", name =>
        {
            string id = string.Empty;
            Do($"Add Subpage {name}", graph =>
            {
                ChoreoPage page = ChoreoEdit.AddSubpage(graph, _page, name);
                ChoreoNode node = Place(graph, ChoreoNodeKind.Terminus, at, from);
                node.Subpage = page.Id;
                id = node.Id;
            }, () => new[] { id });
        });

        private void MoveToSubpage()
        {
            string[] ids = _canvas.SelectedNodes.ToArray();
            PromptSubpage("Move to Subpage", name =>
            {
                string id = string.Empty;
                Do($"Move to Subpage {name}", graph => id = ChoreoEdit.MoveToSubpage(graph, ids, name)?.Id ?? string.Empty, () => id.Length > 0 ? new[] { id } : Array.Empty<string>());
            });
        }

        private ChoreoNode? LifeOf(string? wire) => wire?.StartsWith(LifePrefix, StringComparison.Ordinal) == true ? Graph.FindNode(wire[LifePrefix.Length..]) : null;

        private void RemoveSelected()
        {
            if (LifeOf(_canvas.SelectedWire) is { } linked)
                Do("Remove Lives With", _ => linked.LivesWith = string.Empty, Array.Empty<string>);
            else if (_canvas.SelectedWire is { } wire)
                Do("Remove Wire", graph => graph.Wires.RemoveAll(w => w.Id == wire), Array.Empty<string>);
            else if (_canvas.SelectedArea is { } area)
                Do("Remove Comment", graph => graph.Comments.RemoveAll(c => c.Id == area), Array.Empty<string>);
            else if (_canvas.SelectedNodes.Count > 0)
                RemoveNodes(_canvas.SelectedNodes.ToArray());
        }

        // A Terminus takes its subpage with it, so that asks first.
        private void RemoveNodes(string[] ids)
        {
            ChoreoNode[] nodes = ids.Select(Graph.FindNode).OfType<ChoreoNode>().Where(n => !ChoreoEdit.IsFixed(n)).ToArray();
            if (nodes.Length == 0)
                return;
            string label = nodes.Length == 1 ? $"Remove {TitleOf(nodes[0].Id)}" : $"Remove {nodes.Length} Nodes";
            string[] pages = nodes.Where(n => n.Kind == ChoreoNodeKind.Terminus && Graph.FindPage(n.Subpage) is not null).Select(n => n.Subpage).ToArray();
            void Remove() => Do(label, graph =>
            {
                foreach (string page in pages)
                    ChoreoEdit.RemovePage(graph, page);
                ChoreoEdit.RemoveNodes(graph, ids);
            }, Array.Empty<string>);
            if (pages.Length == 0)
            {
                Remove();
                return;
            }
            int below = pages.Sum(p => ChoreoEdit.Below(Graph, p).Sum(b => Graph.Nodes.Count(n => n.Page == b.Id && !ChoreoEdit.IsFixed(n))));
            ConfirmDialog.Open(new ConfirmRequest
            {
                Title = "Remove Subpage",
                Message = $"This also removes {string.Join(", ", pages.Select(PageName))} with {below} {(below == 1 ? "Step" : "Steps")}.",
                YesLabel = "Remove",
                NoLabel = "Cancel",
                DrawPreview = (draw, rect) => draw.Icon(Icon.Subpage, rect.Center, 28.0f, AssetIndex.ChoreoGraphColor),
                Confirm = Remove,
            });
        }

        private void Copy()
        {
            if (ChoreoEdit.Copy(Graph, _canvas.SelectedNodes) is { } clip)
                Gui.SetClipboard(clip);
        }

        private void Paste(Vector2? at)
        {
            string text = Gui.GetClipboard();
            if (!ChoreoEdit.IsClip(text))
                return;
            List<string> added = new();
            Do("Paste", graph => added = ChoreoEdit.Paste(graph, _page, text, at), () => added);
        }

        private void Duplicate()
        {
            if (ChoreoEdit.Copy(Graph, _canvas.SelectedNodes) is not { } clip)
                return;
            List<string> added = new();
            Do("Duplicate", graph => added = ChoreoEdit.Paste(graph, _page, clip, null), () => added);
        }

        private void Arrange(ChoreoArrangeStyle style, string name)
        {
            string[] only = _canvas.SelectedNodes.ToArray();
            Do($"Arrange {name}", graph => ChoreoArrange.Run(graph, _page, only, style, node =>
                _canvas.Nodes.Find(n => n.Id == node.Id) is { } look ? new Vector2(look.Width, _canvas.HeightWithNote(look)) : new Vector2(NodeGraphLayout.NodeWidth, NodeGraphLayout.NodeHeight)));
            _canvas.Frame(only.Length > 1);
        }

        private void ToggleBookmarks(string[] ids)
        {
            ChoreoNode[] nodes = ids.Select(Graph.FindNode).OfType<ChoreoNode>().ToArray();
            if (nodes.Length == 0)
                return;
            bool on = !nodes.All(n => n.Bookmark);
            Do(on ? "Bookmark" : "Remove Bookmark", _ =>
            {
                foreach (ChoreoNode node in nodes)
                    node.Bookmark = on;
            });
        }

        private bool CanBreak(string id) => Graph.FindNode(id) is { } node && !ChoreoEdit.IsFixed(node);
        private bool HasBreakpoint(string id) => User.Breakpoints.Exists(b => b.Node == id);

        private void ToggleBreakpoints(string[] ids)
        {
            if (ids.Length == 0)
                return;
            bool add = !ids.All(HasBreakpoint);
            ChangeBreakpoints(add ? "Add Breakpoint" : "Remove Breakpoint", list =>
            {
                list.RemoveAll(b => ids.Contains(b.Node));
                if (add)
                    list.AddRange(ids.Select(id => (id, true)));
            });
        }

        // Breakpoints are the user's own, not the graph's, but changing them is in undo too.
        private void ChangeBreakpoints(string label, Action<List<(string Node, bool On)>> change)
        {
            ChoreoUserGraph user = User;
            (string, bool)[] before = user.Breakpoints.ToArray();
            void Set((string, bool)[] to)
            {
                user.Breakpoints.Clear();
                user.Breakpoints.AddRange(to);
                ChoreoUserState.Changed();
                ChoreoPlays.BreakpointsChanged();
                _builtFor = (-1, -1, string.Empty);
            }
            change(user.Breakpoints);
            (string, bool)[] after = user.Breakpoints.ToArray();
            Set(after);
            ChoreoUndoSource.Current?.Record(label, () => Set(before), () => Set(after));
        }

        private void ToggleWatch(string node, string value)
        {
            ChoreoUserGraph user = User;
            (string, string)[] before = user.Watch.ToArray();
            void Set((string, string)[] to)
            {
                user.Watch.Clear();
                user.Watch.AddRange(to);
                ChoreoUserState.Changed();
            }
            bool on = user.Watch.Contains((node, value));
            (string, string)[] after = on ? before.Where(w => w != (node, value)).ToArray() : before.Append((node, value)).ToArray();
            Set(after);
            ChoreoUndoSource.Current?.Record(on ? $"Stop Watching {value}" : $"Watch {value}", () => Set(before), () => Set(after));
        }

        // ------------------------------------------------------------
        // Preview
        // ------------------------------------------------------------

        private ulong[] _drivers = Array.Empty<ulong>();
        private long _driversRead;

        // The actor a preview plays on: the selected one with this graph, else the first.
        private ActorID PreviewActor()
        {
            if (Environment.TickCount64 - _driversRead > RebuildMs)
            {
                _driversRead = Environment.TickCount64;
                _drivers = ChoreoScripts.DriversOf(Guid);
            }
            return _drivers.Contains((ulong)Selection.ActiveActor) ? Selection.ActiveActor : new ActorID(_drivers.FirstOrDefault());
        }

        private void TogglePreview(ActorID actor)
        {
            if (ChoreoPlays.IsPreviewing)
                ChoreoPlays.EndPreview();
            else if (_host?.Preview is { } hosted)
                ChoreoPlays.StartPreview(Guid, hosted.Where, hosted.Start, play =>
                {
                    if (play != 0)
                        _play.Show(play, false);
                });
            else
                ChoreoPlays.StartPreview(actor, Guid, play =>
                {
                    if (play != 0)
                        _play.Show(play, false);
                });
        }

        private void StopNow()
        {
            _play.Command("stopnow");
            if (PlayMode.State == PlayState.Paused && !ChoreoScripts.IsBroken)
                PlayMode.Resume();
        }

        // ------------------------------------------------------------
        // Host
        // ------------------------------------------------------------

        private sealed class Host(ChoreoGraphView panel) : INodeGraphHost
        {
            public string? CanLink(string from, string pin, string to) => ChoreoEdit.CanLink(panel.Graph, from, pin, to);

            public void Link(string from, string pin, string to) => panel.Do(pin == NodeGraph.LivesPin ? "Add Lives With" : "Add Wire", graph => ChoreoEdit.Link(graph, from, pin, to));

            public void Relink(string wire, string to) => panel.Do("Move Wire", graph =>
            {
                if (panel.LifeOf(wire) is { } old)
                {
                    if (graph.FindNode(to) is { } next && graph.FindNode(old.LivesWith) is { } owner && ChoreoEdit.CanLiveWith(graph, next, owner) is null)
                        (old.LivesWith, next.LivesWith) = (string.Empty, owner.Id);
                    return;
                }
                if (graph.FindWire(wire) is not { } moved || ChoreoEdit.CanLink(graph, moved.From, moved.Pin, to) is not null)
                    return;
                moved.To = to;
                moved.Points.Clear();
            });

            public void DropLink(string node, string? pin, Vector2 at) =>
                panel.OpenMenu("choreo.create", panel.NodeTarget(node), menu => panel.CreateEntries(menu, at, new DroppedWire(node, pin)));

            public void MoveNode(string node, Vector2 position) => panel.Edit(graph =>
            {
                if (graph.FindNode(node) is not { } moved)
                    return;
                moved.X = position.x;
                moved.Y = position.y;
                if (panel._canvas.Nodes.Find(n => n.Id == node) is { } look)
                    look.Position = position;
            });

            public void SetArea(string area, Rect rect) => panel.Edit(graph =>
            {
                if (graph.FindComment(area) is not { } comment)
                    return;
                (comment.X, comment.Y, comment.Width, comment.Height) = (rect.min.x, rect.min.y, rect.Width, rect.Height);
                if (panel._canvas.Areas.Find(a => a.Id == area) is { } look)
                    look.Rect = rect;
            });

            public void SetPoints(string wire, List<float> points) => panel.Edit(graph =>
            {
                if (graph.FindWire(wire) is not { } bent)
                    return;
                bent.Points = new List<float>(points);
                if (panel._canvas.Wires.Find(w => w.Id == wire) is { } look)
                    look.Points = new List<float>(points);
            });

            public void SelectionChanged()
            {
                if (panel._quiet)
                    return;
                panel._item = default;
                if (panel._canvas.IsBoxSelecting)
                    panel._boxSelected = true;
                else
                    panel.RecordSelection();
            }

            public void Open(string node) => panel.OpenNode(node);
            public void OpenMenu(GraphHit hit, string id, Vector2 at) => panel.OpenGraphMenu(hit, id, at);
            public void ToggleBookmark(string node) => panel.ToggleBookmarks(new[] { node });
            public void ToggleBreakpoint(string node) => panel.ToggleBreakpoints(new[] { node });
        }

        // Double-click: a Terminus opens its subpage, Entry goes back up, a Step asset opens nothing here but its values.
        private void OpenNode(string id)
        {
            if (Graph.FindNode(id) is not { } node)
                return;
            if (node.Kind == ChoreoNodeKind.Terminus && Graph.FindPage(node.Subpage) is not null)
                ShowPage(node.Subpage);
            else if (node.Kind == ChoreoNodeKind.Entry)
                GoUp();
            else if (node.Kind == ChoreoNodeKind.Step)
                OpenScript(Scope.KeyOf(node));
        }
    }
}
