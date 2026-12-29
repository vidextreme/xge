// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What a menu of the Choreo Graph Editor shows: its target line and its entries.
    public sealed record ChoreoMenu(ContextMenuTarget Target, Action<ContextMenu> Fill);

    // Puts the panel's menus into the editor's standard context menu.
    public sealed class ChoreoMenuTool : IContextMenuTool
    {
        public string ContextMenuGroup => "Choreo Graph";
        public ToolUsability OnContextMenu(ContextMenuContext context) => context.Owner is ChoreoMenu ? ToolUsability.Usable : ToolUsability.NotApplicable;
        public ContextMenuTarget? OnContextMenuTarget(ContextMenuContext context) => (context.Owner as ChoreoMenu)?.Target;
        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context) => (context.Owner as ChoreoMenu)?.Fill(menu);
    }

    public sealed partial class ChoreoGraphView
    {
        private readonly ContextMenuHost _menu = new("##cg_menu");

        private void OpenMenu(string source, ContextMenuTarget target, Action<ContextMenu> fill) =>
            _menu.Open(new ContextMenuContext(source, Array.Empty<object>(), new ChoreoMenu(target, fill)));

        private ContextMenuTarget PageTarget() => new(Icon.Graph, PageName(_page), Driver?.Name, AssetIndex.ChoreoGraphColor);
        private ContextMenuTarget NodeTarget(string id) => Graph.FindNode(id) is { } node ? new ContextMenuTarget(IconOf(node), TitleOf(id), PageName(node.Page)) : PageTarget();

        private void PlaysMenu(ContextMenu menu) => menu.List("Plays", _play.Plays.AsEnumerable().Reverse()
            .Select(play => new ContextMenu.ListItem(play.Label, play.Preview ? Icon.Eye : Icon.Game, () => _play.Show(play.Id, true),
                IconColor: play.IsOver ? null : play.Preview ? PreviewColor : GameColor, Hint: play.State, Dim: play.IsOver)).ToList(), 12);

        private void ArrangeEntries(ContextMenu menu)
        {
            foreach ((ChoreoArrangeStyle style, string name, string tooltip) in ChoreoArrange.Styles)
                menu.Item(name, Icon.Hierarchy, () => Arrange(style, name), tooltip: _canvas.SelectedNodes.Count > 1 ? $"{tooltip}. Only the selected nodes" : tooltip);
        }

        // Everything that can be created at a place, or that fits the wire dropped there.
        private void CreateEntries(ContextMenu menu, Vector2 at, DroppedWire? from)
        {
            bool Fits(ChoreoNodeKind kind) => from is null || kind != ChoreoNodeKind.GraphSignal || from.Pin is null;
            ChoreoPage? page = Graph.FindPage(_page);
            if (from is null)
                menu.Item("Comment", Icon.Message, () => PlaceComment(at), tooltip: "A coloured area behind the nodes. Goes around the selected nodes");
            if (Fits(ChoreoNodeKind.GraphSignal))
            {
                bool hasSignals = Graph.Signals.Length > 0;
                menu.Item("Graph Signal", Icon.Signal, () => PlaceKind(ChoreoNodeKind.GraphSignal, at, from), enabled: hasSignals && page?.IsSubpage != true,
                    tooltip: page?.IsSubpage == true ? "Not on a subpage, which has a single Entry" : hasSignals ? "Starts a flow each time its signal is sent to the graph" : "Pick the graph's signals first, in the Signals group");
            }
            menu.Item("Terminus...", Icon.Subpage, () => PlaceTerminus(at, from), tooltip: "Creates a subpage and the node that plays it", keywords: "subpage page");
            menu.Item("Set Value", Icon.Data, () => PlaceKind(ChoreoNodeKind.SetValue, at, from), enabled: Graph.Blackboard.Count > 0,
                tooltip: Graph.Blackboard.Count > 0 ? "Writes a Blackboard entry" : "The Blackboard has no entry yet", keywords: "blackboard variable");
            ChoreoNodeKind[] kinds = [ChoreoNodeKind.Sequence, ChoreoNodeKind.Selector, ChoreoNodeKind.Pick, ChoreoNodeKind.Parallel, ChoreoNodeKind.Repeat, ChoreoNodeKind.Join];
            menu.List("Compositions", kinds.Select(kind => new ContextMenu.ListItem(ChoreoScope.KindName(kind), KindIcon(kind), () => PlaceKind(kind, at, from), Tooltip: KindTooltip(kind), Keywords: "composition")).ToList());

            foreach (IGrouping<string, ChoreoStepDesc> category in Scope.Catalog.Steps.GroupBy(s => s.Category.Length > 0 ? s.Category : "Steps")
                         .OrderBy(g => _host?.FirstCategories.Contains(g.Key) == true ? 0 : 1))
                menu.List(category.Key, category.OrderBy(s => s.UsesSlot && !Scope.HasSlotFor(s.SlotType)).ThenBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
                    .Select(step => StepItem(step.Title, StepIcon(step), step, step.Tooltip, () => PlaceStep(step, at, from))).ToList(), 6);
            if (ProjectService.Assets is not { } assets)
                return;
            menu.List("Step Assets", assets.Index.Entries.Where(e => ChoreoStepAsset.IsStep(e.RelPath)).OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                .Select(e => (Entry: e, Guid: assets.GuidOf(e.RelPath) ?? string.Empty)).Where(e => e.Guid.Length > 0)
                .Select(e => StepItem(Path.GetFileNameWithoutExtension(e.Entry.Name), Icon.StepAsset,
                    Driver!.StepAsset(e.Guid) is { } asset ? Scope.Catalog.Step(asset.Step) : null, e.Entry.RelPath, () => PlaceAsset(e.Guid, at, from))).ToList(), 6);
        }

        private ContextMenu.ListItem StepItem(string name, Icon icon, ChoreoStepDesc? desc, string tooltip, Action create)
        {
            string type = desc is { UsesSlot: true, SlotType.Length: > 0 } ? ChoreoCatalog.ShortName(desc.SlotType) : string.Empty;
            bool none = type.Length > 0 && !Scope.HasSlotFor(desc!.SlotType);
            return new ContextMenu.ListItem(name, icon, create, Tooltip: tooltip.Length > 0 ? tooltip : null, Hint: none ? $"no slot: {type}" : type, Dim: none, Keywords: $"{desc?.Category} {type}");
        }

        private static string KindTooltip(ChoreoNodeKind kind) => kind switch
        {
            ChoreoNodeKind.Sequence => "Plays its branches one by one, and fails when one fails",
            ChoreoNodeKind.Selector => "Tries its branches one by one until one succeeds",
            ChoreoNodeKind.Pick => "Plays one of its branches: at random, by weight or by condition",
            ChoreoNodeKind.Parallel => "Plays all its branches at once and waits for them",
            ChoreoNodeKind.Repeat => "Plays its branch several times, or until it is stopped",
            _ => "Waits until every wire into it has arrived",
        };

        private void OpenGraphMenu(GraphHit hit, string id, Vector2 at)
        {
            switch (hit)
            {
                case GraphHit.Node when _canvas.SelectedNodes.Count > 1 && _canvas.SelectedNodes.Contains(id):
                    string[] names = _canvas.SelectedNodes.Select(TitleOf).ToArray();
                    OpenMenu("choreo.nodes", new ContextMenuTarget(Icon.Graph, $"{names.Length} Nodes", string.Join(", ", names)), menu => NodeEntries(menu, _canvas.SelectedNodes.ToArray()));
                    break;
                case GraphHit.Node when Graph.FindNode(id) is not null:
                    if (!_canvas.SelectedNodes.Contains(id))
                        _canvas.Select(new[] { id });
                    OpenMenu("choreo.node", NodeTarget(id), menu => NodeEntries(menu, new[] { id }));
                    break;
                case GraphHit.Wire when Graph.FindWire(id) is { } wire:
                    OpenMenu("choreo.wire", new ContextMenuTarget(Icon.Link, $"{TitleOf(wire.From)} -> {TitleOf(wire.To)}"), menu =>
                    {
                        menu.Item("Show Start", IconOfNode(wire.From), () => GoTo(wire.From));
                        menu.Item("Show End", IconOfNode(wire.To), () => GoTo(wire.To));
                        menu.Item("Clear Reroute Points", Icon.None, () => Do("Clear Reroute Points", _ => wire.Points.Clear()), enabled: wire.Points.Count > 0,
                            tooltip: wire.Points.Count > 0 ? null : "Double-click a wire to add one");
                        menu.Separator();
                        menu.Item("Remove Wire", Icon.Trash, () => Do("Remove Wire", graph => graph.Wires.RemoveAll(w => w.Id == id), Array.Empty<string>), shortcut: "Del");
                    });
                    break;
                case GraphHit.Wire when LifeOf(id) is { } lives:
                    string living = lives.Id;
                    OpenMenu("choreo.lives", new ContextMenuTarget(Icon.Link, $"{TitleOf(living)} lives with {TitleOf(lives.LivesWith)}"), menu =>
                    {
                        menu.Item("Show Start", IconOfNode(lives.LivesWith), () => GoTo(lives.LivesWith));
                        menu.Item("Show End", IconOfNode(living), () => GoTo(living));
                        menu.Separator();
                        menu.Item("Remove Lives With", Icon.Trash, () => Do("Remove Lives With", graph => graph.FindNode(living)!.LivesWith = string.Empty, Array.Empty<string>), shortcut: "Del");
                    });
                    break;
                case GraphHit.Area when Graph.FindComment(id) is { } comment:
                    _canvas.Select(Array.Empty<string>(), null, id);
                    OpenMenu("choreo.comment", new ContextMenuTarget(Icon.Message, comment.Text.Length > 0 ? comment.Text : "Comment"), menu =>
                    {
                        menu.List("Color", ChoreoEdit.ColorNames.Select(color => new ContextMenu.ListItem(color, Icon.Sphere, () => Do("Comment Color", _ => comment.Color = color),
                            IconColor: ChoreoEdit.ColorOf(color) is { } hex ? ComponentIcons.Resolve(null, hex, Icon.None).Color : new Color32(120, 120, 120, 255), Hint: comment.Color == color ? "current" : null)).ToList());
                        menu.Item("Remove Comment", Icon.Trash, () => Do("Remove Comment", graph => graph.Comments.RemoveAll(c => c.Id == id), Array.Empty<string>), shortcut: "Del");
                    });
                    break;
                default:
                    OpenMenu("choreo.page", PageTarget(), menu =>
                    {
                        bool canPaste = ChoreoEdit.IsClip(Gui.GetClipboard());
                        menu.Item("Paste", Icon.Paste, () => Paste(at), enabled: canPaste, tooltip: canPaste ? null : "No nodes were copied", shortcut: "Ctrl+V");
                        menu.Item("Frame All", Icon.View, () => _canvas.Frame(false), shortcut: "Home");
                        menu.Item("Arrange...", Icon.Hierarchy, () => OpenMenu("choreo.arrange", PageTarget(), ArrangeEntries));
                        menu.Separator();
                        CreateEntries(menu, at, null);
                    });
                    break;
            }
        }

        private Icon IconOfNode(string id) => Graph.FindNode(id) is { } node ? IconOf(node) : Icon.None;

        private void NodeEntries(ContextMenu menu, string[] ids)
        {
            ChoreoNode[] nodes = ids.Select(Graph.FindNode).OfType<ChoreoNode>().ToArray();
            if (nodes.Length == 0)
                return;
            ChoreoNode node = nodes[0];
            bool one = nodes.Length == 1;
            if (one && node.Kind == ChoreoNodeKind.Terminus)
                menu.Item("Open Subpage", Icon.Subpage, () => ShowPage(node.Subpage), enabled: Graph.FindPage(node.Subpage) is not null, shortcut: "Double-click");
            if (one && node.Kind == ChoreoNodeKind.Entry)
                menu.Item("Go to Parent Page", Icon.Subpage, GoUp, shortcut: "Alt+Up");
            if (one && node.Kind == ChoreoNodeKind.Step)
            {
                if (node.Asset.Length > 0)
                {
                    AssetEntries(menu, node);
                    menu.Separator();
                }
                else
                    menu.Item("Save as Step Asset...", Icon.StepAsset, () => SaveAsStep(node), enabled: Scope.DescOf(node) is not null, tooltip: "Makes a Step asset of this Step and its values, and uses it here");
                ScriptLocator.ScriptFile? script = ScriptOf(Scope.KeyOf(node));
                menu.Item("Open Script", Icon.Code, () => OpenScript(Scope.KeyOf(node)), enabled: script is not null, tooltip: script is null ? "Not a Step of this project's scripts" : null);
            }
            menu.Separator();
            bool fixedOnly = nodes.All(ChoreoEdit.IsFixed);
            string? stays = fixedOnly ? $"{ChoreoScope.KindName(node.Kind)} stays on its page" : null;
            menu.Item("Copy", Icon.Copy, Copy, enabled: !fixedOnly, tooltip: stays, shortcut: "Ctrl+C");
            menu.Item("Duplicate", Icon.Duplicate, Duplicate, enabled: !fixedOnly, tooltip: stays, shortcut: "Ctrl+D");
            menu.Item(one ? "Remove Node" : $"Remove {nodes.Length} Nodes", Icon.Trash, () => RemoveNodes(ids), enabled: !fixedOnly, tooltip: stays, shortcut: "Del");
            menu.Separator();
            string[] breakable = ids.Where(CanBreak).ToArray();
            menu.Toggle("Breakpoint", Icon.None, breakable.Length > 0 && breakable.All(HasBreakpoint), _ => ToggleBreakpoints(breakable), breakable.Length > 0,
                breakable.Length > 0 ? "Pauses the game before the node starts (F9)" : "Put it on the node after this one");
            menu.Toggle("Bookmark", Icon.Bookmark, nodes.All(n => n.Bookmark), _ => ToggleBookmarks(ids), tooltip: "Marks the node for everyone who works on this graph (B)");
            menu.Separator();
            string? problem = ChoreoEdit.MoveToSubpageProblem(Graph, ids, n => TitleOf(n.Id));
            menu.Item("Move to Subpage...", Icon.Subpage, MoveToSubpage, enabled: problem is null, tooltip: problem);
            if (!one)
            {
                menu.Item("Arrange...", Icon.Hierarchy, () => OpenMenu("choreo.arrange", PageTarget(), ArrangeEntries));
                Vector2 at = new(node.X, node.Y);
                menu.Item("Comment Around", Icon.Message, () => PlaceComment(at));
            }
            menu.Item("Frame Selected", Icon.View, () => _canvas.Frame(true), shortcut: "F");
        }

        // ------------------------------------------------------------
        // Step assets
        // ------------------------------------------------------------

        private int UsesOf(string guid) => Graph.Nodes.Count(n => n.Asset == guid);

        private void AssetEntries(ContextMenu menu, ChoreoNode node)
        {
            bool found = Scope.Asset(node.Asset) is not null;
            int overrides = Scope.Overrides(node);
            string? none = overrides == 0 ? "Nothing is overridden here" : null;
            menu.Item("Open Step Asset", Icon.StepAsset, () => ShowStepAsset(node.Asset), enabled: found);
            menu.Item("Apply to Asset", Icon.Save, () => ApplyToAsset(node), enabled: found && node.Values.Count > 0, tooltip: none ?? "Changes the Step asset for every graph that uses it. Saved with this graph");
            menu.Item("Revert All", Icon.Undo, () => Do("Revert All", _ =>
            {
                node.Values.Clear();
                node.Links.Clear();
            }), enabled: overrides > 0, tooltip: none);
            menu.Item("Unlink", Icon.Link, () => Do("Unlink Step Asset", _ => ChoreoEdit.Unlink(Scope, node)), enabled: found, tooltip: "Turns it into a plain Step with the values it has now");
        }

        private static void ShowStepAsset(string guid)
        {
            if (ProjectService.Assets?.PathOf(guid) is { } path)
                Selection.Set(new AssetRef(path));
        }

        // Moves overridden values into the Step asset: one, or all of them.
        private void ApplyToAsset(ChoreoNode node, ChoreoParamDesc? only = null)
        {
            using (ChoreoUndo.Current?.Group(only is null ? "Apply to Asset" : $"Apply {only.Label} to Asset"))
            {
                Dictionary<string, System.Text.Json.Nodes.JsonNode?> moved = node.Values.Where(v => only is null || v.Key == only.Name || only.Former.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value?.DeepClone());
                Driver!.EditStep(node.Asset, step =>
                {
                    foreach ((string name, System.Text.Json.Nodes.JsonNode? value) in moved)
                        step.Values[name] = value?.DeepClone();
                });
                Edit(_ =>
                {
                    foreach (string name in moved.Keys)
                        node.Values.Remove(name);
                });
            }
        }

        private void SaveAsStep(ChoreoNode node)
        {
            if (Driver is not { } driver)
                return;
            int slash = driver.Path.LastIndexOf('/');
            SaveAsDialog.Open(new SaveAsRequest
            {
                Title = "Save as Step Asset",
                Context = $"{TitleOf(node.Id)} in {driver.Name}",
                Name = TitleOf(node.Id),
                Extension = ChoreoStepAsset.Extension,
                Folder = slash > 0 ? driver.Path[..slash] : AssetIndex.RootFolder,
                DrawPreview = (draw, rect) => draw.Icon(Icon.StepAsset, rect.Center, 28.0f, Style.Color(StyleColor.Icon)),
                Commit = path => SaveStepTo(node, path),
            });
        }

        private string? SaveStepTo(ChoreoNode node, string path)
        {
            ChoreoStepData step = new() { Step = node.Step, Values = node.Values.DeepClone().AsObject() };
            int at = path.LastIndexOf('/');
            using IDisposable? entry = AssetUndo.Group("Save as Step Asset");
            string? created = AssetTemplates.CreateStep(at > 0 ? path[..at] : AssetIndex.RootFolder, path[(at + 1)..], step);
            if (created is null || ProjectService.Assets?.GuidOf(created) is not { } guid)
                return "The Step asset couldn't be saved (see the Console)";
            AssetUndo.Created(created);
            Do("Save as Step Asset", _ =>
            {
                node.Asset = guid;
                node.Step = string.Empty;
                node.Title = string.Empty;
                node.Values.Clear();
            });
            return null;
        }

        // ------------------------------------------------------------
        // Scripts
        // ------------------------------------------------------------

        private static ScriptLocator.ScriptFile? ScriptOf(string key) => key.Length == 0 ? null : ChoreoScriptFiles.Find(key);

        private static void OpenScript(string key)
        {
            if (ScriptOf(key) is { } file)
                ScriptEditor.Open(file.FullPath, file.Line);
        }
    }
}
