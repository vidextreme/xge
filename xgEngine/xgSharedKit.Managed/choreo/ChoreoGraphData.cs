// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg
{
    public enum ChoreoNodeKind : byte
    {
        Start,
        Entry,
        // Plays a subpage (ChoreoNode.Subpage).
        Terminus,
        // Starts a flow when its graph signal is sent.
        GraphSignal,
        // A Step class or a [Step] function (ChoreoNode.Step), or a Step asset (ChoreoNode.Asset).
        Step,
        Sequence,
        Selector,
        Pick,
        Parallel,
        Repeat,
        Join,
        // Writes a Blackboard entry.
        SetValue,
    }

    // When the flow leaves a Step: once it finished, or as soon as it started.
    public enum StepPlayMode : byte
    {
        Sequential,
        Concurrent,
    }

    // What a flow does that reaches a Step which is still running, and Play() while the graph plays.
    public enum ChoreoReentry : byte
    {
        Ignore,
        Restart,
        PlayAgain,
    }

    // Which clock a graph runs on: the game's, which follows Time.Scale, or real time, for menus over a paused game.
    public enum ChoreoTime : byte
    {
        Game,
        Unscaled,
    }

    public enum ChoreoPickBy : byte
    {
        Random,
        Weight,
        Condition,
    }

    public enum ChoreoSlotSource : byte
    {
        ChoreoDriver,
        Step,
        Code,
    }

    public sealed class ChoreoPage
    {
        public string Id = ChoreoGraphData.NewId();
        public string Name = "Page";
        // The page this subpage belongs to; empty for a page.
        public string Parent = string.Empty;

        public bool IsSubpage => Parent.Length > 0;
    }

    public sealed class ChoreoSlot
    {
        public const string SelfId = "self";

        public string Id = ChoreoGraphData.NewId();
        public string Name = "Slot";
        public string Description = string.Empty;
        // A component type key ("Full.Name, Assembly"); empty for any actor.
        public string Type = string.Empty;
        public bool Many;
        public bool Required = true;
        public ChoreoSlotSource FilledBy;
        // What the slot holds. Only "actor" for now.
        public string Kind = "actor";

        public bool IsSelf => Id == SelfId;
    }

    public sealed class ChoreoEntry
    {
        public string Id = ChoreoGraphData.NewId();
        public string Name = "Value";
        // A ChoreoValues type name.
        public string Type = ChoreoValues.Number;
        public JsonNode? Value;
        public string Tooltip = string.Empty;
    }

    // A [Condition] function or ICondition class with its values.
    public sealed class ChoreoCondition
    {
        public string Key = string.Empty;
        public string Slot = ChoreoSlot.SelfId;
        public bool Invert;
        public JsonObject Values = new();
        public Dictionary<string, string> Links = new();
        public Dictionary<string, string> SlotLinks = new();
    }

    // One numbered branch pin of a composition.
    public sealed class ChoreoBranch
    {
        public float Weight = 1.0f;
        public ChoreoCondition? Condition;
    }

    // A signal value a Step shows as a flow pin.
    public sealed class ChoreoSignalPin
    {
        public string Name = string.Empty;
        // The slot that receives the signal's context object; empty for none.
        public string PutContextIn = string.Empty;
    }

    public sealed class ChoreoNode
    {
        public string Id = ChoreoGraphData.NewId();
        public string Page = string.Empty;
        public ChoreoNodeKind Kind = ChoreoNodeKind.Step;
        public float X;
        public float Y;
        // A name given by hand; empty shows the Step's own.
        public string Title = string.Empty;

        // Step: the class key ("Full.Name, Assembly") or function key ("Full.Name.Method, Assembly"), and the Step asset
        // it is based on (32 hex digits, empty for a plain Step).
        public string Step = string.Empty;
        public string Asset = string.Empty;
        // The values set on this node, by field or parameter name: {type, value}. Over a Step asset these are overrides.
        public JsonObject Values = new();
        // Fields that read a Blackboard entry: field name -> entry id.
        public Dictionary<string, string> Links = new();
        // Further slots: field or parameter name -> slot id.
        public Dictionary<string, string> SlotLinks = new();
        public string Slot = ChoreoSlot.SelfId;
        public StepPlayMode Play;
        public ChoreoReentry IfRunning;
        // The slot that receives the actor a Step gives back; empty for none.
        public string PutResultIn = string.Empty;
        public List<ChoreoSignalPin> Signals = new();

        // Compositions.
        public List<ChoreoBranch> Branches = new();
        public ChoreoPickBy ChooseBy;
        public bool DontRepeatLast;
        // Repeat: the number of rounds, 0 until stopped.
        public int Count = 2;

        // Graph Signal: the value it waits for. Terminus: the subpage. Set Value: the entry and what it writes.
        public string Signal = string.Empty;
        public string PutContextIn = string.Empty;
        public string Subpage = string.Empty;
        public string Entry = string.Empty;
        public JsonNode? Value;

        // The Step or composition this one ends with; empty for none. Without a wire into it, it starts with that one too.
        public string LivesWith = string.Empty;

        // Null follows the note in code; empty hides it.
        public string? Note;
        public bool Bookmark;

        public bool HasBranches => Kind is ChoreoNodeKind.Sequence or ChoreoNodeKind.Selector or ChoreoNodeKind.Pick or ChoreoNodeKind.Parallel or ChoreoNodeKind.Repeat;
        // Nodes that take time, which others can live with.
        public bool TakesTime => Kind is ChoreoNodeKind.Step or ChoreoNodeKind.Terminus || HasBranches;
        public bool HasInput => Kind is not (ChoreoNodeKind.Start or ChoreoNodeKind.Entry or ChoreoNodeKind.GraphSignal);
    }

    public sealed class ChoreoWire
    {
        public const string NextPin = "next";
        public const string BranchPrefix = "branch:";
        public const string SignalPrefix = "signal:";

        public string Id = ChoreoGraphData.NewId();
        public string From = string.Empty;
        public string Pin = NextPin;
        public string To = string.Empty;
        // Reroute points as x, y pairs. Drawing only.
        public List<float> Points = new();

        public static string BranchPin(int index) => BranchPrefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        public static string SignalPin(string name) => SignalPrefix + name;

        public static int BranchOf(string pin) =>
            pin.StartsWith(BranchPrefix, StringComparison.Ordinal) && int.TryParse(pin.AsSpan(BranchPrefix.Length), out int index) ? index : -1;
    }

    // A comment box behind the nodes. Drawing only.
    public sealed class ChoreoComment
    {
        public string Id = ChoreoGraphData.NewId();
        public string Page = string.Empty;
        public string Text = "Comment";
        public float X;
        public float Y;
        public float Width = 320.0f;
        public float Height = 200.0f;
        // A ready-made colour name or "#rrggbb".
        public string Color = "Grey";
    }

    // What a Choreo Graph asset holds. The game reads the same form the editor writes, without the parts that are only
    // drawing (ToJSON(forGame: true)).
    public sealed class ChoreoGraphData
    {
        public const int CurrentVersion = 1;

        // The enum whose values Steps send as signals: "Full.Name, Assembly", empty for none.
        public string Signals = string.Empty;
        public ChoreoReentry WhilePlaying;
        public ChoreoTime Time;
        // Plays until it is stopped, so its Graph Signals can start flows at any time.
        public bool KeepPlaying;
        public List<ChoreoPage> Pages = new();
        public List<ChoreoSlot> Slots = new();
        public List<ChoreoEntry> Blackboard = new();
        public List<ChoreoNode> Nodes = new();
        public List<ChoreoWire> Wires = new();
        public List<ChoreoComment> Comments = new();

        public static string NewId() => Guid.NewGuid().ToString("N")[..12];

        // A new graph: one page with Start, and the Self slot.
        public static ChoreoGraphData Create()
        {
            ChoreoGraphData graph = new();
            ChoreoPage page = new() { Name = "Main" };
            graph.Pages.Add(page);
            graph.Slots.Add(new ChoreoSlot { Id = ChoreoSlot.SelfId, Name = "Self" });
            graph.Nodes.Add(new ChoreoNode { Page = page.Id, Kind = ChoreoNodeKind.Start });
            return graph;
        }

        public ChoreoPage? FindPage(string id) => Pages.Find(p => p.Id == id);
        public ChoreoSlot? FindSlot(string id) => Slots.Find(s => s.Id == id);
        public ChoreoEntry? FindEntry(string id) => Blackboard.Find(e => e.Id == id);
        public ChoreoNode? FindNode(string id) => Nodes.Find(n => n.Id == id);
        public ChoreoWire? FindWire(string id) => Wires.Find(w => w.Id == id);
        public ChoreoComment? FindComment(string id) => Comments.Find(c => c.Id == id);
        public ChoreoNode? TerminusOf(string subpage) => Nodes.Find(n => n.Kind == ChoreoNodeKind.Terminus && n.Subpage == subpage);
        public ChoreoNode? EntryOf(string subpage) => Nodes.Find(n => n.Kind == ChoreoNodeKind.Entry && n.Page == subpage);
        public ChoreoNode? Start => Nodes.Find(n => n.Kind == ChoreoNodeKind.Start);

        // Whether a node would end up living with itself.
        public bool WouldCircle(ChoreoNode node, ChoreoNode owner)
        {
            ChoreoNode? at = owner;
            for (int i = 0; at is not null && i <= Nodes.Count; i++)
            {
                if (at == node)
                    return true;
                at = at.LivesWith.Length > 0 ? FindNode(at.LivesWith) : null;
            }
            return at is not null;
        }

        public static ChoreoGraphData Parse(string json) =>
            JsonNode.Parse(json) is JsonObject root ? FromJSON(root) : throw new InvalidDataException("A Choreo Graph is a JSON object");

        public ChoreoGraphData Clone() => FromJSON(ToJSON());

        public static ChoreoGraphData FromJSON(JsonObject json)
        {
            ChoreoGraphData graph = new()
            {
                Signals = Text(json, "signals"),
                WhilePlaying = Pick(json, "whilePlaying", ChoreoReentry.Ignore),
                Time = Pick(json, "time", ChoreoTime.Game),
                KeepPlaying = Flag(json, "keepPlaying"),
            };
            foreach (JsonObject page in Objects(json, "pages"))
                graph.Pages.Add(new ChoreoPage { Id = Id(page), Name = Text(page, "name", "Page"), Parent = Text(page, "parent") });
            foreach (JsonObject slot in Objects(json, "slots"))
                graph.Slots.Add(new ChoreoSlot
                {
                    Id = Id(slot),
                    Name = Text(slot, "name", "Slot"),
                    Description = Text(slot, "description"),
                    Type = Text(slot, "type"),
                    Many = Flag(slot, "many"),
                    Required = Flag(slot, "required", true),
                    FilledBy = Pick(slot, "filledBy", ChoreoSlotSource.ChoreoDriver),
                    Kind = Text(slot, "kind", "actor"),
                });
            if (graph.Slots.Find(s => s.IsSelf) is { } self)
                graph.Slots.Remove(self);
            else
                self = new ChoreoSlot { Id = ChoreoSlot.SelfId, Name = "Self" };
            graph.Slots.Insert(0, self);
            foreach (JsonObject entry in Objects(json, "blackboard"))
                graph.Blackboard.Add(new ChoreoEntry
                {
                    Id = Id(entry),
                    Name = Text(entry, "name", "Value"),
                    Type = Text(entry, "type", ChoreoValues.Number),
                    Value = entry["value"]?.DeepClone(),
                    Tooltip = Text(entry, "tooltip"),
                });
            foreach (JsonObject node in Objects(json, "nodes"))
                graph.Nodes.Add(NodeFromJSON(node));
            foreach (JsonObject wire in Objects(json, "wires"))
            {
                ChoreoWire read = new() { Id = Id(wire), From = Text(wire, "from"), Pin = Text(wire, "pin", ChoreoWire.NextPin), To = Text(wire, "to") };
                foreach (JsonNode? point in wire["points"] as JsonArray ?? new JsonArray())
                    if (point is not null)
                        read.Points.Add(JSONNumber.ReadSingle(point));
                graph.Wires.Add(read);
            }
            foreach (JsonObject comment in Objects(json, "comments"))
                graph.Comments.Add(new ChoreoComment
                {
                    Id = Id(comment),
                    Page = Text(comment, "page"),
                    Text = Text(comment, "text"),
                    X = Number(comment, "x"),
                    Y = Number(comment, "y"),
                    Width = Number(comment, "width", 320.0f),
                    Height = Number(comment, "height", 200.0f),
                    Color = Text(comment, "color", "Grey"),
                });
            return graph;
        }

        public JsonObject ToJSON(bool forGame = false)
        {
            JsonObject json = new();
            Put(json, "signals", Signals);
            Put(json, "whilePlaying", WhilePlaying, ChoreoReentry.Ignore);
            Put(json, "time", Time, ChoreoTime.Game);
            Put(json, "keepPlaying", KeepPlaying);
            json["pages"] = new JsonArray(Pages.Select(page =>
            {
                JsonObject saved = new() { ["id"] = page.Id, ["name"] = page.Name };
                Put(saved, "parent", page.Parent);
                return (JsonNode)saved;
            }).ToArray());
            json["slots"] = new JsonArray(Slots.Select(slot =>
            {
                JsonObject saved = new() { ["id"] = slot.Id, ["name"] = slot.Name, ["kind"] = slot.Kind };
                Put(saved, "description", slot.Description);
                Put(saved, "type", slot.Type);
                Put(saved, "many", slot.Many);
                Put(saved, "required", slot.Required, true);
                Put(saved, "filledBy", slot.FilledBy, ChoreoSlotSource.ChoreoDriver);
                return (JsonNode)saved;
            }).ToArray());
            json["blackboard"] = new JsonArray(Blackboard.Select(entry =>
            {
                JsonObject saved = new() { ["id"] = entry.Id, ["name"] = entry.Name, ["type"] = entry.Type, ["value"] = entry.Value?.DeepClone() };
                Put(saved, "tooltip", entry.Tooltip);
                return (JsonNode)saved;
            }).ToArray());
            json["nodes"] = new JsonArray(Nodes.Select(node => (JsonNode)NodeToJSON(node, forGame)).ToArray());
            json["wires"] = new JsonArray(Wires.Select(wire =>
            {
                JsonObject saved = new() { ["id"] = wire.Id, ["from"] = wire.From, ["pin"] = wire.Pin, ["to"] = wire.To };
                if (!forGame && wire.Points.Count > 0)
                    saved["points"] = new JsonArray(wire.Points.Select(p => (JsonNode?)JSONNumber.Write(p)).ToArray());
                return (JsonNode)saved;
            }).ToArray());
            if (!forGame)
                json["comments"] = new JsonArray(Comments.Select(comment => (JsonNode)new JsonObject
                {
                    ["id"] = comment.Id,
                    ["page"] = comment.Page,
                    ["text"] = comment.Text,
                    ["x"] = JSONNumber.Write(comment.X),
                    ["y"] = JSONNumber.Write(comment.Y),
                    ["width"] = JSONNumber.Write(comment.Width),
                    ["height"] = JSONNumber.Write(comment.Height),
                    ["color"] = comment.Color,
                }).ToArray());
            return json;
        }

        public static ChoreoNode NodeFromJSON(JsonObject json)
        {
            ChoreoNode node = new()
            {
                Id = Id(json),
                Page = Text(json, "page"),
                Kind = Pick(json, "kind", ChoreoNodeKind.Step),
                X = Number(json, "x"),
                Y = Number(json, "y"),
                Title = Text(json, "title"),
                Step = Text(json, "step"),
                Asset = Text(json, "asset"),
                Values = json["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
                Links = Map(json, "links"),
                SlotLinks = Map(json, "slotLinks"),
                Slot = Text(json, "slot", ChoreoSlot.SelfId),
                Play = Pick(json, "play", StepPlayMode.Sequential),
                IfRunning = Pick(json, "ifRunning", ChoreoReentry.Ignore),
                PutResultIn = Text(json, "putResultIn"),
                LivesWith = Text(json, "livesWith"),
                ChooseBy = Pick(json, "chooseBy", ChoreoPickBy.Random),
                DontRepeatLast = Flag(json, "dontRepeatLast"),
                Count = (int)Number(json, "count", 2.0f),
                Signal = Text(json, "signal"),
                PutContextIn = Text(json, "putContextIn"),
                Subpage = Text(json, "subpage"),
                Entry = Text(json, "entry"),
                Value = json["value"]?.DeepClone(),
                Note = json["note"] is JsonValue note && note.TryGetValue(out string? text) ? text : null,
                Bookmark = Flag(json, "bookmark"),
            };
            foreach (JsonObject signal in Objects(json, "signals"))
                node.Signals.Add(new ChoreoSignalPin { Name = Text(signal, "name"), PutContextIn = Text(signal, "putContextIn") });
            foreach (JsonObject branch in Objects(json, "branches"))
                node.Branches.Add(new ChoreoBranch
                {
                    Weight = Number(branch, "weight", 1.0f),
                    Condition = branch["condition"] is JsonObject condition ? new ChoreoCondition
                    {
                        Key = Text(condition, "key"),
                        Slot = Text(condition, "slot", ChoreoSlot.SelfId),
                        Invert = Flag(condition, "invert"),
                        Values = condition["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
                        Links = Map(condition, "links"),
                        SlotLinks = Map(condition, "slotLinks"),
                    } : null,
                });
            return node;
        }

        public static JsonObject NodeToJSON(ChoreoNode node, bool forGame = false)
        {
            JsonObject json = new() { ["id"] = node.Id, ["page"] = node.Page, ["kind"] = node.Kind.ToString() };
            if (!forGame)
            {
                json["x"] = JSONNumber.Write(node.X);
                json["y"] = JSONNumber.Write(node.Y);
                if (node.Note is not null)
                    json["note"] = node.Note;
                Put(json, "bookmark", node.Bookmark);
            }
            Put(json, "title", node.Title);
            Put(json, "step", node.Step);
            Put(json, "asset", node.Asset);
            if (node.Values.Count > 0)
                json["values"] = node.Values.DeepClone();
            Put(json, "links", node.Links);
            Put(json, "slotLinks", node.SlotLinks);
            Put(json, "slot", node.Slot, ChoreoSlot.SelfId);
            Put(json, "play", node.Play, StepPlayMode.Sequential);
            Put(json, "ifRunning", node.IfRunning, ChoreoReentry.Ignore);
            Put(json, "putResultIn", node.PutResultIn);
            Put(json, "livesWith", node.LivesWith);
            if (node.Signals.Count > 0)
                json["signals"] = new JsonArray(node.Signals.Select(signal =>
                {
                    JsonObject saved = new() { ["name"] = signal.Name };
                    Put(saved, "putContextIn", signal.PutContextIn);
                    return (JsonNode)saved;
                }).ToArray());
            if (node.Branches.Count > 0)
                json["branches"] = new JsonArray(node.Branches.Select(branch =>
                {
                    JsonObject saved = new();
                    if (branch.Weight != 1.0f)
                        saved["weight"] = JSONNumber.Write(branch.Weight);
                    if (branch.Condition is { } condition)
                    {
                        JsonObject inner = new() { ["key"] = condition.Key };
                        Put(inner, "slot", condition.Slot, ChoreoSlot.SelfId);
                        Put(inner, "invert", condition.Invert);
                        if (condition.Values.Count > 0)
                            inner["values"] = condition.Values.DeepClone();
                        Put(inner, "links", condition.Links);
                        Put(inner, "slotLinks", condition.SlotLinks);
                        saved["condition"] = inner;
                    }
                    return (JsonNode)saved;
                }).ToArray());
            if (node.Kind == ChoreoNodeKind.Pick)
            {
                Put(json, "chooseBy", node.ChooseBy, ChoreoPickBy.Random);
                Put(json, "dontRepeatLast", node.DontRepeatLast);
            }
            if (node.Kind == ChoreoNodeKind.Repeat)
                json["count"] = node.Count;
            Put(json, "signal", node.Signal);
            Put(json, "putContextIn", node.PutContextIn);
            Put(json, "subpage", node.Subpage);
            Put(json, "entry", node.Entry);
            if (node.Value is not null)
                json["value"] = node.Value.DeepClone();
            return json;
        }

        private static IEnumerable<JsonObject> Objects(JsonObject json, string key) => (json[key] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();

        private static string Id(JsonObject json) => Text(json, "id") is { Length: > 0 } id ? id : NewId();

        private static string Text(JsonObject json, string key, string fallback = "") =>
            json[key] is JsonValue value && value.TryGetValue(out string? text) ? text : fallback;

        private static bool Flag(JsonObject json, string key, bool fallback = false) =>
            json[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;

        private static float Number(JsonObject json, string key, float fallback = 0.0f) =>
            json[key] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number ? fallback : value.TryGetValue(out int whole) ? whole : JSONNumber.ReadSingle(value);

        private static T Pick<T>(JsonObject json, string key, T fallback) where T : struct, Enum =>
            Enum.TryParse(Text(json, key), out T value) && Enum.IsDefined(value) ? value : fallback;

        private static Dictionary<string, string> Map(JsonObject json, string key)
        {
            Dictionary<string, string> map = new();
            foreach ((string name, JsonNode? value) in json[key] as JsonObject ?? new JsonObject())
                if (value is JsonValue text && text.TryGetValue(out string? id))
                    map[name] = id;
            return map;
        }

        private static void Put(JsonObject json, string key, string value, string fallback = "")
        {
            if (value != fallback)
                json[key] = value;
        }

        private static void Put(JsonObject json, string key, bool value, bool fallback = false)
        {
            if (value != fallback)
                json[key] = value;
        }

        private static void Put<T>(JsonObject json, string key, T value, T fallback) where T : struct, Enum
        {
            if (!value.Equals(fallback))
                json[key] = value.ToString();
        }

        private static void Put(JsonObject json, string key, Dictionary<string, string> map)
        {
            if (map.Count > 0)
                json[key] = new JsonObject(map.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value))));
        }
    }

    // One Step type with its values, shared by many nodes.
    public sealed class ChoreoStepData
    {
        public string Step = string.Empty;
        public JsonObject Values = new();

        public static ChoreoStepData Parse(string json) =>
            JsonNode.Parse(json) is JsonObject root ? FromJSON(root) : throw new InvalidDataException("A Step asset is a JSON object");

        public static ChoreoStepData FromJSON(JsonObject json) => new()
        {
            Step = json["step"] is JsonValue value && value.TryGetValue(out string? key) ? key : string.Empty,
            Values = json["values"]?.DeepClone() as JsonObject ?? new JsonObject(),
        };

        public JsonObject ToJSON() => new() { ["step"] = Step, ["values"] = Values.DeepClone() };
    }
}
