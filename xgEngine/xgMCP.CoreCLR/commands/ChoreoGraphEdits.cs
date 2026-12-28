// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;
using xg.math;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // Choreo Graphs as asset_edit and asset_find take and show them. The changes themselves are ChoreoEdit's, the same ones
    // the Choreo Graph Editor makes. Pages, slots and Blackboard entries go by name or id, nodes by id or title.
    internal static class ChoreoGraphEdits
    {
        private const int MaxNodes = 300;
        private const int MaxBranches = 32;

        private static readonly string[] _nodeKeys =
        [
            "title", "position", "note", "bookmark", "step", "asset", "slot", "slots", "values", "reads", "play", "ifRunning", "putResultIn", "signals", "livesWith",
            "branches", "chooseBy", "dontRepeatLast", "count", "signal", "putContextIn", "subpage", "entry", "value",
        ];
        private static readonly string[] _placeKeys = ["title", "position", "note", "bookmark"];
        private static readonly string[] _conditionKeys = ["condition", "slot", "slots", "values", "reads", "invert"];

        public static readonly Dictionary<string, string[]> Operations = new(StringComparer.Ordinal)
        {
            ["graph"] = ["path", "signals", "whilePlaying", "time", "keepPlaying"],
            ["graph_page"] = ["path", "page", "name", "remove"],
            ["graph_slot"] = ["path", "slot", "name", "type", "description", "many", "required", "filledBy", "remove"],
            ["graph_entry"] = ["path", "entry", "name", "type", "value", "tooltip", "remove"],
            ["node_add"] = ["path", "page", "kind", "id", .. _nodeKeys],
            ["node_set"] = ["path", "node", .. _nodeKeys],
            ["node_remove"] = ["path", "node"],
            ["graph_link"] = ["path", "from", "to", "branch", "signal", "remove"],
            ["graph_arrange"] = ["path", "page", "style"],
        };

        public const string Help =
            "graph {path, signals?: enum whose values the graph uses as signals or null, whilePlaying?: ignore|restart|playAgain, time?: game|unscaled (unscaled goes on while the game is paused), keepPlaying?: plays until stopped, so graphSignal nodes can start flows at any time} settings of a Choreo Graph (.xcg). type_find with source choreo lists the Steps, conditions and signal enums.\n" +
            "graph_page {path, page, name?, remove?} adds, renames or removes a page. Subpages come with a terminus node.\n" +
            "graph_slot {path, slot, name?, type?: component or null for any actor, description?, many?, required?, filledBy?: choreoDriver|step|code, remove?} adds or changes a slot, an actor the graph acts on. The slot Self is always there.\n" +
            "graph_entry {path, entry, name?, type?: Number|Whole Number|Yes/No|Text|Color|Vector2|Vector3|Vector4|Asset|Prefab or an enum, value?, tooltip?, remove?} adds or changes a Blackboard entry.\n" +
            "node_add {path, kind, page? (default the first), id?: your own short id for later operations, title?, position?: [x,y], note?, bookmark?, ...} by kind: " +
            "step {step or asset (.xct), slot?, values?: {field: value, or null for the default}, reads?: {field: Blackboard entry or null}, slots?: {field: slot}, play?: sequential|concurrent, ifRunning?: ignore|restart|playAgain, putResultIn?: slot, signals?: {signal to show as a pin: slot that gets its context, or null}}; " +
            "graphSignal {signal, putContextIn?: slot} starts a flow; terminus {subpage: name of the new subpage}; setValue {entry, value}; " +
            "sequence, selector, parallel {branches?: how many}; pick {branches?: how many, or [{weight?, condition?, slot?, slots?, values?, reads?, invert?}], chooseBy?: random|weight|condition, dontRepeatLast?}; repeat {count?: rounds, 0 until stopped}; join.\n" +
            "Every node that takes time also takes livesWith?: node of the same page or null; it ends when that node ends or is stopped, and without a wire into it starts with it too.\n" +
            "In the graph of a UI Document (ui_document graph), the slot Self is the document, Steps of the category UI name elements by id or name, and the signals Closing and Back come from the document.\n" +
            "node_set {path, node: id or title, ...as node_add} changes only what is given.\n" +
            "node_remove {path, node} with its wires; a terminus also removes its subpage.\n" +
            "graph_link {path, from, to, branch?: number from 1, signal?: a signal pin, remove?} wires two nodes of a page. Without branch or signal it leaves when the node is done.\n" +
            "graph_arrange {path, page? (default all), style?: cueLine|leftToRight|compact|straighten} lays the nodes out.";

        public static ChoreoScope ScopeOf(ChoreoGraphDriver driver) => new(driver.Graph, ChoreoScripts.Catalog, driver.StepAsset, ChoreoGraphDriver.StepName)
        {
            Element = id => UIGraphs.DocumentOf(driver.Guid) is { } document ? UIGraphs.Find(document, id)?.Title : id,
        };

        public static void Fill(ChoreoGraphDriver driver, ChoreoGraphData content)
        {
            driver.Asset.Data = content.Clone();
            driver.Changed();
        }

        // What can't work in the graph, one line for each problem. The graph still plays.
        public static List<string> Issues(ChoreoGraphDriver driver)
        {
            ChoreoScope scope = ScopeOf(driver);
            return driver.Graph.Nodes.SelectMany(n => scope.IssuesOf(n).Select(issue => $"{scope.TitleOf(n)} ({n.Id}): {issue}")).ToList();
        }

        public static string Apply(string op, ChoreoGraphDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
        {
            Editing edit = new(driver, operation, reference);
            string text = op switch
            {
                "graph" => edit.Settings(),
                "graph_page" => edit.Page(),
                "graph_slot" => edit.Slot(),
                "graph_entry" => edit.Entry(),
                "node_add" => edit.Add(),
                "node_set" => edit.Set(),
                "node_remove" => edit.Remove(),
                "graph_link" => edit.Link(),
                "graph_arrange" => edit.Arrange(),
                _ => throw new MCPException($"there is no operation {op}."),
            };
            driver.Changed();
            return $"{driver.Path}: {text}";
        }

        // ------------------------------------------------------------
        // Editing
        // ------------------------------------------------------------
        private sealed class Editing
        {
            private readonly ChoreoGraphData _graph;
            private readonly string _guid;
            private readonly ChoreoScope _scope;
            private readonly JsonObject _operation;
            private readonly Func<JsonNode?, string, (string Path, string Guid)> _reference;

            public Editing(ChoreoGraphDriver driver, JsonObject operation, Func<JsonNode?, string, (string Path, string Guid)> reference)
            {
                _graph = driver.Graph;
                _guid = driver.Guid;
                _scope = ScopeOf(driver);
                _operation = operation;
                _reference = reference;
            }

            public string Settings()
            {
                List<string> changes = new();
                if (_operation.ContainsKey("signals"))
                {
                    ChoreoSignalsDesc? signals = SceneEditCommands.IsEmpty(_operation["signals"]) ? null : SignalEnum(SceneEditCommands.Required(_operation, "signals"));
                    string key = signals?.Key ?? string.Empty;
                    if (_scope.LostSignals(key) is { Count: > 0 } lost)
                        throw new MCPException($"nodes use signals that {signals?.Name ?? "a graph without signals"} doesn't have: {string.Join(", ", lost.Select(l => $"{l.Signal} on {l.Node.Id}").Take(20))}. Change them first.");
                    _graph.Signals = key;
                    changes.Add("signals = " + (signals?.Name ?? "none"));
                }
                if (_operation["whilePlaying"] is not null)
                {
                    _graph.WhilePlaying = Choice<ChoreoReentry>("whilePlaying");
                    changes.Add("while playing = " + NameOf(_graph.WhilePlaying));
                }
                if (_operation["time"] is not null)
                {
                    _graph.Time = Choice<ChoreoTime>("time");
                    changes.Add("time = " + NameOf(_graph.Time));
                }
                if (_operation["keepPlaying"] is JsonNode keep)
                {
                    _graph.KeepPlaying = Flag(keep, "keepPlaying");
                    changes.Add(_graph.KeepPlaying ? "keeps playing" : "ends when its flows do");
                }
                return Changes("graph", changes);
            }

            public string Page()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, "page"), "page");
                ChoreoPage? page = Find(_graph.Pages, wanted, p => p.Id, p => p.Name);
                if (Removing())
                {
                    page ??= FindPage(wanted);
                    if (ChoreoEdit.RemovePageProblem(_graph, page.Id) is string stays)
                        throw new MCPException(stays + ".");
                    int nodes = ChoreoEdit.Below(_graph, page.Id).Sum(p => _graph.Nodes.Count(n => n.Page == p.Id));
                    ChoreoEdit.RemovePage(_graph, page.Id);
                    return $"remove the page {Quote(page.Name)} with {nodes} node(s)";
                }
                string? name = _operation["name"] is null ? null : SceneEditCommands.Name(_operation);
                if (page is null)
                {
                    name ??= wanted;
                    CheckPageName(name, string.Empty);
                    _graph.Pages.Add(new ChoreoPage { Name = name });
                    return $"add the page {Quote(name)}";
                }
                if (name is null)
                    throw new MCPException($"the page {page.Name} is already there.");
                CheckPageName(name, page.Id);
                string before = page.Name;
                page.Name = name;
                return $"rename the page {Quote(before)} to {Quote(name)}";
            }

            public string Slot()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, "slot"), "slot");
                ChoreoSlot? slot = Find(_graph.Slots, wanted, s => s.Id, s => s.Name);
                if (Removing())
                {
                    slot ??= FindSlot(wanted);
                    if (slot.IsSelf)
                        throw new MCPException("the slot Self can't be removed.");
                    int users = _scope.SlotUsers(slot.Id).Count;
                    ChoreoEdit.RemoveSlot(_graph, slot.Id);
                    return $"remove the slot {Quote(slot.Name)}{(users > 0 ? $"; {users} node(s) go to Self" : string.Empty)}";
                }
                bool added = slot is null;
                List<string> changes = new();
                ComponentType? type = SceneEditCommands.IsEmpty(_operation["type"]) ? null : SceneEditCommands.TypeOf(new JsonObject { ["component"] = _operation["type"]!.DeepClone() });
                string name = _operation["name"] is null ? slot?.Name ?? wanted : SceneEditCommands.Name(_operation);
                RequireFree(name, _graph.Slots.Where(s => s != slot).Select(s => s.Name), "slot");
                if (slot is null)
                {
                    slot = new ChoreoSlot { Name = name };
                    _graph.Slots.Add(slot);
                }
                else if (slot.Name != name)
                {
                    changes.Add("name = " + Quote(name));
                }
                string title = $"{(added ? "add the slot" : "slot")} {Quote(slot.Name)}";
                slot.Name = name;
                if (_operation.ContainsKey("type"))
                {
                    slot.Type = type?.Key ?? string.Empty;
                    changes.Add("type = " + (type?.Name ?? "any actor"));
                }
                if (_operation["description"] is not null)
                {
                    slot.Description = Text("description");
                    changes.Add("description");
                }
                if (_operation["many"] is JsonNode many)
                {
                    slot.Many = Flag(many, "many");
                    changes.Add(slot.Many ? "many actors" : "one actor");
                }
                if (_operation["required"] is JsonNode required)
                {
                    slot.Required = Flag(required, "required");
                    changes.Add(slot.Required ? "required" : "optional");
                }
                if (_operation["filledBy"] is not null)
                {
                    slot.FilledBy = Choice<ChoreoSlotSource>("filledBy");
                    changes.Add("filled by " + NameOf(slot.FilledBy));
                }
                return Changes(title, changes, added);
            }

            public string Entry()
            {
                string wanted = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, "entry"), "entry");
                ChoreoEntry? entry = Find(_graph.Blackboard, wanted, e => e.Id, e => e.Name);
                if (Removing())
                {
                    entry ??= FindEntry(wanted);
                    int users = _scope.EntryUsers(entry.Id).Count;
                    ChoreoEdit.RemoveEntry(_graph, entry.Id);
                    return $"remove the Blackboard entry {Quote(entry.Name)}{(users > 0 ? $", which {users} node(s) use" : string.Empty)}";
                }
                bool added = entry is null;
                List<string> changes = new();
                string name = _operation["name"] is null ? entry?.Name ?? wanted : SceneEditCommands.Name(_operation);
                RequireFree(name, _graph.Blackboard.Where(e => e != entry).Select(e => e.Name), "Blackboard entry");
                string type = _operation["type"] is null ? entry?.Type ?? ChoreoValues.Number : ValueType(SceneEditCommands.Required(_operation, "type"));
                if (entry is null)
                {
                    entry = new ChoreoEntry { Name = name, Type = type, Value = ToSaved(null, LiveType(type), "value") };
                    _graph.Blackboard.Add(entry);
                    changes.Add("type = " + ChoreoCatalog.ShortName(type));
                }
                string title = $"{(added ? "add the Blackboard entry" : "Blackboard entry")} {Quote(entry.Name)}";
                if (entry.Name != name)
                {
                    entry.Name = name;
                    changes.Add("name = " + Quote(name));
                }
                if (entry.Type != type)
                {
                    if (_scope.EntryReaders(entry.Id) is { Count: > 0 } readers)
                        throw new MCPException($"{string.Join(", ", readers.Select(Named))} read {entry.Name} as {ChoreoCatalog.ShortName(entry.Type)}. Change their reads first.");
                    ChoreoEdit.SetEntryType(_graph, entry, type);
                    changes.Add("type = " + ChoreoCatalog.ShortName(type));
                }
                if (_operation.ContainsKey("value"))
                {
                    entry.Value = ToSaved(_operation["value"], LiveType(entry.Type), "value");
                    changes.Add("value = " + Show(entry.Value));
                }
                if (_operation["tooltip"] is not null)
                {
                    entry.Tooltip = Text("tooltip");
                    changes.Add("tooltip");
                }
                return Changes(title, changes, added);
            }

            public string Add()
            {
                ChoreoNodeKind kind = Choice<ChoreoNodeKind>("kind");
                if (kind is ChoreoNodeKind.Start or ChoreoNodeKind.Entry)
                    throw new MCPException($"{NameOf(kind)} is made with its page.");
                ChoreoPage page = _operation["page"] is null ? _graph.Pages.FirstOrDefault() ?? throw new MCPException("the graph has no page.") : FindPage(SceneEditCommands.Required(_operation, "page"));
                string id = _operation["id"] is null ? ChoreoGraphData.NewId() : NewId(SceneEditCommands.Required(_operation, "id"));
                if (kind == ChoreoNodeKind.GraphSignal && page.IsSubpage)
                    throw new MCPException("a Graph Signal can't be on a subpage, which has a single Entry.");
                string? missing = kind switch
                {
                    ChoreoNodeKind.Step when _operation["step"] is null && _operation["asset"] is null => "step or asset",
                    ChoreoNodeKind.GraphSignal when _operation["signal"] is null => "signal",
                    ChoreoNodeKind.Terminus when _operation["subpage"] is null => "subpage",
                    ChoreoNodeKind.SetValue when _operation["entry"] is null => "entry",
                    _ => null,
                };
                if (missing is not null)
                    throw new MCPException($"a {NameOf(kind)} needs {missing}.");
                Vector2 place = _operation["position"] is null ? Below(page.Id) : default;
                ChoreoNode node = ChoreoEdit.Create(_graph, page.Id, kind, place.x, place.y);
                node.Id = id;
                if (kind == ChoreoNodeKind.Terminus)
                {
                    string name = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, "subpage"), "subpage");
                    CheckPageName(name, string.Empty);
                    node.Subpage = ChoreoEdit.AddSubpage(_graph, page.Id, name).Id;
                }
                List<string> changes = SetKeys(node, true);
                return Changes($"add {Named(node)} to the page {Quote(page.Name)}", changes, true);
            }

            public string Set()
            {
                ChoreoNode node = FindNode("node");
                string title = Named(node);
                return Changes(title, SetKeys(node, false));
            }

            public string Remove()
            {
                ChoreoNode node = FindNode("node");
                if (ChoreoEdit.IsFixed(node))
                    throw new MCPException($"{ChoreoScope.KindName(node.Kind)} can't be removed.");
                string title = Named(node);
                int wires = _graph.Wires.Count(w => w.From == node.Id || w.To == node.Id);
                string subpage = string.Empty;
                if (node.Kind == ChoreoNodeKind.Terminus && _graph.FindPage(node.Subpage) is { } page)
                {
                    int nodes = ChoreoEdit.Below(_graph, page.Id).Sum(p => _graph.Nodes.Count(n => n.Page == p.Id && !ChoreoEdit.IsFixed(n)));
                    subpage = $", its subpage and the {nodes} node(s) on it";
                    ChoreoEdit.RemovePage(_graph, page.Id);
                }
                ChoreoEdit.RemoveNodes(_graph, [node.Id]);
                return $"remove {title} with {wires} wire(s){subpage}";
            }

            public string Link()
            {
                ChoreoNode from = FindNode("from"), to = FindNode("to");
                string pin = ChoreoWire.NextPin, shown = string.Empty;
                if (_operation["branch"] is not null && _operation["signal"] is not null)
                    throw new MCPException("branch and signal can't both be given.");
                if (_operation["branch"] is JsonNode branch)
                {
                    if (from.Branches.Count == 0)
                        throw new MCPException($"{Named(from)} has no branches.");
                    int index = SceneEditCommands.Whole(branch, "branch", 1, from.Branches.Count);
                    pin = ChoreoWire.BranchPin(index - 1);
                    shown = $" from branch {index}";
                }
                else if (_operation["signal"] is not null)
                {
                    string signal = SceneEditCommands.Required(_operation, "signal");
                    if (!from.Signals.Exists(s => s.Name == signal))
                        throw new MCPException($"{Named(from)} shows no signal {SceneEditCommands.Plain(signal, "signal")}. Add it with node_set signals first.");
                    pin = ChoreoWire.SignalPin(signal);
                    shown = $" from its signal {signal}";
                }
                string text = $"{Named(from)}{shown} to {Named(to)}";
                if (Removing())
                {
                    if (_graph.Wires.RemoveAll(w => w.From == from.Id && w.Pin == pin && w.To == to.Id) == 0)
                        throw new MCPException($"there is no wire {text}.");
                    return "unlink " + text;
                }
                if (ChoreoEdit.CanLink(_graph, from.Id, pin, to.Id) is string problem)
                    throw new MCPException(problem + ".");
                ChoreoEdit.Link(_graph, from.Id, pin, to.Id);
                return "link " + text;
            }

            public string Arrange()
            {
                ChoreoArrangeStyle style = _operation["style"] is null ? ChoreoArrangeStyle.CueLine : Choice<ChoreoArrangeStyle>("style");
                List<ChoreoPage> pages = _operation["page"] is null ? _graph.Pages.ToList() : [FindPage(SceneEditCommands.Required(_operation, "page"))];
                foreach (ChoreoPage page in pages)
                    ChoreoArrange.Run(_graph, page.Id, Array.Empty<string>(), style, SizeOf);
                return $"arrange {string.Join(", ", pages.Select(p => Quote(p.Name)))} as {NameOf(style)}";
            }

            // ------------------------------------------------------------
            // Nodes
            // ------------------------------------------------------------
            private List<string> SetKeys(ChoreoNode node, bool added)
            {
                string[] allowed = KeysOf(node.Kind);
                foreach (string key in _nodeKeys)
                    if (_operation.ContainsKey(key) && !allowed.Contains(key))
                        throw new MCPException($"a {NameOf(node.Kind)} has no {key}. It takes {(allowed.Length > 0 ? string.Join(", ", allowed) : "nothing")}.");
                List<string> changes = new();
                if (_operation["title"] is not null)
                {
                    node.Title = Text("title");
                    changes.Add("title = " + Quote(node.Title));
                }
                if (_operation["position"] is JsonNode position)
                {
                    if (position is not JsonArray { Count: 2 } place)
                        throw SceneEditCommands.Wrong("position", "[x,y]");
                    node.X = ChoreoEdit.Snap((float)SceneEditCommands.Finite(place[0], "position"));
                    node.Y = ChoreoEdit.Snap((float)SceneEditCommands.Finite(place[1], "position"));
                    changes.Add($"position {node.X:0}, {node.Y:0}");
                }
                if (_operation.ContainsKey("note"))
                {
                    node.Note = _operation["note"] is null ? null : Text("note");
                    changes.Add(node.Note is null ? "note = its Step's" : "note = " + Quote(node.Note));
                }
                if (_operation["bookmark"] is JsonNode bookmark)
                {
                    node.Bookmark = Flag(bookmark, "bookmark");
                    changes.Add(node.Bookmark ? "bookmark" : "no bookmark");
                }
                if (_operation.ContainsKey("livesWith"))
                {
                    ChoreoNode? owner = SceneEditCommands.IsEmpty(_operation["livesWith"]) ? null : FindNode("livesWith");
                    if (owner is not null && owner.Id != node.LivesWith && ChoreoEdit.CanLiveWith(_graph, node, owner) is string wrong)
                        throw new MCPException(wrong + ".");
                    node.LivesWith = owner?.Id ?? string.Empty;
                    changes.Add(owner is null ? "lives with nothing" : "lives with " + Named(owner));
                }
                switch (node.Kind)
                {
                    case ChoreoNodeKind.Step:
                        SetStep(node, added, changes);
                        break;
                    case ChoreoNodeKind.GraphSignal:
                        if (_operation["signal"] is not null)
                        {
                            node.Signal = Signal(SceneEditCommands.Required(_operation, "signal"));
                            changes.Add("signal = " + node.Signal);
                        }
                        if (_operation.ContainsKey("putContextIn"))
                        {
                            node.PutContextIn = OptionalSlot(_operation["putContextIn"], "putContextIn");
                            changes.Add("put context in " + SlotName(node.PutContextIn));
                        }
                        break;
                    case ChoreoNodeKind.Terminus when !added && _operation["subpage"] is not null:
                        ChoreoPage subpage = _graph.FindPage(node.Subpage) ?? throw new MCPException("its subpage no longer exists.");
                        string name = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, "subpage"), "subpage");
                        CheckPageName(name, subpage.Id);
                        subpage.Name = name;
                        changes.Add("subpage = " + Quote(name));
                        break;
                    case ChoreoNodeKind.SetValue:
                        SetValue(node, changes);
                        break;
                    case ChoreoNodeKind.Repeat when _operation["count"] is JsonNode count:
                        node.Count = SceneEditCommands.Whole(count, "count", 0, int.MaxValue);
                        changes.Add(node.Count == 0 ? "rounds until stopped" : $"{node.Count} round(s)");
                        break;
                }
                if (_operation["chooseBy"] is not null)
                {
                    node.ChooseBy = Choice<ChoreoPickBy>("chooseBy");
                    changes.Add("choose by " + NameOf(node.ChooseBy));
                }
                if (_operation["dontRepeatLast"] is JsonNode again)
                {
                    node.DontRepeatLast = Flag(again, "dontRepeatLast");
                    changes.Add(node.DontRepeatLast ? "don't repeat the last" : "may repeat the last");
                }
                if (_operation["branches"] is JsonNode branches)
                    changes.Add(Branches(node, branches));
                return changes;
            }

            private static string[] KeysOf(ChoreoNodeKind kind) => kind switch
            {
                ChoreoNodeKind.Start or ChoreoNodeKind.Entry => ["position"],
                ChoreoNodeKind.Step => [.. _placeKeys, "step", "asset", "slot", "slots", "values", "reads", "play", "ifRunning", "putResultIn", "signals", "livesWith"],
                ChoreoNodeKind.GraphSignal => [.. _placeKeys, "signal", "putContextIn"],
                ChoreoNodeKind.Terminus => ["position", "note", "bookmark", "subpage", "livesWith"],
                ChoreoNodeKind.SetValue => [.. _placeKeys, "entry", "value"],
                ChoreoNodeKind.Pick => [.. _placeKeys, "branches", "chooseBy", "dontRepeatLast", "livesWith"],
                ChoreoNodeKind.Repeat => [.. _placeKeys, "count", "livesWith"],
                ChoreoNodeKind.Join => _placeKeys,
                _ => [.. _placeKeys, "branches", "livesWith"],
            };

            private void SetStep(ChoreoNode node, bool added, List<string> changes)
            {
                if (_operation["step"] is not null && _operation["asset"] is not null)
                    throw new MCPException("step and asset can't both be given.");
                if (_operation["step"] is not null)
                {
                    ChoreoStepDesc step = Lookup(_scope.Catalog.Steps, SceneEditCommands.Required(_operation, "step"), "Step");
                    if (!added && step.Key != _scope.KeyOf(node))
                        ClearStep(node);
                    node.Step = step.Key;
                    node.Asset = string.Empty;
                    changes.Add("step = " + step.Title);
                }
                if (_operation["asset"] is not null)
                {
                    (string path, string guid) = _reference(_operation["asset"], "asset");
                    if (guid.Length == 0 || !ChoreoStepAsset.IsStep(path))
                        throw new MCPException($"{path} isn't a Step asset.");
                    if (!added && _scope.Asset(guid)?.Step != _scope.KeyOf(node))
                        ClearStep(node);
                    node.Asset = guid;
                    node.Step = string.Empty;
                    changes.Add("Step asset = " + path);
                }
                ChoreoStepDesc? desc = _scope.DescOf(node);
                if (_operation["slot"] is not null)
                {
                    if (desc is { UsesSlot: false })
                        throw new MCPException($"{desc.Title} acts on no slot.");
                    node.Slot = FindSlot(SceneEditCommands.Required(_operation, "slot")).Id;
                    changes.Add("slot = " + SlotName(node.Slot));
                }
                else if (desc is { UsesSlot: true } && (added || _operation["step"] is not null || _operation["asset"] is not null) && !_scope.Fits(_graph.FindSlot(node.Slot), desc.SlotType))
                {
                    node.Slot = _scope.SlotFor(desc.SlotType);
                    changes.Add("slot = " + SlotName(node.Slot));
                }
                if (_operation["values"] is not null || _operation["reads"] is not null || _operation["slots"] is not null)
                {
                    if (desc is null)
                        throw new MCPException($"the Step of {Named(node)} no longer exists, so its fields aren't known.");
                    Fields(_operation, desc, false, node.Values, node.Links, node.SlotLinks, changes);
                }
                if (_operation["play"] is not null)
                {
                    node.Play = Choice<StepPlayMode>("play");
                    changes.Add("play " + NameOf(node.Play));
                }
                if (_operation["ifRunning"] is not null)
                {
                    node.IfRunning = Choice<ChoreoReentry>("ifRunning");
                    changes.Add("if running " + NameOf(node.IfRunning));
                }
                if (_operation.ContainsKey("putResultIn"))
                {
                    node.PutResultIn = OptionalSlot(_operation["putResultIn"], "putResultIn");
                    if (node.PutResultIn.Length > 0 && desc is { GivesActor: false })
                        throw new MCPException($"{desc.Title} gives no actor back.");
                    changes.Add("put result in " + SlotName(node.PutResultIn));
                }
                if (_operation["signals"] is JsonNode signals)
                {
                    JsonObject pins = signals as JsonObject ?? throw SceneEditCommands.Wrong("signals", "an object {signal: slot or null}");
                    if (pins.Count > 0 && desc is { SendsSignals: false })
                        throw new MCPException($"{desc.Title} sends no signals.");
                    Dictionary<string, string> wanted = pins.ToDictionary(p => Signal(p.Key), p => OptionalSlot(p.Value, "signals"));
                    foreach (string gone in node.Signals.Select(s => s.Name).Where(s => !wanted.ContainsKey(s)).ToArray())
                        ChoreoEdit.SetSignal(_graph, node, gone, false);
                    foreach ((string signal, string slot) in wanted)
                    {
                        ChoreoEdit.SetSignal(_graph, node, signal, true);
                        node.Signals.Find(s => s.Name == signal)!.PutContextIn = slot;
                    }
                    changes.Add("signals = " + (wanted.Count > 0 ? string.Join(", ", wanted.Keys) : "none"));
                }
            }

            private static void ClearStep(ChoreoNode node)
            {
                node.Values.Clear();
                node.Links.Clear();
                node.SlotLinks.Clear();
                node.PutResultIn = string.Empty;
            }

            private void SetValue(ChoreoNode node, List<string> changes)
            {
                if (_operation["entry"] is not null)
                {
                    ChoreoEntry next = FindEntry(SceneEditCommands.Required(_operation, "entry"));
                    node.Value = _graph.FindEntry(node.Entry) is { } before ? ChoreoValues.Convert(node.Value, before.Type, next.Type) : next.Value?.DeepClone();
                    node.Entry = next.Id;
                    changes.Add("entry = " + Quote(next.Name));
                }
                if (!_operation.ContainsKey("value"))
                    return;
                ChoreoEntry entry = _graph.FindEntry(node.Entry) ?? throw new MCPException("its Blackboard entry no longer exists. Set entry.");
                node.Value = ToSaved(_operation["value"], LiveType(entry.Type), "value");
                changes.Add("value = " + Show(node.Value));
            }

            private string Branches(ChoreoNode node, JsonNode branches)
            {
                JsonArray? list = branches as JsonArray;
                if (list is not null && node.Kind != ChoreoNodeKind.Pick)
                    throw SceneEditCommands.Wrong("branches", "how many. Only a pick has weights and conditions");
                int count = list?.Count ?? SceneEditCommands.Whole(branches, "branches", 1, MaxBranches);
                if (count is < 1 or > MaxBranches)
                    throw SceneEditCommands.Wrong("branches", $"1 to {MaxBranches} branches");
                while (node.Branches.Count > count)
                    ChoreoEdit.RemoveBranch(_graph, node, node.Branches.Count - 1);
                while (node.Branches.Count < count)
                    node.Branches.Add(new ChoreoBranch());
                List<string> shown = new();
                for (int i = 0; i < (list?.Count ?? 0); i++)
                    shown.Add(Branch(node.Branches[i], list![i] as JsonObject ?? throw SceneEditCommands.Wrong("branches", "a number or a list of objects"), i + 1));
                return $"{count} branch(es){(shown.Exists(s => s.Length > 0) ? ": " + string.Join("; ", shown.Select((s, i) => $"{i + 1} {(s.Length > 0 ? s : "always")}")) : string.Empty)}";
            }

            private string Branch(ChoreoBranch branch, JsonObject given, int number)
            {
                foreach ((string key, JsonNode? _) in given)
                    if (key != "weight" && !_conditionKeys.Contains(key))
                        throw new MCPException($"branch {number} has no {SceneEditCommands.Plain(key, "a key")}. It takes weight, {string.Join(", ", _conditionKeys)}.");
                List<string> changes = new();
                branch.Weight = 1.0f;
                branch.Condition = null;
                if (given["weight"] is JsonNode weight)
                {
                    branch.Weight = (float)SceneEditCommands.Finite(weight, "weight");
                    if (branch.Weight < 0.0f)
                        throw SceneEditCommands.Wrong("weight", "0 or more");
                    changes.Add($"weight {branch.Weight:0.###}");
                }
                if (SceneEditCommands.IsEmpty(given["condition"]))
                    return given.Any(g => g.Key is not ("weight" or "condition")) ? throw new MCPException($"branch {number} needs condition.") : string.Join(", ", changes);
                ChoreoStepDesc desc = Lookup(_scope.Catalog.Conditions, SceneEditCommands.Required(given, "condition"), "condition");
                ChoreoCondition condition = new() { Key = desc.Key, Slot = _scope.SlotFor(desc.SlotType) };
                if (given["slot"] is not null)
                    condition.Slot = FindSlot(SceneEditCommands.Required(given, "slot")).Id;
                if (given["invert"] is JsonNode invert)
                    condition.Invert = Flag(invert, "invert");
                changes.Add($"if {(condition.Invert ? "not " : string.Empty)}{desc.Title}{(desc.UsesSlot ? " on " + SlotName(condition.Slot) : string.Empty)}");
                Fields(given, desc, true, condition.Values, condition.Links, condition.SlotLinks, changes);
                branch.Condition = condition;
                return string.Join(", ", changes);
            }

            // values, reads and slots of a Step or condition.
            private void Fields(JsonObject given, ChoreoStepDesc desc, bool condition, JsonObject values, Dictionary<string, string> links, Dictionary<string, string> slotLinks, List<string> changes)
            {
                foreach ((string name, JsonNode? value) in Map(given, "values"))
                {
                    ChoreoParamDesc param = Param(desc, name, false);
                    Forget(param, values, links);
                    if (value is null)
                    {
                        changes.Add($"{param.Name} = default");
                        continue;
                    }
                    Type type = ChoreoScripts.Param(desc.Key, param.Name, condition)?.Type ?? throw new MCPException($"the type of {param.Name} isn't loaded.");
                    JsonNode? saved = ToSaved(value, type, param.Name);
                    values[param.Name] = new JsonObject { ["type"] = type.FullName, ["value"] = saved };
                    changes.Add($"{param.Name} = {Show(saved)}");
                }
                foreach ((string name, JsonNode? value) in Map(given, "reads"))
                {
                    ChoreoParamDesc param = Param(desc, name, false);
                    if (value is null)
                    {
                        Forget(param, null, links);
                        changes.Add($"{param.Name} reads nothing");
                        continue;
                    }
                    ChoreoEntry entry = FindEntry(JSONRPC.Text(value) ?? throw SceneEditCommands.Wrong(param.Name, "a Blackboard entry"));
                    if (entry.Type != param.ValueType)
                        throw new MCPException($"{param.Name} needs {ChoreoCatalog.ShortName(param.ValueType)}, but {entry.Name} is {ChoreoCatalog.ShortName(entry.Type)}.");
                    Forget(param, values, links);
                    links[param.Name] = entry.Id;
                    changes.Add($"{param.Name} reads {Quote(entry.Name)}");
                }
                foreach ((string name, JsonNode? value) in Map(given, "slots"))
                {
                    ChoreoParamDesc param = Param(desc, name, true);
                    foreach (string known in param.Former.Append(param.Name))
                        slotLinks.Remove(known);
                    slotLinks[param.Name] = FindSlot(JSONRPC.Text(value) ?? throw SceneEditCommands.Wrong(param.Name, "a slot")).Id;
                    changes.Add($"{param.Name} = {SlotName(slotLinks[param.Name])}");
                }
            }

            private static void Forget(ChoreoParamDesc param, JsonObject? values, Dictionary<string, string> links)
            {
                foreach (string known in param.Former.Append(param.Name))
                {
                    values?.Remove(known);
                    links.Remove(known);
                }
            }

            private static ChoreoParamDesc Param(ChoreoStepDesc desc, string name, bool slot)
            {
                List<ChoreoParamDesc> fields = desc.Params.Where(p => p.IsSlot == slot).ToList();
                return fields.Find(p => p.Name == name) ?? fields.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Label, name, StringComparison.OrdinalIgnoreCase))
                    ?? throw new MCPException($"{desc.Title} has no {(slot ? "slot field" : "field")} {SceneEditCommands.Plain(name, "a field")}. It has: {(fields.Count > 0 ? string.Join(", ", fields.Select(p => p.Name)) : "none")}.");
            }

            private Vector2 Below(string page)
            {
                List<ChoreoNode> nodes = _graph.Nodes.Where(n => n.Page == page).ToList();
                return nodes.Count == 0 ? default : new Vector2(nodes.Min(n => n.X), nodes.Max(n => n.Y + SizeOf(n).y) + 40.0f);
            }

            private Vector2 SizeOf(ChoreoNode node)
            {
                if (ChoreoEdit.IsFixed(node))
                    return new Vector2(NodeGraphLayout.PillWidth, NodeGraphLayout.PillHeight);
                int pins = node.Branches.Count + node.Signals.Count;
                float height = pins > 0 ? NodeGraphLayout.PinTop + 5.0f + pins * NodeGraphLayout.PinStep : NodeGraphLayout.NodeHeight;
                string note = node.Note ?? _scope.DescOf(node)?.Note ?? string.Empty;
                return new Vector2(NodeGraphLayout.NodeWidth, note.Length > 0 ? height + 18.0f + 2.0f * NodeGraphLayout.NoteLine : height);
            }

            // ------------------------------------------------------------
            // Names
            // ------------------------------------------------------------
            private string Named(ChoreoNode node) => $"{Quote(_scope.TitleOf(node))} ({node.Id})";

            private string SlotName(string id) => id.Length == 0 ? "none" : _graph.FindSlot(id)?.Name ?? "a missing slot";

            private ChoreoNode FindNode(string key)
            {
                string text = SceneEditCommands.Plain(SceneEditCommands.Required(_operation, key), key);
                if (_graph.FindNode(text) is { } byId)
                    return byId;
                List<ChoreoNode> named = _graph.Nodes.Where(n => string.Equals(_scope.TitleOf(n), text, StringComparison.OrdinalIgnoreCase)).ToList();
                return named.Count switch
                {
                    1 => named[0],
                    0 => throw new MCPException($"there is no node {text}. asset_find lists them."),
                    _ => throw new MCPException($"{named.Count} nodes are named {text}: {string.Join(", ", named.Select(n => n.Id))}. Use the id."),
                };
            }

            private ChoreoPage FindPage(string name) => Find(_graph.Pages, name, p => p.Id, p => p.Name) ?? throw Missing("page", name, _graph.Pages.Select(p => p.Name));
            private ChoreoSlot FindSlot(string name) => Find(_graph.Slots, name, s => s.Id, s => s.Name) ?? throw Missing("slot", name, _graph.Slots.Select(s => s.Name));
            private ChoreoEntry FindEntry(string name) => Find(_graph.Blackboard, name, e => e.Id, e => e.Name) ?? throw Missing("Blackboard entry", name, _graph.Blackboard.Select(e => e.Name));

            private string OptionalSlot(JsonNode? node, string key)
            {
                if (SceneEditCommands.IsEmpty(node))
                    return string.Empty;
                ChoreoSlot slot = FindSlot(JSONRPC.Text(node) ?? throw SceneEditCommands.Wrong(key, "a slot or null"));
                return slot.IsSelf ? throw new MCPException($"{key} can't be Self.") : slot.Id;
            }

            private string Signal(string name)
            {
                ChoreoSignalsDesc signals = _scope.Catalog.SignalEnum(_graph.Signals) ?? throw new MCPException("the graph has no signals. Set them with the graph operation first.");
                return signals.Values.Select(v => v.Name).FirstOrDefault(v => string.Equals(v, name, StringComparison.OrdinalIgnoreCase)) ?? signals.Current(name) ?? throw Missing("signal", name, signals.Values.Select(v => v.Name));
            }

            private ChoreoSignalsDesc SignalEnum(string name)
            {
                List<ChoreoSignalsDesc> all = _scope.Catalog.Signals;
                List<ChoreoSignalsDesc> found = all.Where(s => s.Key == name || s.Key.Split(',')[0] == name).ToList();
                if (found.Count == 0)
                    found = all.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
                return found.Count == 1 ? found[0] : throw (found.Count == 0 ? Missing("signal enum", name, all.Select(s => s.Name)) : new MCPException($"several signal enums are named {name}: {string.Join("; ", found.Select(s => s.Key))}."));
            }

            private string NewId(string id) =>
                id.Length > 32 || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? throw SceneEditCommands.Wrong("id", "up to 32 letters, digits, - or _")
                : _graph.FindNode(id) is not null ? throw new MCPException($"there is already a node {id}.") : id;

            private void CheckPageName(string name, string except)
            {
                if (ChoreoEdit.PageNameProblem(_graph, name, except) is string problem)
                    throw new MCPException(problem + ".");
            }

            private static void RequireFree(string name, IEnumerable<string> taken, string what)
            {
                if (taken.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new MCPException($"there is already a {what} named {name}.");
            }

            // ------------------------------------------------------------
            // Values
            // ------------------------------------------------------------
            private bool Removing() => _operation["remove"] is JsonNode remove && Flag(remove, "remove");

            private string Text(string key) => SceneEditCommands.Plain(JSONRPC.Text(_operation[key]) ?? throw SceneEditCommands.Wrong(key, "text"), key).Trim();

            private T Choice<T>(string key) where T : struct, Enum
            {
                string text = SceneEditCommands.Required(_operation, key);
                foreach (T value in Enum.GetValues<T>())
                    if (string.Equals(value.ToString(), text, StringComparison.OrdinalIgnoreCase))
                        return value;
                throw SceneEditCommands.Wrong(key, string.Join(", ", Enum.GetValues<T>().Select(NameOf)));
            }

            private static string ValueType(string name)
            {
                if (ChoreoValues.TypeNames.FirstOrDefault(t => string.Equals(t, name, StringComparison.OrdinalIgnoreCase)) is { } known)
                    return known;
                return ChoreoScripts.ValueType(name) is not null ? name
                    : throw new MCPException($"there is no value type {SceneEditCommands.Plain(name, "type")}. It can be {string.Join(", ", ChoreoValues.TypeNames)}, or an enum as \"Full.Name, Assembly\".");
            }

            private static Type LiveType(string name) => ChoreoScripts.ValueType(name) ?? throw new MCPException($"the type {name} no longer exists.");

            // A given value in the form graphs save it; null is the type's own default.
            private JsonNode? ToSaved(JsonNode? value, Type type, string path)
            {
                if (type.FullName == typeof(xg.ui.UIElementRef).FullName)
                {
                    string element = value is null ? string.Empty : JSONRPC.Text(value) ?? throw SceneEditCommands.Wrong(path, "an element's id or name");
                    if (element.Length == 0 || UIGraphs.DocumentOf(_guid) is not { } document)
                        return element;
                    return UIGraphs.Find(document, element)?.Id ?? throw Missing("element", element, document.Elements.Select(e => e.Title));
                }
                if (type.FullName == typeof(xg.ui.UIMoves).FullName)
                    return Moves(value, path);
                if (IsAsset(type))
                {
                    (string at, string guid) = _reference(value, path);
                    AssetKind? needed = type.Name switch { nameof(PrefabRef) => AssetKind.Prefab, nameof(ChoreoGraphRef) => AssetKind.ChoreoGraph,
                        nameof(xg.ui.UIDocumentRef) => AssetKind.UIDocument, nameof(xg.ui.UIThemeRef) => AssetKind.UITheme, _ => null };
                    if (guid.Length > 0 && needed is { } kind && AssetIndex.KindOf(Path.GetExtension(at).TrimStart('.')) != kind)
                        throw new MCPException($"{at} isn't {kind switch { AssetKind.Prefab => "a prefab", AssetKind.UIDocument => "a UI Document", AssetKind.UITheme => "a UI Theme", _ => "a Choreo Graph" }}.");
                    return ChoreoValues.Write(AssetReference.FromText(guid));
                }
                if (value is null)
                    return Saved(type == typeof(string) ? string.Empty : type.IsValueType ? Activator.CreateInstance(type) : null, type);
                if (type.IsEnum)
                {
                    string[] names = Enum.GetNames(type);
                    string text = JSONRPC.Text(value) ?? throw SceneEditCommands.Wrong(path, string.Join(", ", names));
                    return names.FirstOrDefault(n => string.Equals(n, text, StringComparison.OrdinalIgnoreCase)) ?? throw SceneEditCommands.Wrong(path, string.Join(", ", names));
                }
                switch (Type.GetTypeCode(type))
                {
                    case TypeCode.Boolean:
                        return Flag(value, path);
                    case TypeCode.String:
                        return JSONRPC.Text(value) ?? throw SceneEditCommands.Wrong(path, "text");
                    case TypeCode.Single:
                        return JSONNumber.Write((float)SceneEditCommands.Finite(value, path));
                    case TypeCode.Double:
                        return JSONNumber.Write(SceneEditCommands.Finite(value, path));
                    case TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64:
                        try
                        {
                            return Saved(Convert.ChangeType(value.GetValue<decimal>(), type), type) is { } whole && value.GetValue<decimal>() % 1 == 0 ? whole : throw SceneEditCommands.Wrong(path, "a whole number");
                        }
                        catch (Exception e) when (e is FormatException or OverflowException or InvalidOperationException)
                        {
                            throw SceneEditCommands.Wrong(path, $"a whole number that fits {type.Name}");
                        }
                }
                if (!type.IsValueType || Saved(Activator.CreateInstance(type), type) is not JsonObject { Count: > 0 } shape)
                    throw new MCPException($"{path} ({type.Name}) can't be set here.");
                string[] members = shape.Select(m => m.Key).ToArray();
                JsonObject given = value switch
                {
                    JsonArray list when list.Count == members.Length => new JsonObject(members.Select((m, i) => KeyValuePair.Create(m, list[i]?.DeepClone()))),
                    JsonArray => throw SceneEditCommands.Wrong(path, $"{members.Length} values ({string.Join(", ", members)})"),
                    JsonObject map => map,
                    _ => throw SceneEditCommands.Wrong(path, $"[{string.Join(", ", members)}]"),
                };
                foreach ((string name, JsonNode? member) in given)
                {
                    if (!members.Contains(name))
                        throw new MCPException($"{path} has no field {SceneEditCommands.Plain(name, "a field")}. It has: {string.Join(", ", members)}.");
                    FieldInfo field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!;
                    shape[name] = ToSaved(member, field.FieldType, path + "." + name);
                }
                return shape;
            }

            private static JsonNode Moves(JsonNode? value, string path)
            {
                const string form = "{property: {from?: value, to?: value}}";
                JsonObject moves = new();
                foreach ((string name, JsonNode? move) in value as JsonObject ?? throw SceneEditCommands.Wrong(path, form))
                {
                    if (xg.ui.UICatalog.Find(name) is not { } property || !property.Has(xg.ui.UIPropertyFlags.Animatable))
                        throw new MCPException($"{path}: {SceneEditCommands.Plain(name, "a property")} can't be animated. These can: {string.Join(", ", xg.ui.UICatalog.Properties.Where(p => p.Has(xg.ui.UIPropertyFlags.Animatable)).Select(p => p.Name))}.");
                    JsonObject saved = new();
                    foreach ((string key, JsonNode? end) in move as JsonObject ?? throw SceneEditCommands.Wrong($"{path}.{name}", "{from?, to?}"))
                    {
                        if (key is not ("from" or "to") || end is null)
                            throw SceneEditCommands.Wrong($"{path}.{name}", "{from?, to?}");
                        if (xg.ui.UICatalog.TokenOf(property, end) is null && !xg.ui.UICatalog.TryRead(property, end, out _, out string? error))
                            throw new MCPException($"{path}: {error}.");
                        saved[key] = end.DeepClone();
                    }
                    moves[property.Name] = saved;
                }
                return moves;
            }

            private static JsonNode? Saved(object? value, Type type) => ChoreoScripts.WriteValue(value, type) is { } json ? JsonNode.Parse(json) : null;
        }

        // ------------------------------------------------------------
        // Reading
        // ------------------------------------------------------------
        public static void Describe(JsonObject result, ChoreoGraphDriver driver)
        {
            ChoreoGraphData graph = driver.Graph;
            ChoreoScope scope = ScopeOf(driver);
            string Slot(string id) => graph.FindSlot(id)?.Name ?? id + " (missing)";
            string Entry(string id) => graph.FindEntry(id)?.Name ?? id + " (missing)";

            result["signals"] = graph.Signals.Length == 0 ? null : graph.Signals;
            if (scope.Catalog.SignalEnum(graph.Signals) is { } signals)
                result["signalValues"] = new JsonArray(signals.Values.Select(v => (JsonNode)v.Name).ToArray());
            result["whilePlaying"] = NameOf(graph.WhilePlaying);
            result["time"] = NameOf(graph.Time);
            if (graph.KeepPlaying)
                result["keepPlaying"] = true;
            if (UIGraphs.DocumentGuid(driver.Guid) is { } document)
                result["uiDocument"] = ProjectService.Assets!.PathOf(document);
            result["pages"] = new JsonArray(graph.Pages.Select(page =>
            {
                JsonObject row = new() { ["id"] = page.Id, ["name"] = page.Name };
                if (page.IsSubpage)
                    row["parent"] = graph.FindPage(page.Parent)?.Name ?? page.Parent;
                return (JsonNode)row;
            }).ToArray());
            result["slots"] = new JsonArray(graph.Slots.Select(slot =>
            {
                JsonObject row = new() { ["name"] = slot.Name, ["type"] = slot.Type.Length == 0 ? null : slot.Type, ["filledBy"] = NameOf(slot.FilledBy), ["required"] = slot.Required };
                if (slot.Many)
                    row["many"] = true;
                if (slot.Description.Length > 0)
                    row["description"] = slot.Description;
                return (JsonNode)row;
            }).ToArray());
            result["blackboard"] = new JsonArray(graph.Blackboard.Select(entry =>
            {
                JsonObject row = new() { ["name"] = entry.Name, ["type"] = entry.Type, ["value"] = Shown(entry.Value) };
                if (entry.Tooltip.Length > 0)
                    row["tooltip"] = entry.Tooltip;
                return (JsonNode)row;
            }).ToArray());

            void Fields(JsonObject row, JsonObject values, Dictionary<string, string> links, Dictionary<string, string> slotLinks)
            {
                if (values.Count > 0)
                    row["values"] = new JsonObject(values.Select(v => KeyValuePair.Create(v.Key, Shown((v.Value as JsonObject)?["value"]))));
                if (links.Count > 0)
                    row["reads"] = new JsonObject(links.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)Entry(l.Value))));
                if (slotLinks.Count > 0)
                    row["slots"] = new JsonObject(slotLinks.Select(l => KeyValuePair.Create(l.Key, (JsonNode?)Slot(l.Value))));
            }

            JsonArray nodes = new();
            foreach (ChoreoNode node in graph.Nodes.Take(MaxNodes))
            {
                JsonObject row = new()
                {
                    ["id"] = node.Id,
                    ["title"] = scope.TitleOf(node),
                    ["kind"] = NameOf(node.Kind),
                    ["page"] = graph.FindPage(node.Page)?.Name ?? node.Page,
                    ["position"] = new JsonArray(JSONNumber.Write(node.X), JSONNumber.Write(node.Y)),
                };
                if (node.Note is { Length: > 0 } note)
                    row["note"] = note;
                if (node.Bookmark)
                    row["bookmark"] = true;
                if (node.LivesWith.Length > 0)
                    row["livesWith"] = node.LivesWith;
                switch (node.Kind)
                {
                    case ChoreoNodeKind.Step:
                        if (node.Asset.Length > 0)
                            row["asset"] = ProjectService.Assets!.PathOf(node.Asset) ?? node.Asset + " (missing)";
                        row["step"] = scope.KeyOf(node);
                        if (scope.DescOf(node)?.UsesSlot != false)
                            row["slot"] = Slot(node.Slot);
                        Fields(row, node.Values, node.Links, node.SlotLinks);
                        if (node.Play != StepPlayMode.Sequential)
                            row["play"] = NameOf(node.Play);
                        if (node.IfRunning != ChoreoReentry.Ignore)
                            row["ifRunning"] = NameOf(node.IfRunning);
                        if (node.PutResultIn.Length > 0)
                            row["putResultIn"] = Slot(node.PutResultIn);
                        if (node.Signals.Count > 0)
                            row["signals"] = new JsonObject(node.Signals.Select(s => KeyValuePair.Create(s.Name, s.PutContextIn.Length > 0 ? (JsonNode?)Slot(s.PutContextIn) : null)));
                        break;
                    case ChoreoNodeKind.GraphSignal:
                        row["signal"] = node.Signal;
                        if (node.PutContextIn.Length > 0)
                            row["putContextIn"] = Slot(node.PutContextIn);
                        break;
                    case ChoreoNodeKind.Terminus:
                        row["subpage"] = graph.FindPage(node.Subpage)?.Name ?? node.Subpage + " (missing)";
                        break;
                    case ChoreoNodeKind.SetValue:
                        row["entry"] = Entry(node.Entry);
                        row["value"] = Shown(node.Value);
                        break;
                    case ChoreoNodeKind.Repeat:
                        row["count"] = node.Count;
                        break;
                    case ChoreoNodeKind.Pick:
                        row["chooseBy"] = NameOf(node.ChooseBy);
                        if (node.DontRepeatLast)
                            row["dontRepeatLast"] = true;
                        row["branches"] = new JsonArray(node.Branches.Select(branch =>
                        {
                            JsonObject shown = new() { ["weight"] = JSONNumber.Write(branch.Weight) };
                            if (branch.Condition is { Key.Length: > 0 } condition)
                            {
                                shown["condition"] = condition.Key;
                                if (scope.Catalog.Condition(condition.Key)?.UsesSlot != false)
                                    shown["slot"] = Slot(condition.Slot);
                                if (condition.Invert)
                                    shown["invert"] = true;
                                Fields(shown, condition.Values, condition.Links, condition.SlotLinks);
                            }
                            return (JsonNode)shown;
                        }).ToArray());
                        break;
                    default:
                        if (node.HasBranches)
                            row["branches"] = node.Branches.Count;
                        break;
                }
                nodes.Add(row);
            }
            result["nodes"] = nodes;
            if (graph.Nodes.Count > MaxNodes)
                result["nodeCount"] = graph.Nodes.Count;
            result["links"] = new JsonArray(graph.Wires.Take(MaxNodes * 2).Select(wire =>
            {
                JsonObject row = new() { ["from"] = wire.From, ["to"] = wire.To };
                if (ChoreoWire.BranchOf(wire.Pin) is >= 0 and int branch)
                    row["branch"] = branch + 1;
                else if (wire.Pin.StartsWith(ChoreoWire.SignalPrefix, StringComparison.Ordinal))
                    row["signal"] = wire.Pin[ChoreoWire.SignalPrefix.Length..];
                return (JsonNode)row;
            }).ToArray());
            if (Issues(driver) is { Count: > 0 } issues)
                result["issues"] = new JsonArray(issues.Take(MaxNodes).Select(i => (JsonNode)i).ToArray());
        }

        public static void Describe(JsonObject result, ChoreoStepDriver driver)
        {
            result["step"] = driver.Asset.Data.Step;
            result["values"] = new JsonObject(driver.Asset.Data.Values.Select(v => KeyValuePair.Create(v.Key, Shown((v.Value as JsonObject)?["value"]))));
        }

        // The Steps, conditions and signal enums, for type_find.
        public static List<JsonNode> Catalog(string? text)
        {
            ChoreoCatalog catalog = ChoreoScripts.Catalog;
            JsonNode Row(string what, ChoreoStepDesc desc)
            {
                JsonObject row = new() { ["is"] = what, ["key"] = desc.Key, ["title"] = desc.Title };
                if (desc.Category.Length > 0)
                    row["category"] = desc.Category;
                if (desc.Tooltip.Length > 0)
                    row["tooltip"] = desc.Tooltip;
                if (desc.UsesSlot)
                    row["slotType"] = desc.SlotType.Length > 0 ? desc.SlotType : "any actor";
                if (desc.GivesActor)
                    row["givesActor"] = true;
                if (what == "step" && !desc.SendsSignals)
                    row["sendsSignals"] = false;
                JsonObject values = new(), slots = new();
                foreach (ChoreoParamDesc param in desc.Params)
                    if (param.IsSlot)
                        slots[param.Name] = param.SlotType.Length > 0 ? param.SlotType : "any actor";
                    else
                        values[param.Name] = new JsonObject { ["type"] = param.ValueType, ["default"] = Shown((param.Default as JsonObject)?["value"]) };
                if (values.Count > 0)
                    row["values"] = values;
                if (slots.Count > 0)
                    row["slots"] = slots;
                return row;
            }
            bool Has(string key, string title) => text is null || key.Contains(text, StringComparison.OrdinalIgnoreCase) || title.Contains(text, StringComparison.OrdinalIgnoreCase);
            return catalog.Steps.Where(s => Has(s.Key, s.Title)).Select(s => Row("step", s))
                .Concat(catalog.Conditions.Where(c => Has(c.Key, c.Title)).Select(c => Row("condition", c)))
                .Concat(catalog.Signals.Where(s => Has(s.Key, s.Name)).Select(s => (JsonNode)new JsonObject { ["is"] = "signals", ["key"] = s.Key, ["values"] = new JsonArray(s.Values.Select(v => (JsonNode)v.Name).ToArray()) }))
                .ToList();
        }

        // ------------------------------------------------------------
        // Shared
        // ------------------------------------------------------------
        private static bool IsAsset(Type type) => type.FullName is "xg.AssetReference" or "xg.PrefabRef" or "xg.ChoreoGraphRef" or "xg.ui.UIDocumentRef" or "xg.ui.UIThemeRef";

        // A saved value as it is given: numbers in a list, an asset by its path.
        private static JsonNode? Shown(JsonNode? value)
        {
            if (value is not JsonObject { Count: > 0 } fields)
                return value?.DeepClone();
            if (fields.All(f => f.Value is JsonObject && xg.ui.UICatalog.Find(f.Key) is not null))
                return fields.DeepClone();
            if (fields.Count == 1 && fields["Guid"] is not null)
            {
                string guid = ChoreoValues.Read(fields, typeof(AssetReference), default(AssetReference))?.ToString() ?? string.Empty;
                return guid.Length == 0 ? null : ProjectService.Assets?.PathOf(guid) ?? EngineAssets.PathOf(guid) ?? guid + " (missing)";
            }
            return fields.All(f => f.Value?.GetValueKind() == JsonValueKind.Number) ? new JsonArray(fields.Select(f => f.Value?.DeepClone()).ToArray())
                : new JsonObject(fields.Select(f => KeyValuePair.Create(f.Key, Shown(f.Value))));
        }

        private static string Show(JsonNode? value)
        {
            string text = Shown(value)?.ToJsonString(JSONRPC.Compact) ?? "none";
            return text.Length <= 200 ? text : text[..200] + "...";
        }

        private static ChoreoStepDesc Lookup(List<ChoreoStepDesc> all, string name, string what)
        {
            List<ChoreoStepDesc> found = all.Where(s => s.Key == name || s.Key.Split(',')[0] == name || s.Former.Contains(name)).ToList();
            if (found.Count == 0)
                found = all.Where(s => string.Equals(s.Title, name, StringComparison.OrdinalIgnoreCase) || string.Equals(ChoreoCatalog.ShortName(s.Key), name, StringComparison.OrdinalIgnoreCase)).ToList();
            return found.Count switch
            {
                1 => found[0],
                0 => throw Missing(what, name, all.Select(s => s.Title)),
                _ => throw new MCPException($"several {what}s are named {name}: {string.Join("; ", found.Select(s => s.Key))}. Use the key."),
            };
        }

        private static T? Find<T>(List<T> list, string text, Func<T, string> id, Func<T, string> name) where T : class =>
            list.Find(i => id(i) == text) ?? list.Find(i => name(i) == text) ?? list.Find(i => string.Equals(name(i), text, StringComparison.OrdinalIgnoreCase));

        private static MCPException Missing(string what, string name, IEnumerable<string> known)
        {
            string[] names = known.Take(50).ToArray();
            return new MCPException($"there is no {what} {SceneEditCommands.Plain(name, what)}. {(names.Length > 0 ? "There are: " + string.Join(", ", names) : "There are none")}.");
        }

        private static JsonObject Map(JsonObject given, string key) => given[key] switch
        {
            null => new JsonObject(),
            JsonObject map => map,
            _ => throw SceneEditCommands.Wrong(key, "an object"),
        };

        private static bool Flag(JsonNode node, string key) =>
            node is JsonValue value && value.TryGetValue(out bool flag) ? flag : throw SceneEditCommands.Wrong(SceneEditCommands.Plain(key, "a name"), "true or false");

        private static string NameOf<T>(T value) where T : struct, Enum
        {
            string name = value.ToString();
            return char.ToLowerInvariant(name[0]) + name[1..];
        }

        private static string Quote(string text) => SceneEditCommands.Quote(text);

        private static string Changes(string title, List<string> changes, bool optional = false)
        {
            if (changes.Count == 0 && !optional)
                throw new MCPException("nothing to change.");
            return changes.Count == 0 ? title : title + ": " + string.Join(", ", changes);
        }
    }
}
