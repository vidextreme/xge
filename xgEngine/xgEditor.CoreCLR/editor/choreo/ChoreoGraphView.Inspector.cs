// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The right column: the Inspector of what is selected in the graph, and the Choreo Driver tab.
    public sealed partial class ChoreoGraphView
    {
        private const string TypePopup = "cg_slot_type";
        private static readonly string[] _timeNames = ["Game", "Unscaled"];
        private static readonly string[] _playNames = ["Sequential", "Concurrent"];
        private static readonly string[] _reentryNames = ["Ignore", "Restart", "Play Again"];
        private static readonly string[] _pickNames = ["Random", "Weight", "Condition"];
        private static readonly string[] _sourceNames = ["Choreo Driver", "Step", "Code"];
        private static readonly string[] _holdsNames = ["One", "Many"];

        private readonly ComponentPicker _typePicker = new();
        private readonly ChoreoRowMarks _marks = new();
        private Vector2 _typePopupAt;

        private void DrawRight()
        {
            _rightTab = Tabs("##cg_right_tabs", Math.Clamp(_rightTab, 0, 1), "Inspector", "Choreo Driver");
            using ScrollAreaScope area = Gui.ScrollArea("##cg_right", default, ScrollAreaFlags.Padded);
            if (!area.IsOpen || Driver is not { Error: null })
                return;
            if (_rightTab == 1)
            {
                DrawDriverTab();
                return;
            }
            if (_canvas.SelectedNodes.Count > 1)
                DrawManyInspector();
            else if (SelectedNode is { } node)
                using (Gui.Id(node.Id))
                    DrawNodeInspector(node);
            else if (LifeOf(_canvas.SelectedWire) is { } linked)
                DrawLifeInspector(linked);
            else if (_canvas.SelectedWire is { } wire && Graph.FindWire(wire) is { } selected)
                DrawWireInspector(selected);
            else if (_canvas.SelectedArea is { } area2 && Graph.FindComment(area2) is { } comment)
                DrawCommentInspector(comment);
            else if (_item.Kind == ItemKind.Slot && Graph.FindSlot(_item.Id) is { } slot)
                DrawSlotInspector(slot);
            else if (_item.Kind == ItemKind.Entry && Graph.FindEntry(_item.Id) is { } entry)
                DrawEntryInspector(entry);
            else if (_item.Kind == ItemKind.Page && Graph.FindPage(_item.Id) is { } page)
                DrawPageInspector(page);
            else
                DrawGraphInspector();
        }

        private static CardScope Section(string id, string title, Icon icon, Color32? color = null) => Gui.Card(id, title, icon, null, color ?? Style.Color(StyleColor.Icon));

        // ------------------------------------------------------------
        // Graph, page, several nodes
        // ------------------------------------------------------------

        private void DrawGraphInspector()
        {
            using (Section("##cg_graph", Driver!.Name, Icon.Graph, AssetIndex.ChoreoGraphColor))
            {
                if (ChoreoFields.Pick("While Playing", Graph.WhilePlaying, _reentryNames, out ChoreoReentry picked))
                    Do("Change While Playing", graph => graph.WhilePlaying = picked);
                Gui.Tooltip("What Play does while the graph is still playing on that actor: Ignore keeps the running play, Restart starts over, Play Again adds another play");
                if (UIFields.Radio("time", "Time", (int)Graph.Time, _timeNames, "Game: follows the game's time and stands still while it is paused. Unscaled: real time, for menus over a paused game", out int time))
                    Do("Change Time", graph => graph.Time = (ChoreoTime)time);
                bool keep = Graph.KeepPlaying;
                if (Gui.Checkbox("Keep Playing", ref keep))
                    Do("Change Keep Playing", graph => graph.KeepPlaying = keep);
                Gui.Tooltip("Plays until it is stopped, so its Graph Signals can start flows at any time. The graph of a UI Document always does while the document is open");
                DrawSignalEnum("Signals");
            }
            List<ChoreoNode> broken = Graph.Nodes.Where(n => Scope.IssuesOf(n).Count > 0).ToList();
            if (broken.Count > 0)
                using (Section("##cg_graph_issues", $"Issues {broken.Count}", Icon.Warning, IssueColor))
                    foreach (ChoreoNode node in broken.Take(20))
                        if (NodeLink($"##issue_{node.Id}", node, Scope.IssuesOf(node)[0]))
                            GoTo(node.Id);
        }

        private bool NodeLink(string id, ChoreoNode node, string tooltip)
        {
            using CanvasScope canvas = Gui.Canvas(id, new Vector2(Gui.AvailableSize.x, 20.0f));
            float width = Gui.AvailableSize.x;
            Result hit = Gui.HitArea("##go", Rect.FromXYWH(0.0f, 0.0f, width, 20.0f));
            if (hit.Hovered())
                canvas.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 20.0f), Style.Color(StyleColor.ButtonHover), 3.0f);
            canvas.Draw.Icon(IconOf(node), new Vector2(9.0f, 10.0f), 12.0f, Style.Color(StyleColor.Icon));
            canvas.Draw.Text(new Vector2(20.0f, 3.0f), Style.Color(StyleColor.Text), Fit($"{TitleOf(node.Id)}  ({PageName(node.Page)})", width - 26.0f));
            Gui.Tooltip(tooltip);
            return hit.Clicked();
        }

        private void DrawPageInspector(ChoreoPage page)
        {
            using (Section("##cg_page_card", page.IsSubpage ? "Subpage" : "Page", page.IsSubpage ? Icon.Subpage : Icon.Graph))
            {
                NameRow($"page_{page.Id}", page.Name, name => ChoreoEdit.PageNameProblem(Graph, name, page.Id), name => Edit(_ => page.Name = name));
                Gui.PropertyLabel("Nodes", Graph.Nodes.Count(n => n.Page == page.Id && !ChoreoEdit.IsFixed(n)).ToString());
                if (page.IsSubpage)
                    Gui.PropertyLabel("Part of", PageName(page.Parent));
            }
        }

        private readonly Dictionary<string, string> _nameDrafts = new();

        // A name that is only taken over while it is valid.
        private void NameRow(string id, string value, Func<string, string?> check, Action<string> set)
        {
            string shown = _nameDrafts.GetValueOrDefault(id, value);
            if (ChoreoFields.Text(id, "Name", shown, out string typed, 128))
            {
                shown = typed;
                if (check(typed) is null)
                {
                    _nameDrafts.Remove(id);
                    set(typed.Trim());
                }
                else
                    _nameDrafts[id] = typed;
            }
            if (_nameDrafts.ContainsKey(id) && check(shown) is { } problem)
                ChoreoFields.Wrapped($"##{id}_problem", problem, IssueColor);
        }

        private void DrawManyInspector()
        {
            List<ChoreoNode> nodes = _canvas.SelectedNodes.Select(Graph.FindNode).OfType<ChoreoNode>().ToList();
            using (Section("##cg_many", $"{nodes.Count} Nodes", Icon.Graph))
            {
                foreach (ChoreoNode node in nodes.Take(12))
                    if (NodeLink($"##many_{node.Id}", node, "Show only this one"))
                        GoTo(node.Id);
                if (nodes.Count > 12)
                    Gui.Label($"and {nodes.Count - 12} more");
            }
            List<ChoreoNode> steps = nodes.Where(n => n.Kind == ChoreoNodeKind.Step).ToList();
            if (steps.Count < 2)
                return;
            using (Section("##cg_many_steps", $"{steps.Count} Steps", Icon.Script))
            {
                bool samePlay = steps.All(n => n.Play == steps[0].Play), sameReentry = steps.All(n => n.IfRunning == steps[0].IfRunning), sameSlot = steps.All(n => n.Slot == steps[0].Slot);
                if (ChoreoFields.Combo("Play", samePlay ? (int)steps[0].Play : -1, _playNames, out int play))
                    Do("Change Play", _ => steps.ForEach(n => n.Play = (StepPlayMode)play));
                if (ChoreoFields.Combo("If Running", sameReentry ? (int)steps[0].IfRunning : -1, _reentryNames, out int reentry))
                    Do("Change If Running", _ => steps.ForEach(n => n.IfRunning = (ChoreoReentry)reentry));
                if (ChoreoFields.Combo("Slot", sameSlot ? Graph.Slots.FindIndex(s => s.Id == steps[0].Slot) : -1, Graph.Slots.Select(s => s.Name).ToList(), out int slot))
                    Do("Change Slot", graph => steps.ForEach(n => n.Slot = graph.Slots[slot].Id));
            }
        }

        // ------------------------------------------------------------
        // Slots and Blackboard entries
        // ------------------------------------------------------------

        private void DrawSlotInspector(ChoreoSlot slot)
        {
            using (Section("##cg_slot_card", $"Slot: {slot.Name}", Icon.Actor, SlotColor(slot.Id)))
            {
                if (slot.IsSelf)
                    Gui.PropertyLabel("Name", "Self, the actor with the Choreo Driver");
                else
                    NameRow($"slot_{slot.Id}", slot.Name, name => NameProblem(name, Graph.Slots.Where(s => s != slot).Select(s => s.Name)), name => Edit(_ => slot.Name = name));
                if (ChoreoFields.Text($"slotdesc_{slot.Id}", "Description", slot.Description, out string description))
                    Edit(_ => slot.Description = description);
                if (!slot.IsSelf && ChoreoFields.Combo("Holds", slot.Many ? 1 : 0, _holdsNames, out int holds))
                    Do("Change Holds", _ => slot.Many = holds == 1);
                ComponentIcon icon = TypeIcon(slot.Type);
                Result row = Gui.PickerField("Type", slot.Type.Length > 0 ? ChoreoCatalog.ShortName(slot.Type) : "Actor", icon.Icon, icon.Color, open: _typePicker.IsOpen);
                Rect field = Gui.ItemRect;
                Gui.Tooltip("The component an actor needs to go in this slot. Actor takes any");
                if (row.Clicked())
                {
                    _typePopupAt = new Vector2(MathF.Max(field.max.x - ComponentPicker.Width, field.min.x), field.max.y + 2.0f);
                    _typePicker.Open(true);
                }
                if (_typePicker.DrawKey(_typePopupAt, slot.Type.Length > 0 ? slot.Type : ComponentPicker.AnyActor) is { } type)
                    ChangeSlotType(slot, type == ComponentPicker.AnyActor ? string.Empty : type);
                if (!slot.IsSelf)
                {
                    if (ChoreoFields.Pick("Filled By", slot.FilledBy, _sourceNames, out ChoreoSlotSource source))
                        Do("Change Filled By", _ => slot.FilledBy = source);
                    Gui.Tooltip("Choreo Driver: set on the component in the scene. Step: a Step puts its result in. Code: passed to Play()");
                    bool required = slot.Required;
                    if (Gui.Checkbox("Required", ref required))
                        Do("Change Required", _ => slot.Required = required);
                    Gui.Tooltip("The graph doesn't start while the slot is empty");
                }
                if (_play.Shown is not null && _play.Slot(slot.Id) is { } holdsNow)
                    Gui.PropertyLabel("Now", holdsNow.Length > 0 ? holdsNow : "empty");
            }
            DrawUsers(Scope.SlotUsers(slot.Id));
            if (ChoreoFields.Buttons("##cg_slot_script", (Icon.CSharpFile, "Create Step Script...", "Write a new Step that gets this slot's type", true)) == 0)
                ChoreoStepScript.Open(slot.Type);
        }

        private static string? NameProblem(string name, IEnumerable<string> taken) =>
            name.Trim().Length == 0 ? "Enter a name" : taken.Contains(name.Trim(), StringComparer.OrdinalIgnoreCase) ? "This name is taken" : null;

        private void ChangeSlotType(ChoreoSlot slot, string type)
        {
            if (slot.Type == type)
                return;
            List<ChoreoNode> lost = Scope.LostByType(slot, type);
            void Set() => Do($"Change {slot.Name} to {(type.Length > 0 ? ChoreoCatalog.ShortName(type) : "Actor")}", _ => slot.Type = type);
            if (lost.Count == 0)
                Set();
            else
                Ask($"Change Type of {slot.Name}", $"{lost.Count} {(lost.Count == 1 ? "Step needs" : "Steps need")} the type it has now and would fail:", UserLines(lost), "Change", Set);
        }

        private void DrawUsers(List<ChoreoNode> users)
        {
            using (Section("##cg_users", $"Used by {users.Count}", Icon.Link))
            {
                if (users.Count == 0)
                    Gui.Label("Nothing uses it yet.");
                foreach (ChoreoNode user in users.Take(12))
                    if (NodeLink($"##user_{user.Id}", user, "Show it"))
                        GoTo(user.Id);
                if (users.Count > 12)
                    Gui.Label($"and {users.Count - 12} more");
            }
        }

        // The types an entry can have: the built-in ones, then the project's [Signal] enums and those in use.
        private List<string> EntryTypes() => ChoreoValues.TypeNames.Concat(Scope.Catalog.Signals.Select(s => s.Key))
            .Concat(Scope.Catalog.Steps.SelectMany(s => s.Params).Select(p => p.ValueType).Where(t => t.Contains(','))).Concat(Graph.Blackboard.Select(e => e.Type)).Distinct().ToList();

        private void DrawEntryInspector(ChoreoEntry entry)
        {
            using (Section("##cg_entry_card", $"Blackboard: {entry.Name}", Icon.Data, Style.Color(StyleColor.IconData)))
            {
                NameRow($"entry_{entry.Id}", entry.Name, name => NameProblem(name, Graph.Blackboard.Where(e => e != entry).Select(e => e.Name)), name => Edit(_ => entry.Name = name));
                List<string> types = EntryTypes();
                if (ChoreoFields.Combo("Type", types.IndexOf(entry.Type), types.Select(ChoreoCatalog.ShortName).ToList(), out int picked))
                {
                    string type = types[picked];
                    List<ChoreoNode> readers = Scope.EntryReaders(entry.Id);
                    void Set() => Do($"Change {entry.Name} to {ChoreoCatalog.ShortName(type)}", graph => ChoreoEdit.SetEntryType(graph, entry, type));
                    if (readers.Count == 0)
                        Set();
                    else
                        Ask($"Change Type of {entry.Name}", $"{readers.Count} {(readers.Count == 1 ? "node reads" : "nodes read")} it as {ChoreoCatalog.ShortName(entry.Type)}:", UserLines(readers), "Change", Set);
                }
                if (ChoreoScripts.ValueType(entry.Type) is { } live)
                {
                    if (ChoreoFields.Value($"entry_{entry.Id}", "Default", live, null, entry.Value, out JsonNode? value))
                        Edit(_ => entry.Value = value);
                }
                else
                    Gui.PropertyLabel("Default", "type missing");
                if (ChoreoFields.Text($"entrytip_{entry.Id}", "Tooltip", entry.Tooltip, out string tooltip))
                    Edit(_ => entry.Tooltip = tooltip);
                if (_play.Shown is not null && _play.Entry(entry.Id) is { } now)
                    Gui.PropertyLabel("Now", now);
            }
            DrawUsers(Scope.EntryUsers(entry.Id));
        }

        // ------------------------------------------------------------
        // Wires and comments
        // ------------------------------------------------------------

        private void DrawWireInspector(ChoreoWire wire)
        {
            using (Section("##cg_wire", "Wire", Icon.Link))
            {
                string pin = ChoreoWire.BranchOf(wire.Pin) is >= 0 and int branch ? $", branch {branch + 1}" : wire.Pin.StartsWith(ChoreoWire.SignalPrefix, StringComparison.Ordinal) ? $", {wire.Pin[ChoreoWire.SignalPrefix.Length..]}" : string.Empty;
                Gui.PropertyLabel("From", TitleOf(wire.From) + pin);
                Gui.PropertyLabel("To", TitleOf(wire.To));
                switch (ChoreoFields.Buttons("##cg_wire_ends", (Icon.None, "Show Start", "Go to the node it comes from", true), (Icon.None, "Show End", "Go to the node it goes to", true)))
                {
                    case 0:
                        GoTo(wire.From);
                        return;
                    case 1:
                        GoTo(wire.To);
                        return;
                }
                List<ChoreoWire> siblings = Graph.Wires.Where(w => w.From == wire.From && w.Pin == wire.Pin).ToList();
                int at = siblings.IndexOf(wire);
                if (siblings.Count > 1)
                {
                    Gui.PropertyLabel("Order", $"{at + 1} of {siblings.Count}");
                    Gui.Tooltip("Flows from one pin start in this order, in the same frame");
                    int moved = ChoreoFields.Buttons("##cg_wire_order", (Icon.None, "Move Up", "Starts earlier", at > 0), (Icon.None, "Move Down", "Starts later", at < siblings.Count - 1));
                    if (moved >= 0)
                        Do("Move Wire", graph => ChoreoEdit.MoveWire(graph, wire, moved == 0 ? -1 : 1));
                }
                if (_play.Shown is not null)
                    Gui.PropertyLabel("Passed", _play.Wire(wire.Id) is { Count: > 0 } passed
                        ? $"{(passed.Count == 1 ? "once" : $"{passed.Count} times")}, last at {Seconds(passed.Last)}{(passed.About.Length > 0 ? $", with {passed.About}" : string.Empty)}" : "not yet");
            }
        }

        private void DrawCommentInspector(ChoreoComment comment)
        {
            using (Section("##cg_comment", "Comment", Icon.Message))
            {
                if (ChoreoFields.Lines($"comment_{comment.Id}", comment.Text, 60.0f, "Comment", out string text))
                    Edit(_ => comment.Text = text);
                List<string> names = ChoreoEdit.ColorNames.Append("Custom").ToList();
                int at = Array.IndexOf(ChoreoEdit.ColorNames, comment.Color);
                if (ChoreoFields.Combo("Color", at < 0 ? names.Count - 1 : at, names, out int picked))
                    Do("Change Comment Color", _ => comment.Color = picked < ChoreoEdit.ColorNames.Length ? ChoreoEdit.ColorNames[picked] : ChoreoEdit.ColorOf(comment.Color) ?? "#5a6068");
                if (at < 0)
                {
                    Color32 now = ComponentIcons.Resolve(nameof(Icon.Message), comment.Color, Icon.Message).Color;
                    ValueHolder holder = new() { Value = new Color(now.r / 255.0f, now.g / 255.0f, now.b / 255.0f) };
                    EditorGUI.PropertyField(ValueProperty.Create(holder, $"comment_{comment.Id}", typeof(Color)), "Custom Color");
                    if (holder.Value is Color color)
                    {
                        static int Byte(float value) => (int)MathF.Round(Math.Clamp(value, 0.0f, 1.0f) * 255.0f);
                        string hex = $"#{Byte(color.r):x2}{Byte(color.g):x2}{Byte(color.b):x2}";
                        if (hex != $"#{now.r:x2}{now.g:x2}{now.b:x2}")
                            Edit(_ => comment.Color = hex);
                    }
                }
            }
        }

        // ------------------------------------------------------------
        // Nodes
        // ------------------------------------------------------------

        private void DrawNodeInspector(ChoreoNode node)
        {
            ChoreoScope scope = Scope;
            ChoreoStepDesc? desc = scope.DescOf(node);
            using (Section("##cg_node", TitleOf(node.Id), IconOf(node), TileOf(node).a > 0 ? Style.Color(StyleColor.Icon) : null))
            {
                if (node.Asset.Length > 0)
                    DrawAssetRow(node);
                else if (node.Kind == ChoreoNodeKind.Step && desc is not null && desc.Tooltip.Length > 0)
                    ChoreoFields.Wrapped("##cg_node_tip", desc.Tooltip, Style.Color(StyleColor.TextDim));
                else if (node.Kind != ChoreoNodeKind.Step)
                    ChoreoFields.Wrapped("##cg_node_tip", KindTooltip(node.Kind), Style.Color(StyleColor.TextDim));
                if (!ChoreoEdit.IsFixed(node) && node.Kind != ChoreoNodeKind.Terminus && ChoreoFields.Text($"title_{node.Id}", "Name", node.Title, out string title, 128))
                    Edit(_ => node.Title = title);
                if (desc is not null && desc.Params.Exists(p => !p.IsSlot))
                {
                    Gui.Space(2.0f);
                    DrawParams(desc, node);
                }
                foreach (string orphan in scope.Orphans(node))
                    if (ChoreoFields.Buttons($"##orphan_{orphan}", (Icon.Trash, $"Discard {orphan}", "The Step no longer has this value", true)) == 0)
                    {
                        Do($"Discard {orphan}", _ =>
                        {
                            node.Values.Remove(orphan);
                            node.Links.Remove(orphan);
                        });
                        break;
                    }
            }
            List<string> issues = scope.IssuesOf(node);
            if (issues.Count > 0)
                using (Section("##cg_issues", "Issues", Icon.Warning, IssueColor))
                    for (int i = 0; i < issues.Count; i++)
                        ChoreoFields.Wrapped($"##cg_issue{i}", issues[i], Style.Color(StyleColor.Text));
            switch (node.Kind)
            {
                case ChoreoNodeKind.Step:
                    DrawStepRules(node, desc);
                    DrawSignalPins(node, desc);
                    break;
                case ChoreoNodeKind.SetValue:
                    DrawSetValue(node);
                    break;
                case ChoreoNodeKind.GraphSignal:
                    DrawGraphSignal(node);
                    break;
                case ChoreoNodeKind.Terminus:
                    if (Graph.FindPage(node.Subpage) is { } subpage)
                        using (Section("##cg_subpage", "Subpage", Icon.Subpage))
                        {
                            NameRow($"page_{subpage.Id}", subpage.Name, name => ChoreoEdit.PageNameProblem(Graph, name, subpage.Id), name => Edit(_ => subpage.Name = name));
                            if (ChoreoFields.Buttons("##cg_open_subpage", (Icon.Subpage, "Open Subpage", "Same as a double-click on the node", true)) == 0)
                                ShowPage(subpage.Id);
                        }
                    break;
                case not ChoreoNodeKind.Join when node.HasBranches:
                    DrawBranches(node);
                    using (Section("##cg_this_node", "This Node", Icon.Settings))
                        LivesWithRow(node);
                    break;
            }
            if (!ChoreoEdit.IsFixed(node))
                DrawNote(node, desc);
            DrawLiveValues(node, desc);
        }

        private void DrawLifeInspector(ChoreoNode node)
        {
            using (Section("##cg_life", "Lives With", Icon.Link))
            {
                ChoreoFields.Wrapped("##cg_life_tip", $"{TitleOf(node.Id)} ends when {TitleOf(node.LivesWith)} ends or is stopped. The flow doesn't go on from it then.", Style.Color(StyleColor.TextDim));
                switch (ChoreoFields.Buttons("##cg_life_ends", (Icon.None, "Show Start", "Go to the node it lives with", true), (Icon.None, "Show End", "Go to the node that ends with it", true)))
                {
                    case 0:
                        GoTo(node.LivesWith);
                        break;
                    case 1:
                        GoTo(node.Id);
                        break;
                }
            }
        }

        // The nodes of its page it could live with.
        private void LivesWithRow(ChoreoNode node)
        {
            if (!node.TakesTime)
                return;
            List<ChoreoNode> owners = Graph.Nodes.Where(n => n.Id == node.LivesWith || ChoreoEdit.CanLiveWith(Graph, node, n) is null).ToList();
            if (ChoreoFields.Combo("Lives With", node.LivesWith.Length == 0 ? 0 : owners.FindIndex(n => n.Id == node.LivesWith) + 1, owners.Select(n => TitleOf(n.Id)).Prepend("None").ToList(), out int picked))
                Do("Change Lives With", _ => node.LivesWith = picked == 0 ? string.Empty : owners[picked - 1].Id);
            Gui.Tooltip("It ends when that node ends or is stopped. Without a wire into it, it also starts with it");
        }

        private void DrawAssetRow(ChoreoNode node)
        {
            int overrides = Scope.Overrides(node);
            Gui.PropertyLabel("Step Asset", ChoreoGraphDriver.StepName(node.Asset));
            Gui.PropertyLabel("Overrides", overrides == 0 ? "None" : overrides.ToString());
            if (ChoreoFields.Buttons("##cg_open_asset", (Icon.StepAsset, "Open", "Show the Step asset in the Inspector", Scope.Asset(node.Asset) is not null),
                    (Icon.Undo, "Revert All", "Back to the Step asset's values", overrides > 0)) is >= 0 and int picked)
            {
                if (picked == 0)
                    ShowStepAsset(node.Asset);
                else
                    Do("Revert All", _ =>
                    {
                        node.Values.Clear();
                        node.Links.Clear();
                    });
            }
        }

        private void DrawParams(ChoreoStepDesc desc, ChoreoNode node)
        {
            foreach (ChoreoParamDesc param in desc.Params)
            {
                if (param.IsSlot)
                    continue;
                JsonNode? baseField = Scope.BaseValue(node, param);
                bool own = ChoreoScope.IsOwn(node, param);
                string? link = ChoreoScope.LinkOf(node.Links, param);
                string here = link is not null ? Graph.FindEntry(link)?.Name ?? "missing" : ValueText((Scope.ValueOf(node, param) as JsonObject)?["value"]);
                string from = node.Asset.Length > 0 ? ChoreoGraphDriver.StepName(node.Asset) : "Default";
                _marks.Own = node.Asset.Length > 0 && own;
                _marks.Tooltip = $"{from}: {ValueText((baseField as JsonObject)?["value"])} -> Here: {here}";
                _marks.Revert = () => Do($"Revert {param.Label}", _ => ChoreoEdit.Clear(node, param));
                DrawParam($"{node.Id}_{param.Name}", Scope.KeyOf(node), param, false, link, Scope.ValueOf(node, param),
                    field => Edit(_ => ChoreoEdit.SetValue(node, param, field)),
                    entry => Do(entry is null ? $"Stop Reading {param.Label}" : $"Read {param.Label} from Blackboard", _ =>
                    {
                        if (entry is null)
                            ChoreoEdit.Clear(node, param);
                        else
                            ChoreoEdit.SetLink(node, param, entry);
                    }),
                    menu =>
                    {
                        menu.Item(node.Asset.Length > 0 ? "Revert" : "Reset to Default", Icon.Undo, () => Do($"Revert {param.Label}", _ => ChoreoEdit.Clear(node, param)), enabled: own);
                        if (node.Asset.Length > 0)
                            menu.Item("Apply to Asset", Icon.Save, () => ApplyToAsset(node, param), enabled: own && link is null && Scope.Asset(node.Asset) is not null,
                                tooltip: "Changes the Step asset for every graph that uses it. Saved with this graph");
                    }, node.Slot);
            }
        }

        // One value of a Step or condition: its own field, or the Blackboard entry it reads. _marks holds what is overridden.
        private void DrawParam(string id, string key, ChoreoParamDesc param, bool condition, string? link, JsonNode? field, Action<JsonNode?> set, Action<string?> read, Action<ContextMenu>? more, string acting = ChoreoSlot.SelfId)
        {
            List<ChoreoEntry> entries = Graph.Blackboard.Where(e => e.Type == param.ValueType).ToList();
            void OpenFieldMenu() => OpenMenu("choreo.field", new ContextMenuTarget(Icon.Data, param.Label, ChoreoCatalog.ShortName(param.ValueType)), menu =>
            {
                if (entries.Count > 0)
                    menu.List("Read From Blackboard", entries.Select(e => new ContextMenu.ListItem(e.Name, Icon.Data, () => read(e.Id), Hint: ValueText(e.Value))).ToList());
                else
                    menu.Item("Read From Blackboard", Icon.Data, () => { }, enabled: false, tooltip: $"The Blackboard has no {ChoreoCatalog.ShortName(param.ValueType)}");
                if (link is not null)
                    menu.Item("Use Own Value", Icon.None, () => read(null));
                more?.Invoke(menu);
            });
            _marks.Menu = OpenFieldMenu;
            _marks.Linkable = entries.Count > 0;
            UIGraphs.Shown = acting == ChoreoSlot.SelfId ? UIGraphs.DocumentOf(Guid) : null;
            IPropertyRowDecorator? before = EditorGUI.RowDecorator;
            EditorGUI.RowDecorator = _marks;
            try
            {
                if (link is not null)
                {
                    using (EditorGUI.NamedRow(param.Name))
                    {
                        ChoreoEntry? entry = Graph.FindEntry(link);
                        if (Gui.PickerField(param.Label, entry?.Name ?? "missing", Icon.Data, entry is null ? IssueColor : Style.Color(StyleColor.IconData)).Clicked())
                            OpenFieldMenu();
                        Gui.Tooltip("Reads the Blackboard when the Step starts. Click to change");
                    }
                }
                else if (ChoreoFields.Param(id, key, param, condition, field, out JsonNode? edited))
                    set(edited);
            }
            finally
            {
                EditorGUI.RowDecorator = before;
                UIGraphs.Shown = null;
            }
        }

        // Picks a slot; those without the needed type say so, and a new fitting one can be made.
        private void SlotRow(string label, string current, string need, bool none, string? tooltip, Action<string> set)
        {
            List<string> names = new(), ids = new();
            if (none)
            {
                names.Add("None");
                ids.Add(string.Empty);
            }
            foreach (ChoreoSlot slot in Graph.Slots)
            {
                if (none && slot.IsSelf)
                    continue;
                names.Add(Scope.Fits(slot, need) ? slot.Name : $"{slot.Name}  (not {ChoreoCatalog.ShortName(need)})");
                ids.Add(slot.Id);
            }
            names.Add("New Slot...");
            if (ChoreoFields.Combo(label, ids.IndexOf(current), names, out int picked))
            {
                if (picked < ids.Count)
                    Do($"Change {label}", _ => set(ids[picked]));
                else
                    PromptNew("Create Slot", need.Length > 0 ? ChoreoCatalog.ShortName(need) : "New Slot", Icon.Actor, Graph.Slots.Select(s => s.Name), name => Do($"Add Slot {name}", graph =>
                    {
                        ChoreoSlot slot = new() { Name = name, Type = need, FilledBy = none ? ChoreoSlotSource.Step : ChoreoSlotSource.ChoreoDriver };
                        graph.Slots.Add(slot);
                        set(slot.Id);
                    }));
            }
            if (tooltip is not null)
                Gui.Tooltip(tooltip);
        }

        private void DrawStepRules(ChoreoNode node, ChoreoStepDesc? desc)
        {
            using (Section("##cg_this_node", "This Node", Icon.Settings))
            {
                if (desc is null || desc.UsesSlot)
                    SlotRow("Slot", node.Slot, desc?.SlotType ?? string.Empty, false, desc is { SlotType.Length: > 0 } ? $"The actor it acts on. It needs a {ChoreoCatalog.ShortName(desc.SlotType)}" : "The actor it acts on", id => node.Slot = id);
                foreach (ChoreoParamDesc param in desc?.Params.Where(p => p.IsSlot) ?? Array.Empty<ChoreoParamDesc>())
                    SlotRow(param.Label, ChoreoScope.LinkOf(node.SlotLinks, param) ?? ChoreoSlot.SelfId, param.SlotType, false, null, id => node.SlotLinks[param.Name] = id);
                if (ChoreoFields.Pick("Play", node.Play, _playNames, out StepPlayMode play))
                    Do("Change Play", _ => node.Play = play);
                Gui.Tooltip("Sequential: the flow goes on when the Step has finished. Concurrent: it goes on at once");
                if (ChoreoFields.Pick("If Running", node.IfRunning, _reentryNames, out ChoreoReentry reentry))
                    Do("Change If Running", _ => node.IfRunning = reentry);
                Gui.Tooltip("What happens when a flow reaches the Step while it is still running");
                LivesWithRow(node);
                if (desc?.GivesActor == true || node.PutResultIn.Length > 0)
                    SlotRow("Put Result In", node.PutResultIn, string.Empty, true, "The slot that gets the actor this Step gives back", id => node.PutResultIn = id);
            }
        }

        private void DrawSignalPins(ChoreoNode node, ChoreoStepDesc? desc)
        {
            ChoreoSignalsDesc? signals = Scope.Catalog.SignalEnum(Graph.Signals);
            List<ChoreoSignalPin> missing = node.Signals.Where(s => signals?.Current(s.Name) is null).ToList();
            if (missing.Count == 0 && (signals is null || desc?.SendsSignals != true && node.Signals.Count == 0))
                return;
            using (Section("##cg_node_signals", "Signals", Icon.Signal))
            {
                foreach ((string name, string[] _) in signals?.Values ?? new List<(string, string[])>())
                {
                    ChoreoSignalPin? pin = node.Signals.Find(s => signals!.Current(s.Name) == name);
                    bool on = pin is not null;
                    if (Gui.Checkbox(name, ref on))
                    {
                        Do(on ? $"Show Signal {name}" : $"Hide Signal {name}", graph => ChoreoEdit.SetSignal(graph, node, pin?.Name ?? name, on));
                        return;
                    }
                    Gui.Tooltip("Shows the signal as a pin. A flow starts there each time this Step sends it");
                    if (pin is not null)
                        using (Gui.Id(name))
                            SlotRow("  Put Context In", pin.PutContextIn, string.Empty, true, "The slot that gets the object sent along with the signal", id => pin.PutContextIn = id);
                }
                foreach (ChoreoSignalPin pin in missing)
                {
                    ChoreoFields.Wrapped($"##missing_{pin.Name}", $"{pin.Name} is not a signal of this graph", IssueColor);
                    List<string> names = (signals?.Values.Select(v => v.Name) ?? Array.Empty<string>()).Append("Remove").ToList();
                    using (Gui.Id("missing_" + pin.Name))
                        if (ChoreoFields.Combo("  Replace With", -1, names, out int picked))
                        {
                            Do(picked == names.Count - 1 ? $"Remove Signal {pin.Name}" : $"Replace Signal {pin.Name}", graph =>
                            {
                                if (picked == names.Count - 1)
                                    ChoreoEdit.SetSignal(graph, node, pin.Name, false);
                                else
                                    ChoreoEdit.ReplaceSignal(graph, node, pin.Name, names[picked]);
                            });
                            return;
                        }
                }
            }
        }

        private void DrawGraphSignal(ChoreoNode node)
        {
            using (Section("##cg_graph_signal", "Graph Signal", Icon.Signal))
            {
                List<string> names = Scope.Catalog.SignalEnum(Graph.Signals)?.Values.Select(v => v.Name).ToList() ?? new List<string>();
                if (names.Count == 0)
                    ChoreoFields.Wrapped("##cg_no_enum", "The graph has no signals yet. Pick an enum in the Signals group on the left.", Style.Color(StyleColor.TextDim));
                else if (ChoreoFields.Combo("Signal", names.IndexOf(node.Signal), names, out int picked))
                    Do("Change Signal", _ => node.Signal = names[picked]);
                SlotRow("Put Context In", node.PutContextIn, string.Empty, true, "The slot that gets the object sent along with the signal", id => node.PutContextIn = id);
            }
        }

        private void DrawSetValue(ChoreoNode node)
        {
            using (Section("##cg_set_value", "Set Value", Icon.Data, Style.Color(StyleColor.IconData)))
            {
                if (Graph.Blackboard.Count == 0)
                {
                    ChoreoFields.Wrapped("##cg_no_entries", "The Blackboard is empty. Add an entry on the left.", Style.Color(StyleColor.TextDim));
                    return;
                }
                ChoreoEntry? entry = Graph.FindEntry(node.Entry);
                if (ChoreoFields.Combo("Entry", entry is null ? -1 : Graph.Blackboard.IndexOf(entry), Graph.Blackboard.Select(e => e.Name).ToList(), out int picked))
                    Do("Change Entry", graph =>
                    {
                        ChoreoEntry next = graph.Blackboard[picked];
                        node.Value = entry is null ? next.Value?.DeepClone() : ChoreoValues.Convert(node.Value, entry.Type, next.Type);
                        node.Entry = next.Id;
                    });
                else if (entry is not null && ChoreoScripts.ValueType(entry.Type) is { } live && ChoreoFields.Value($"set_{node.Id}", "Value", live, null, node.Value, out JsonNode? value))
                    Edit(_ => node.Value = value);
            }
        }

        // ------------------------------------------------------------
        // Compositions
        // ------------------------------------------------------------

        private void DrawBranches(ChoreoNode node)
        {
            using (Section("##cg_composition", node.Kind == ChoreoNodeKind.Repeat ? "Rounds" : "Branches", Icon.Branch))
            {
                if (node.Kind == ChoreoNodeKind.Repeat)
                {
                    int count = node.Count;
                    if (Gui.Field("Rounds", ref count) && count != node.Count)
                        Edit(_ => node.Count = Math.Max(count, 0));
                    Gui.Tooltip("0 repeats until the play stops");
                    return;
                }
                if (node.Kind == ChoreoNodeKind.Pick)
                {
                    if (ChoreoFields.Pick("Choose By", node.ChooseBy, _pickNames, out ChoreoPickBy by))
                        Do("Change Choose By", _ => node.ChooseBy = by);
                    if (node.ChooseBy != ChoreoPickBy.Condition)
                    {
                        bool again = node.DontRepeatLast;
                        if (Gui.Checkbox("Don't Repeat Last", ref again))
                            Do("Change Don't Repeat Last", _ => node.DontRepeatLast = again);
                    }
                }
                float weights = node.Branches.Sum(b => MathF.Max(b.Weight, 0.0f));
                for (int i = 0; i < node.Branches.Count; i++)
                    using (Gui.Id(i))
                        if (DrawBranch(node, i, weights))
                            break;
                if (ChoreoFields.Buttons("##cg_add_branch", (Icon.Plus, "Add Branch", "One more pin at the end", true)) == 0)
                    Do("Add Branch", _ => node.Branches.Add(new ChoreoBranch()));
            }
        }

        // Returns true when the branches changed.
        private bool DrawBranch(ChoreoNode node, int index, float weights)
        {
            ChoreoBranch branch = node.Branches[index];
            string to = string.Join(", ", Graph.Wires.Where(w => w.From == node.Id && w.Pin == ChoreoWire.BranchPin(index)).Select(w => TitleOf(w.To)));
            Gui.Space(3.0f);
            float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
            bool changed = false;
            using (CanvasScope row = Gui.Canvas("##branch_row", new Vector2(width, 22.0f)))
            {
                row.Draw.RectFilled(Rect.FromXYWH(0.0f, 0.0f, width, 22.0f), Style.Color(StyleColor.HeaderBg), 3.0f);
                row.Draw.Text(new Vector2(8.0f, 4.0f), Style.Color(StyleColor.Text), Fit($"{index + 1}   {(to.Length > 0 ? to : "not wired")}", width - 80.0f));
                (string Id, string Text, string Tooltip, bool Enabled, Action Run)[] tools =
                [
                    ("##up", "^", "Move up", index > 0, () => Do("Move Branch", graph => ChoreoEdit.MoveBranch(graph, node, index, -1))),
                    ("##down", "v", "Move down", index < node.Branches.Count - 1, () => Do("Move Branch", graph => ChoreoEdit.MoveBranch(graph, node, index, 1))),
                    ("##remove", "x", "Remove the branch and its wires", node.Branches.Count > 1, () => Do("Remove Branch", graph => ChoreoEdit.RemoveBranch(graph, node, index))),
                ];
                for (int i = 0; i < tools.Length && !changed; i++)
                {
                    Rect cell = Rect.FromXYWH(width - (tools.Length - i) * 22.0f, 1.0f, 20.0f, 20.0f);
                    Result hit = Gui.HitArea(tools[i].Id, cell);
                    Gui.Tooltip(tools[i].Tooltip);
                    if (tools[i].Enabled && hit.Hovered())
                        row.Draw.RectFilled(cell, Style.Color(StyleColor.ButtonHover), 3.0f);
                    Color32 color = Style.Color(tools[i].Enabled ? StyleColor.Text : StyleColor.TextDim);
                    Vector2 c = cell.Center;
                    if (i == 0)
                        row.Draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y + 2.5f), new Vector2(c.x, c.y - 3.0f), new Vector2(c.x + 4.0f, c.y + 2.5f), color);
                    else if (i == 1)
                        row.Draw.TriangleFilled(new Vector2(c.x - 4.0f, c.y - 2.5f), new Vector2(c.x + 4.0f, c.y - 2.5f), new Vector2(c.x, c.y + 3.0f), color);
                    else
                    {
                        row.Draw.Line(new Vector2(c.x - 3.5f, c.y - 3.5f), new Vector2(c.x + 3.5f, c.y + 3.5f), color, 1.4f);
                        row.Draw.Line(new Vector2(c.x - 3.5f, c.y + 3.5f), new Vector2(c.x + 3.5f, c.y - 3.5f), color, 1.4f);
                    }
                    if (tools[i].Enabled && hit.Clicked())
                    {
                        tools[i].Run();
                        changed = true;
                    }
                }
            }
            if (changed || node.Kind != ChoreoNodeKind.Pick)
                return changed;
            if (node.ChooseBy == ChoreoPickBy.Weight)
            {
                float weight = branch.Weight;
                if (Gui.Field("Weight", ref weight, 0.05f) && weight != branch.Weight)
                    Edit(_ => branch.Weight = MathF.Max(weight, 0.0f));
                Gui.Tooltip(weights > 0.0f ? $"{MathF.Max(branch.Weight, 0.0f) / weights * 100.0f:0}% of the time" : "Every weight is 0, so nothing is picked");
            }
            else if (node.ChooseBy == ChoreoPickBy.Condition)
                DrawCondition($"{node.Id}_{index}", branch);
            return false;
        }

        private void DrawCondition(string id, ChoreoBranch branch)
        {
            List<ChoreoStepDesc> all = Scope.Catalog.Conditions.OrderBy(c => c.Category, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> names = all.Select(c => c.Category.Length > 0 ? $"{c.Category} > {c.Title}" : c.Title).Prepend("Otherwise").ToList();
            ChoreoStepDesc? desc = branch.Condition is { Key.Length: > 0 } set ? Scope.Catalog.Condition(set.Key) : null;
            int at = branch.Condition is not { Key.Length: > 0 } ? 0 : desc is null ? -1 : all.IndexOf(desc) + 1;
            if (ChoreoFields.Combo("Condition", at, names, out int picked))
            {
                Do("Change Condition", _ => branch.Condition = picked == 0 ? null : new ChoreoCondition { Key = all[picked - 1].Key, Slot = Scope.SlotFor(all[picked - 1].SlotType) });
                return;
            }
            Gui.Tooltip(all.Count == 0 ? "The project has no [Condition] functions yet. Otherwise is always true" : "The first branch whose condition is true plays. Otherwise is always true");
            if (branch.Condition is not { Key.Length: > 0 } condition)
                return;
            if (desc is null)
            {
                ChoreoFields.Wrapped("##condition_missing", $"{condition.Key.Split(',')[0]} no longer exists", IssueColor);
                return;
            }
            bool invert = condition.Invert;
            if (Gui.Checkbox("Invert", ref invert))
                Do("Invert Condition", _ => condition.Invert = invert);
            if (desc.UsesSlot)
                SlotRow("Slot", condition.Slot, desc.SlotType, false, "The actor it asks", slot => condition.Slot = slot);
            foreach (ChoreoParamDesc param in desc.Params)
            {
                if (param.IsSlot)
                {
                    SlotRow(param.Label, ChoreoScope.LinkOf(condition.SlotLinks, param) ?? ChoreoSlot.SelfId, param.SlotType, false, null, slot => condition.SlotLinks[param.Name] = slot);
                    continue;
                }
                void Clear()
                {
                    foreach (string name in param.Former.Append(param.Name))
                    {
                        condition.Values.Remove(name);
                        condition.Links.Remove(name);
                    }
                }
                _marks.Own = false;
                DrawParam($"{id}_{param.Name}", condition.Key, param, true, ChoreoScope.LinkOf(condition.Links, param), ChoreoScope.Field(condition.Values, param) ?? param.Default,
                    field => Edit(_ =>
                    {
                        Clear();
                        condition.Values[param.Name] = field;
                    }),
                    entry => Do(entry is null ? $"Stop Reading {param.Label}" : $"Read {param.Label} from Blackboard", _ =>
                    {
                        Clear();
                        if (entry is not null)
                            condition.Links[param.Name] = entry;
                    }), null);
            }
        }

        // ------------------------------------------------------------
        // Note and live values
        // ------------------------------------------------------------

        private void DrawNote(ChoreoNode node, ChoreoStepDesc? desc)
        {
            string fromCode = desc?.Note ?? string.Empty;
            bool changed = node.Note is not null && fromCode.Length > 0;
            if (changed)
            {
                Gui.CardBadge("Changed here", OverrideColor, $"In code: {fromCode}");
                Gui.CardAction(Icon.Undo, "Back to the note in code");
            }
            using (Section("##cg_note", "Note", Icon.Message))
            {
                if (changed && Gui.TakeCardAction())
                    Do("Revert Note", _ => node.Note = null);
                if (ChoreoFields.Lines($"note_{node.Id}", node.Note ?? fromCode, 48.0f, "Shows under the node", out string note))
                    Edit(_ => node.Note = note.Length == 0 && fromCode.Length == 0 ? null : note);
            }
        }

        private void DrawLiveValues(ChoreoNode node, ChoreoStepDesc? desc)
        {
            if (_play.Shown is null || _play.Node(node.Id) is not { } live)
            {
                if (node.Kind == ChoreoNodeKind.Step && desc is not null)
                    using (Section("##cg_preview", "Preview", Icon.View, PreviewColor))
                    {
                        Gui.PropertyLabel("In Preview", desc.Preview ? "Runs" : "Acted out");
                        Gui.Tooltip(desc.Preview ? "The Step is marked for Preview, so it really runs in edit mode" : "In edit mode only its time passes. The editor's Play runs it");
                    }
                return;
            }
            using (Section("##cg_live", "Live Values", Icon.Eye, _play.Shown.Preview ? PreviewColor : GameColor))
            {
                string state = _play.StateOf(node.Id);
                Gui.PropertyLabel("State", state.Length > 0 ? state : "not running");
                if (live["actedOut"]?.GetValue<bool>() == true)
                    Gui.PropertyLabel("In Preview", "Acted out");
                foreach ((string name, string value) in _play.ValuesOf(node.Id))
                {
                    bool watched = User.Watch.Contains((node.Id, name));
                    float width = MathF.Max(Gui.AvailableSize.x, 90.0f);
                    using CanvasScope row = Gui.Canvas($"##live_{name}", new Vector2(width, 20.0f));
                    Result hit = Gui.HitArea("##watch", Rect.FromXYWH(0.0f, 0.0f, 20.0f, 20.0f));
                    Gui.Tooltip(watched ? "Stop watching" : "Keep it in the Watch tab");
                    row.Draw.Icon(Icon.Eye, new Vector2(9.0f, 10.0f), 12.0f, Style.Color(watched ? StyleColor.Accent : hit.Hovered() ? StyleColor.Text : StyleColor.TextDim));
                    float half = width * 0.42f;
                    row.Draw.Text(new Vector2(22.0f, 3.0f), Style.Color(StyleColor.TextDim), Fit(name, half - 26.0f));
                    row.Draw.Text(new Vector2(half, 3.0f), Style.Color(StyleColor.Text), Fit(value, width - half - 4.0f));
                    if (hit.Clicked())
                        ToggleWatch(node.Id, name);
                }
                if (node.Kind == ChoreoNodeKind.Step)
                {
                    Gui.PropertyLabel("Starts", (live["starts"]?.GetValue<int>() ?? 0).ToString());
                    Gui.PropertyLabel("Updates", (live["updates"]?.GetValue<int>() ?? 0).ToString());
                }
            }
        }

        // ------------------------------------------------------------
        // Choreo Driver
        // ------------------------------------------------------------

        // The Choreo Driver this graph is shown on: the shown play's actor, else a selected or the first one in the scene.
        private void DrawDriverTab()
        {
            ActorID actor = _play.Shown is { } shown ? shown.Actor : PreviewActor();
            if (actor.Value == 0 || ChoreoDrivers.On(actor, Guid) is not { } driver)
            {
                if (UIGraphs.DocumentGuid(Guid) is { } document)
                {
                    ChoreoFields.Wrapped("##cg_ui_graph", $"Plays while the UI Document {AssetBrowser.NameOf(document)} is open. It needs no Choreo Driver.", Style.Color(StyleColor.TextDim));
                    return;
                }
                ChoreoFields.Wrapped("##cg_no_driver", "No actor in the open scenes plays this graph. Add a Choreo Driver to an actor and set its Graph.", Style.Color(StyleColor.TextDim));
                return;
            }
            using (Section("##cg_driver", ActorTree.GetName(actor), Icon.Actor, Style.Color(StyleColor.IconObject)))
            {
                foreach (SerializedProperty property in new SerializedObject(driver).Properties)
                    EditorGUI.PropertyField(property);
                if (ChoreoFields.Buttons("##cg_driver_show", (Icon.Actor, "Select Actor", "Select it in the Hierarchy", true)) == 0)
                    Selection.Set(actor);
            }
        }
    }

    // Choreo Driver components of the project's scripts.
    internal static class ChoreoDrivers
    {
        private const string TypeName = "xg.ChoreoDriver";
        private static readonly List<object> _components = new();

        // The actor's Choreo Driver with this graph.
        public static object? On(ActorID actor, string graph)
        {
            _components.Clear();
            ActorTree.GetComponents(actor, _components);
            object? found = _components.FirstOrDefault(c => c.GetType().FullName == TypeName && GraphOf(c).Equals(graph, StringComparison.OrdinalIgnoreCase));
            _components.Clear();
            return found;
        }

        // The GUID of its graph; empty for none.
        public static string GraphOf(object driver) => driver.GetType().GetField("Graph")?.GetValue(driver) is { } reference ? GuidText(reference) : string.Empty;

        private static string GuidText(object reference)
        {
            object? guid = reference.GetType().GetField("Guid")?.GetValue(reference) ?? reference.GetType().GetProperty("Guid")?.GetValue(reference);
            string text = guid?.ToString()?.Replace("-", string.Empty) ?? string.Empty;
            return text.All(c => c == '0') ? string.Empty : text;
        }
    }
}
