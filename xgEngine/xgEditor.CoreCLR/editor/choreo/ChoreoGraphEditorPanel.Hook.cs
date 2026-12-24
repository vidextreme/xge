// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Hook: XG_UI_TEST_CHOREO=<step>,... (one step every 30 frames from frame 200): open:<path>, select:<title>, slot:<name>,
    // wire:<source title>[=<pin>], comment:<text>, nothing, search:<text>, asset:<title>=<path> (Save as Step Asset),
    // navigator:<path>, entry:<name>, page:<name>, tab:<n>, right:<n>, frame, zoom:<n>, driver:<actor name> (adds a Choreo Driver with this
    // graph to a new actor), fill:<slot>=<actor name>, set:<field>=<json>, link:<field>=<entry>, breakpoint:<title>, preview, next,
    // continue, stop, arrange:<style>, actor:<name>, component:<actor>=<type>, start (Play On Start), play, endplay (the
    // editor's), reload, menu[:<title>], script:<slot>, undo, redo, save, wait, log. Logs [Choreo].
    public sealed partial class ChoreoGraphEditorPanel
    {
        private static int _hookFrame;

        public static void UpdateHook()
        {
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CHOREO") is not { Length: > 0 } hook || ++_hookFrame < 200 || (_hookFrame - 200) % 30 != 0)
                return;
            string[] steps = hook.Split(',', StringSplitOptions.RemoveEmptyEntries);
            int at = (_hookFrame - 200) / 30;
            if (at >= steps.Length)
                return;
            string[] parts = steps[at].Split(':', 2);
            string value = parts.Length > 1 ? parts[1] : string.Empty;
            if (parts[0] == "open")
                Open(value);
            else if (ImUI.RegisteredPanels.OfType<ChoreoGraphEditorPanel>().FirstOrDefault() is { Driver: not null } panel)
                panel.RunStep(parts[0], value);
            Debug.Log($"[Choreo] Hook {steps[at]}");
        }

        private ChoreoNode? NodeNamed(string title) => Graph.Nodes.Find(n => TitleOf(n.Id).Equals(title, StringComparison.OrdinalIgnoreCase));

        private void RunStep(string step, string value)
        {
            string[] pair = value.Split('=', 2);
            switch (step)
            {
                case "select" when NodeNamed(value) is { } node:
                    GoTo(node.Id);
                    _rightTab = 0;
                    break;
                case "wire" when NodeNamed(pair[0]) is { } source && Graph.Wires.Find(w => w.From == source.Id && (pair.Length < 2 || w.Pin.StartsWith(pair[1], StringComparison.Ordinal))) is { } wire:
                    _canvas.Select([], wire.Id);
                    _rightTab = 0;
                    break;
                case "comment" when Graph.Comments.Find(c => c.Text == value) is { } comment:
                    _canvas.Select([], null, comment.Id);
                    _rightTab = 0;
                    break;
                case "nothing":
                    _canvas.Select([]);
                    break;
                case "search":
                    _search.Text = value;
                    break;
                case "asset" when NodeNamed(pair[0]) is { } kept:
                    if (pair.Length < 2)
                        SaveAsStep(kept);
                    else
                        Debug.Log($"[Choreo] Save as Step Asset: {SaveStepTo(kept, pair[1]) ?? "done"}");
                    break;
                case "navigator":
                    PrefabMenus.SelectAsset(value);
                    break;
                case "slot" when Graph.Slots.Find(s => s.Name == value) is { } slot:
                    SelectItem(ItemKind.Slot, slot.Id);
                    break;
                case "entry" when Graph.Blackboard.Find(e => e.Name == value) is { } entry:
                    SelectItem(ItemKind.Entry, entry.Id);
                    break;
                case "page" when Graph.Pages.Find(p => p.Name == value) is { } page:
                    ShowPage(page.Id);
                    break;
                case "tab":
                    _lowerTab = int.Parse(value);
                    break;
                case "right":
                    _rightTab = int.Parse(value);
                    break;
                case "frame":
                    _canvas.Frame(false);
                    break;
                case "zoom":
                    _canvas.Zoom = float.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "driver":
                    HookDriver(value);
                    break;
                case "fill" when Graph.Slots.Find(s => s.Name == pair[0]) is { } filled && ChoreoDrivers.On(PreviewActor(), Guid) is { } driver:
                    if (new SerializedObject(driver).FindProperty("Bindings") is { } bindings)
                    {
                        ActorID actor = ActorBrowser.Active.List().Select(c => c.Actor).FirstOrDefault(a => ActorTree.GetName(a) == pair[1]);
                        bindings.Value = SerializedValues.Read(bindings.LiveFieldType, new System.Text.Json.Nodes.JsonObject
                        {
                            ["slots"] = new System.Text.Json.Nodes.JsonObject { [filled.Id] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { [ActorRef.Key] = (ulong)actor }) },
                        });
                    }
                    break;
                case "set" when SelectedNode is { } edited && Scope.DescOf(edited)?.Param(pair[0]) is { } param:
                    Edit(_ => ChoreoEdit.SetValue(edited, param, new System.Text.Json.Nodes.JsonObject { ["type"] = param.Type, ["value"] = System.Text.Json.Nodes.JsonNode.Parse(pair[1]) }));
                    break;
                case "link" when SelectedNode is { } linked && Scope.DescOf(linked)?.Param(pair[0]) is { } read && Graph.Blackboard.Find(e => e.Name == pair[1]) is { } source:
                    Edit(_ => ChoreoEdit.SetLink(linked, read, source.Id));
                    break;
                case "breakpoint" when NodeNamed(value) is { } marked:
                    ToggleBreakpoints([marked.Id]);
                    break;
                case "preview":
                    TogglePreview(PreviewActor());
                    break;
                case "next":
                    ChoreoPlays.Continue(true);
                    break;
                case "continue":
                    ChoreoPlays.Continue(false);
                    break;
                case "stop":
                    StopNow();
                    break;
                case "arrange" when Enum.TryParse(value, out ChoreoArrangeStyle style):
                    Arrange(style, value);
                    break;
                case "menu":
                    if (value.Length == 0)
                        OpenMenu("choreo.page", PageTarget(), menu => CreateEntries(menu, new Vector2(), null));
                    else if (NodeNamed(value) is { } clicked)
                        OpenMenu("choreo.node", NodeTarget(clicked.Id), menu => NodeEntries(menu, [clicked.Id]));
                    break;
                case "script":
                    ChoreoStepScript.Open(Graph.Slots.Find(s => s.Name == value)?.Type ?? string.Empty);
                    break;
                case "undo":
                    ChoreoUndoSource.Current?.Undo();
                    break;
                case "redo":
                    ChoreoUndoSource.Current?.Redo();
                    break;
                case "component":
                    if (ComponentCatalog.Types.FirstOrDefault(t => t.Type.Name == pair[1]) is { } added)
                        ActorTree.AddComponent(ActorBrowser.Active.List().Select(c => c.Actor).FirstOrDefault(a => ActorTree.GetName(a) == pair[0]), added.Key);
                    break;
                case "start" when ChoreoDrivers.On(PreviewActor(), Guid) is { } starting:
                    new SerializedObject(starting).FindProperty("PlayOnStart")!.BoolValue = true;
                    break;
                case "actor":
                    SceneManager.CreateActor(value);
                    break;
                case "play":
                    PlayMode.Play();
                    break;
                case "endplay":
                    PlayMode.Stop();
                    break;
                case "reload":
                    ProjectService.RequestReload();
                    break;
                case "save":
                    Driver!.Apply();
                    break;
                case "log":
                    HookLog();
                    break;
            }
        }

        private void HookDriver(string name)
        {
            ActorID actor = ActorBrowser.Active.List().Select(c => c.Actor).FirstOrDefault(a => ActorTree.GetName(a) == name);
            if (actor.Value == 0)
                actor = SceneManager.CreateActor(name)?.ID ?? ActorID.InvalidID;
            ComponentType? type = ComponentCatalog.Types.FirstOrDefault(t => t.Type.FullName == "xg.ChoreoDriver");
            if (type is not null)
                ActorTree.AddComponent(actor, type.Key);
            object? driver = type is null ? null : ChoreoDrivers.On(actor, string.Empty);
            bool set = false;
            if (driver is not null && new SerializedObject(driver).FindProperty("Graph") is { } graph)
            {
                object reference = graph.LiveFieldType.GetMethod("FromText")!.Invoke(null, [Guid])!;
                graph.Value = reference;
                set = ChoreoDrivers.GraphOf(driver) == Guid;
            }
            Debug.Log($"[Choreo] Driver on {name}: {(type is null ? "type not listed" : driver is null ? "not added" : set ? "added with the graph" : "added, graph not set")}, module type {type?.Type.Assembly.GetName().Name}");
        }

        private void HookLog()
        {
            Debug.Log($"[Choreo] {Driver!.Path} page {PageName(_page)}, {Graph.Nodes.Count} nodes, unsaved {Driver.HasPendingChanges}, {ChoreoScripts.Catalog.Steps.Count} Steps, {ChoreoScripts.Catalog.Conditions.Count} conditions, {ChoreoScripts.Catalog.Signals.Count} signal enums, play {_play.Shown?.Label ?? "none"} {_play.Shown?.State}, broken {ChoreoScripts.IsBroken}");
            foreach (string problem in ChoreoScripts.Catalog.Problems)
                Debug.Log($"[Choreo]   problem: {problem}");
            foreach (ChoreoNode node in Graph.Nodes)
                foreach (string issue in Scope.IssuesOf(node))
                    Debug.Log($"[Choreo]   {TitleOf(node.Id)}: {issue}");
            foreach (ChoreoPlayView.LogRow row in _play.Log)
                Debug.Log($"[Choreo]   {Seconds(row.Time)} {(row.Node.Length > 0 ? TitleOf(row.Node) : "play")} {LogText(row).Text}");
        }
    }
}
