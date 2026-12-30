// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using System.Text.Json.Nodes;

namespace xg
{
    // The files of Choreo Graphs and Step assets: the editor files and the built ones (one item whose CGJS chunk holds the
    // JSON the game reads).
    public static class ChoreoFiles
    {
        public const string GraphExtension = ".xgg";
        public const string GraphDataExtension = "xdg";
        public const string StepExtension = ".xgo";
        public const string StepDataExtension = "xdj";
        public const string JSONChunkName = "CGJS";

        public static uint JSONChunk => (uint)('C' | ('G' << 8) | ('J' << 16) | ('S' << 24));

        // Assets as they are edited, unsaved changes included, by GUID text. Only the editor fills this.
        internal static readonly Dictionary<string, string> Edited = new();

        internal static string? ReadJSON(ResourceGUID guid, string extension)
        {
            if (Edited.TryGetValue(guid.ToString(), out string? edited))
                return edited;
            byte[]? bytes = Resources.ReadFile(guid, extension);
            if (bytes is null || Resources.ValidateChunkFile(bytes) != ChunkFileStatus.Valid || !Prefab.TryFirstItem(bytes, out ResourceGUID item)
                || !Resources.FindChunk(bytes, item, JSONChunk, out ulong offset, out ulong size))
                return null;
            return Encoding.UTF8.GetString(bytes, (int)offset, (int)size);
        }
    }

    // A Choreo Graph asset field: the .xgg's GUID (zero = none).
    [StructLayout(LayoutKind.Sequential)]
    public struct ChoreoGraphRef : IEquatable<ChoreoGraphRef>
    {
        public ResourceGUID Guid;

        public ChoreoGraphRef(ResourceGUID guid) => Guid = guid;

        public bool IsNone => Guid.IsZero;

        public static ChoreoGraphRef FromText(string? text) => ResourceID.TryParse(text, out ResourceID id) ? new ChoreoGraphRef(id.File) : default;

        public ChoreoGraph? Load() => ChoreoGraph.Load(Guid);

        public bool Equals(ChoreoGraphRef other) => Guid.Equals(other.Guid);
        public override bool Equals(object? obj) => obj is ChoreoGraphRef other && Equals(other);
        public override int GetHashCode() => Guid.GetHashCode();
        public override string ToString() => IsNone ? string.Empty : Guid.ToString();
    }

    // A graph ready to play: every node with its Step, its values merged from the code's defaults, the Step asset and the
    // node, and its wires by pin. Shared by all plays; a play never changes it.
    public sealed class ChoreoGraph
    {
        internal sealed class Slot
        {
            public ChoreoSlot Data = null!;
            public Type? Type;
            public bool MissingType;
            public int Index;
        }

        // A Step's or condition's values, ready to be set.
        internal sealed class Bound
        {
            public StepInfo Info = null!;
            public readonly List<(StepParam Param, object? Value)> Values = new();
            public readonly List<(StepParam Param, string Entry)> Links = new();
            public readonly List<(StepParam Param, int Slot)> Slots = new();
            public int Slot;
        }

        internal sealed class Branch
        {
            public ChoreoBranch Data = null!;
            public Bound? Condition;
            public Wire[] Wires = Array.Empty<Wire>();
        }

        internal sealed class Pin
        {
            public string Signal = string.Empty;
            public int PutIn = -1;
            public Wire[] Wires = Array.Empty<Wire>();
        }

        internal sealed class Wire
        {
            public ChoreoWire Data = null!;
            public Node To = null!;
            public int Index;
        }

        internal sealed class Node
        {
            public ChoreoNode Data = null!;
            public int Index;
            public string Title = string.Empty;
            public Bound? Step;
            // Why the node can't run (a missing function, class or Step asset); null when it can.
            public string? Missing;
            public int PutResultIn = -1;
            public int PutContextIn = -1;
            public Wire[] Next = Array.Empty<Wire>();
            public Branch[] Branches = Array.Empty<Branch>();
            public Pin[] Pins = Array.Empty<Pin>();
            // The subpage's Entry (Terminus) and how many wires arrive (Join).
            public Node? Entry;
            public int WiresIn;
            // The node it ends with, and the ones that end with it.
            public Node? Owner;
            public Node[] Linked = Array.Empty<Node>();
            // What a Set Value writes.
            public object? SetTo;
        }

        private static readonly Dictionary<ResourceGUID, ChoreoGraph> _loaded = new();

        internal readonly Node[] Nodes;
        internal readonly Wire[] Wires;
        internal readonly Slot[] Slots;
        internal readonly Node? Start;
        internal readonly Type? SignalType;
        internal readonly string? Problem;

        public ChoreoGraphData Data { get; }
        public ResourceGUID Guid { get; }
        public string Name { get; }

        private ChoreoGraph(ChoreoGraphData data, ResourceGUID guid, string name)
        {
            Data = data;
            Guid = guid;
            Name = name;
            SignalType = StepCatalog.FindSignals(data.Signals);
            if (data.Signals.Length > 0 && SignalType is null)
                Debug.LogWarning($"[Choreo] {name}: the signal enum {data.Signals} no longer exists");
            Slots = new Slot[data.Slots.Count];
            for (int i = 0; i < Slots.Length; i++)
            {
                ChoreoSlot slot = data.Slots[i];
                Type? type = slot.Type.Length == 0 ? null : ActorRegistry.FindOwnType(ComponentTypeKeys.Current(slot.Type), false) ?? ActorRegistry.FindOwnType(slot.Type, false);
                Slots[i] = new Slot { Data = slot, Index = i, Type = type, MissingType = slot.Type.Length > 0 && type is null };
                if (Slots[i].MissingType)
                    Problem ??= $"the slot {slot.Name} needs {slot.Type}, which no longer exists";
            }

            Dictionary<string, Node> byId = new();
            Nodes = new Node[data.Nodes.Count];
            for (int i = 0; i < Nodes.Length; i++)
                byId[data.Nodes[i].Id] = Nodes[i] = new Node { Data = data.Nodes[i], Index = i };
            List<Wire> wires = new();
            foreach (ChoreoWire wire in data.Wires)
                if (byId.TryGetValue(wire.To, out Node? to) && byId.ContainsKey(wire.From) && to.Data.HasInput)
                {
                    wires.Add(new Wire { Data = wire, To = to, Index = wires.Count });
                    to.WiresIn++;
                }
            Wires = wires.ToArray();
            foreach (Node node in Nodes)
                Resolve(node, wires, byId);
            foreach (Node node in Nodes)
                if (node.Data is { LivesWith.Length: > 0, TakesTime: true } && byId.TryGetValue(node.Data.LivesWith, out Node? owner) && owner.Data.TakesTime && !data.WouldCircle(node.Data, owner.Data))
                    node.Owner = owner;
            foreach (Node node in Nodes)
                node.Linked = Nodes.Where(n => n.Owner == node).ToArray();
            Start = Array.Find(Nodes, n => n.Data.Kind == ChoreoNodeKind.Start);
            if (Start is null)
                Problem ??= "it has no Start";
        }

        private void Resolve(Node node, List<Wire> wires, Dictionary<string, Node> byId)
        {
            ChoreoNode data = node.Data;
            Wire[] From(string pin) => wires.Where(w => w.Data.From == data.Id && w.Data.Pin == pin).ToArray();
            node.Title = data.Title.Length > 0 ? data.Title : StepCatalog.Nicify(data.Kind.ToString());
            node.Next = From(ChoreoWire.NextPin);
            node.PutResultIn = SlotIndex(data.PutResultIn);
            node.PutContextIn = SlotIndex(data.PutContextIn);
            node.Branches = data.Branches.Select((branch, i) => new Branch
            {
                Data = branch,
                Wires = From(ChoreoWire.BranchPin(i)),
                Condition = branch.Condition is { } condition ? BindCondition(node, condition) : null,
            }).ToArray();
            node.Pins = data.Signals.Select(signal =>
            {
                string name = SignalType is null ? signal.Name : StepCatalog.FindSignal(SignalType, signal.Name) ?? signal.Name;
                if (SignalType is null || StepCatalog.FindSignal(SignalType, signal.Name) is null)
                    Debug.LogWarning($"[Choreo] {Name}: {node.Title} uses the signal {signal.Name}, which the graph doesn't have");
                return new Pin { Signal = name, PutIn = SlotIndex(signal.PutContextIn), Wires = From(ChoreoWire.SignalPin(signal.Name)) };
            }).ToArray();
            if (data.Kind == ChoreoNodeKind.SetValue && Data.FindEntry(data.Entry) is { } written && ChoreoValues.TypeOf(written.Type) is { } type)
                node.SetTo = ChoreoValues.Read(data.Value, type, ChoreoValues.Default(type));
            if (data.Kind == ChoreoNodeKind.Terminus)
            {
                ChoreoNode? entry = Data.EntryOf(data.Subpage);
                node.Entry = entry is null ? null : byId[entry.Id];
                node.Title = data.Title.Length > 0 ? data.Title : Data.FindPage(data.Subpage)?.Name ?? "Subpage";
                if (node.Entry is null)
                    node.Missing = "its subpage no longer exists";
            }
            if (data.Kind != ChoreoNodeKind.Step)
                return;
            string key = data.Step;
            JsonObject? shared = null;
            if (data.Asset.Length > 0)
            {
                if (ReadStep(data.Asset) is { } asset)
                    (key, shared) = (asset.Step, asset.Values);
                else
                    node.Missing = $"its Step asset {data.Asset} is missing";
            }
            StepInfo? info = StepCatalog.FindStep(key);
            if (info is null)
            {
                node.Missing ??= $"{key} no longer exists";
                return;
            }
            if (data.Title.Length == 0)
                node.Title = info.Title;
            if (node.Missing is null)
                node.Step = Bind(info, data.Slot, shared, data.Values, data.Links, data.SlotLinks, node.Title);
        }

        private Bound? BindCondition(Node node, ChoreoCondition condition)
        {
            StepInfo? info = StepCatalog.FindCondition(condition.Key);
            if (info is not null)
                return Bind(info, condition.Slot, null, condition.Values, condition.Links, condition.SlotLinks, node.Title);
            Debug.LogWarning($"[Choreo] {Name}: {node.Title} asks {condition.Key}, which no longer exists. It counts as not true");
            return null;
        }

        private Bound Bind(StepInfo info, string slot, JsonObject? shared, JsonObject own, Dictionary<string, string> links, Dictionary<string, string> slotLinks, string title)
        {
            Bound bound = new() { Info = info, Slot = Math.Max(SlotIndex(slot), 0) };
            Dictionary<StepParam, object?> values = new();
            foreach (StepParam param in info.Params)
                if (!param.IsSlot)
                    values[param] = param.Default;
            foreach (JsonObject? layer in new[] { shared, own })
                foreach ((string name, JsonNode? field) in layer ?? new JsonObject())
                    if (info.Param(name) is { IsSlot: false } param)
                        values[param] = ChoreoValues.ReadField(field, param.Type, values[param]);
            foreach (StepParam param in info.Params)
            {
                string? link = null;
                foreach ((string name, string entry) in links)
                    if (info.Param(name) == param)
                        link = entry;
                if (param.IsSlot)
                {
                    int index = 0;
                    foreach ((string name, string id) in slotLinks)
                        if (info.Param(name) == param)
                            index = Math.Max(SlotIndex(id), 0);
                    bound.Slots.Add((param, index));
                }
                else if (link is not null && Data.FindEntry(link) is { } entry)
                {
                    if (ChoreoValues.TypeOf(entry.Type) != param.Type)
                        Debug.LogWarning($"[Choreo] {Name}: {title} reads {entry.Name}, a {entry.Type}, as {param.Label}. It keeps its own value");
                    else
                        bound.Links.Add((param, link));
                    bound.Values.Add((param, values[param]));
                }
                else
                    bound.Values.Add((param, values[param]));
            }
            return bound;
        }

        private int SlotIndex(string id)
        {
            for (int i = 0; i < Data.Slots.Count; i++)
                if (Data.Slots[i].Id == id)
                    return i;
            return -1;
        }

        // The Step asset by its GUID text, as saved or as it is edited; null when it isn't built.
        internal static ChoreoStepData? ReadStep(string guid)
        {
            if (!ResourceID.TryParse(guid, out ResourceID id) || ChoreoFiles.ReadJSON(id.File, ChoreoFiles.StepDataExtension) is not { } json)
                return null;
            try
            {
                return ChoreoStepData.Parse(json);
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException)
            {
                Debug.LogError($"[Choreo] The Step asset {guid} can't be read: {e.Message}");
                return null;
            }
        }

        // The built graph, kept until ClearCache; null when it isn't built or can't be read (logged).
        public static ChoreoGraph? Load(ResourceGUID guid)
        {
            if (guid.IsZero)
                return null;
            if (_loaded.TryGetValue(guid, out ChoreoGraph? cached))
                return cached;
            string? json = ChoreoFiles.ReadJSON(guid, ChoreoFiles.GraphDataExtension);
            if (json is null)
            {
                Debug.LogError($"[Choreo] The Choreo Graph {guid} isn't built ({guid}.{ChoreoFiles.GraphDataExtension} is in no data folder)");
                return null;
            }
            try
            {
                JsonObject root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("not a JSON object");
                string name = root["name"] is JsonValue value && value.TryGetValue(out string? text) ? text : guid.ToString();
                return _loaded[guid] = new ChoreoGraph(ChoreoGraphData.FromJSON(root), guid, name);
            }
            catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or InvalidOperationException)
            {
                Debug.LogError($"[Choreo] The Choreo Graph {guid} can't be read: {e.Message}");
                return null;
            }
        }

        // A graph made in code, or read from elsewhere. It works on a copy of data.
        public static ChoreoGraph Create(ChoreoGraphData data, string name = "Graph") => new(data.Clone(), default, name);

        // Forgets the loaded graphs, so the next play reads them again. Running plays keep theirs.
        public static void ClearCache() => _loaded.Clear();

        internal static void Forget(ResourceGUID guid) => _loaded.Remove(guid);
    }
}
