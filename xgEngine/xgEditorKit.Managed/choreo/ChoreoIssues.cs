// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // A graph with what its nodes refer to: the Steps in code and the Step assets.
    public sealed class ChoreoScope
    {
        private readonly Func<string, ChoreoStepData?> _asset;
        private readonly Func<string, string> _assetName;

        public ChoreoScope(ChoreoGraphData graph, ChoreoCatalog catalog, Func<string, ChoreoStepData?> asset, Func<string, string> assetName)
        {
            Graph = graph;
            Catalog = catalog;
            _asset = asset;
            _assetName = assetName;
        }

        // What the UI Document that has this graph calls an element, by its id or name; null when it has none. Unset: not known.
        public Func<string, string?>? Element;

        public ChoreoGraphData Graph { get; }
        public ChoreoCatalog Catalog { get; }

        public ChoreoStepData? Asset(string guid) => guid.Length == 0 ? null : _asset(guid);
        public string AssetName(string guid) => _assetName(guid);

        public string KeyOf(ChoreoNode node) => node.Asset.Length > 0 ? Asset(node.Asset)?.Step ?? string.Empty : node.Step;
        public ChoreoStepDesc? DescOf(ChoreoNode node) => node.Kind == ChoreoNodeKind.Step ? Catalog.Step(KeyOf(node)) : null;

        public static string KindName(ChoreoNodeKind kind) => kind switch
        {
            ChoreoNodeKind.GraphSignal => "Graph Signal",
            ChoreoNodeKind.SetValue => "Set Value",
            _ => kind.ToString(),
        };

        public string TitleOf(ChoreoNode node)
        {
            if (node.Title.Length > 0)
                return node.Title;
            if (node.Kind == ChoreoNodeKind.Terminus)
                return Graph.FindPage(node.Subpage)?.Name ?? "No Subpage";
            if (node.Kind != ChoreoNodeKind.Step)
                return KindName(node.Kind);
            if (node.Asset.Length > 0)
                return AssetName(node.Asset);
            return DescOf(node)?.Title ?? SerializedNames.Nicify(ChoreoCatalog.ShortName(node.Step));
        }

        // The value below the node's own: the Step asset's, else the code's default ({type, value}).
        public JsonNode? BaseValue(ChoreoNode node, ChoreoParamDesc param) => Field(Asset(node.Asset)?.Values, param) ?? param.Default;
        public JsonNode? ValueOf(ChoreoNode node, ChoreoParamDesc param) => Field(node.Values, param) ?? BaseValue(node, param);
        public static bool IsOwn(ChoreoNode node, ChoreoParamDesc param) => Field(node.Values, param) is not null || LinkOf(node.Links, param) is not null;

        public static JsonNode? Field(JsonObject? values, ChoreoParamDesc param)
        {
            if (values is null)
                return null;
            if (values.TryGetPropertyValue(param.Name, out JsonNode? own))
                return own;
            foreach (string former in param.Former)
                if (values.TryGetPropertyValue(former, out own))
                    return own;
            return null;
        }

        public static string? LinkOf(Dictionary<string, string> links, ChoreoParamDesc param)
        {
            if (links.TryGetValue(param.Name, out string? id))
                return id;
            foreach (string former in param.Former)
                if (links.TryGetValue(former, out id))
                    return id;
            return null;
        }

        // The number of values a node changes on its Step asset.
        public int Overrides(ChoreoNode node) => node.Asset.Length == 0 ? 0 : node.Values.Select(v => v.Key).Union(node.Links.Keys).Count();

        // The fields a node keeps that its Step no longer has.
        public List<string> Orphans(ChoreoNode node) => DescOf(node) is not { } desc ? new List<string>()
            : node.Values.Select(v => v.Key).Union(node.Links.Keys).Union(node.SlotLinks.Keys).Where(name => desc.Param(name) is null).ToList();

        public bool Fits(ChoreoSlot? slot, string need) => need.Length == 0 || slot is not null && slot.Type == need;

        // The slot a new Step starts on: the first of the type it needs, else Self.
        public string SlotFor(string need) => need.Length == 0 ? ChoreoSlot.SelfId : Graph.Slots.Find(s => s.Type == need)?.Id ?? ChoreoSlot.SelfId;
        public bool HasSlotFor(string need) => need.Length == 0 || Graph.Slots.Exists(s => s.Type == need);

        public bool SignalExists(string value) => Catalog.SignalEnum(Graph.Signals)?.Current(value) is not null;

        // Everything wrong with a node, in words. It still plays; what can't work fails there.
        public List<string> IssuesOf(ChoreoNode node)
        {
            List<string> issues = new();
            void NeedsSlot(string slotId, string need, string what)
            {
                ChoreoSlot? slot = Graph.FindSlot(slotId);
                if (slot is null)
                    issues.Add($"{what} is on a slot that no longer exists");
                else if (!Fits(slot, need))
                    issues.Add($"Slot {slot.Name} holds {(slot.Type.Length == 0 ? "any actor" : ChoreoCatalog.ShortName(slot.Type))}. {what} needs {ChoreoCatalog.ShortName(need)} and fails without it");
            }
            void Reads(Dictionary<string, string> links, ChoreoStepDesc desc)
            {
                foreach (ChoreoParamDesc param in desc.Params)
                {
                    if (param.IsSlot || LinkOf(links, param) is not { } link)
                        continue;
                    if (Graph.FindEntry(link) is not { } entry)
                        issues.Add($"{param.Label} reads a Blackboard entry that no longer exists");
                    else if (entry.Type != param.ValueType)
                        issues.Add($"{param.Label} needs {param.ValueType}, but reads {entry.Name}, which is {entry.Type}");
                }
            }
            void Slots(Dictionary<string, string> slotLinks, ChoreoStepDesc desc)
            {
                foreach (ChoreoParamDesc param in desc.Params)
                    if (param.IsSlot)
                        NeedsSlot(LinkOf(slotLinks, param) ?? ChoreoSlot.SelfId, param.SlotType, param.Label);
            }

            void Elements(JsonObject values, ChoreoStepDesc desc)
            {
                foreach (ChoreoParamDesc param in desc.Params)
                    if (param.IsElement && Element is not null && ((Field(values, param) ?? param.Default) as JsonObject)?["value"] is JsonValue value
                        && value.TryGetValue(out string? id) && id.Length > 0 && Element(id) is null)
                        issues.Add($"{param.Label} was removed from the UI Document");
            }

            if (node.LivesWith.Length > 0)
            {
                if (Graph.FindNode(node.LivesWith) is not { } owner)
                    issues.Add("The node it lives with no longer exists");
                else if (ChoreoEdit.CanLiveWith(Graph, node, owner) is { } problem)
                    issues.Add($"It can't live with {TitleOf(owner)}: {problem}");
            }
            switch (node.Kind)
            {
                case ChoreoNodeKind.Step:
                {
                    if (node.Asset.Length > 0 && Asset(node.Asset) is null)
                    {
                        issues.Add("Its Step asset is missing. It fails when it plays");
                        break;
                    }
                    if (DescOf(node) is not { } desc)
                    {
                        string key = KeyOf(node);
                        issues.Add(key.Length == 0 ? "It has no Step" : $"{key.Split(',')[0]} no longer exists. It fails when it plays");
                        break;
                    }
                    if (desc.UsesSlot)
                        NeedsSlot(node.Slot, desc.SlotType, "This Step");
                    Slots(node.SlotLinks, desc);
                    Reads(node.Links, desc);
                    if (node.Slot == ChoreoSlot.SelfId)
                        Elements(node.Values, desc);
                    foreach (string orphan in Orphans(node))
                        issues.Add($"It keeps a value for {orphan}, which its Step no longer has");
                    break;
                }
                case ChoreoNodeKind.GraphSignal:
                    if (node.Signal.Length == 0)
                        issues.Add("No signal chosen, so it never starts");
                    else if (!SignalExists(node.Signal))
                        issues.Add($"{node.Signal} is not a signal of this graph");
                    break;
                case ChoreoNodeKind.SetValue:
                    if (Graph.FindEntry(node.Entry) is null)
                        issues.Add(node.Entry.Length == 0 ? "No Blackboard entry chosen" : "Its Blackboard entry no longer exists");
                    break;
                case ChoreoNodeKind.Terminus:
                    if (Graph.FindPage(node.Subpage) is null)
                        issues.Add("Its subpage no longer exists");
                    break;
                case ChoreoNodeKind.Pick when node.ChooseBy == ChoreoPickBy.Condition:
                    for (int i = 0; i < node.Branches.Count; i++)
                    {
                        if (node.Branches[i].Condition is not { Key.Length: > 0 } condition)
                            continue;
                        if (Catalog.Condition(condition.Key) is not { } desc)
                        {
                            issues.Add($"Branch {i + 1} asks {condition.Key.Split(',')[0]}, which no longer exists. It counts as not true");
                            continue;
                        }
                        if (desc.UsesSlot)
                            NeedsSlot(condition.Slot, desc.SlotType, desc.Title);
                        Slots(condition.SlotLinks, desc);
                        Reads(condition.Links, desc);
                        Elements(condition.Values, desc);
                    }
                    break;
            }
            foreach (ChoreoSignalPin signal in node.Signals)
                if (!SignalExists(signal.Name))
                    issues.Add($"{signal.Name} is not a signal of this graph");
            if (LoopsWithoutTime(node))
                issues.Add("It is in a loop where nothing takes time. The play stops there with an error");
            return issues;
        }

        // Whether the flow can come back to the node without waiting: only Steps known to end at once are on the way.
        private bool LoopsWithoutTime(ChoreoNode start)
        {
            if (!EndsAtOnce(start))
                return false;
            HashSet<string> seen = new();
            Stack<string> open = new();
            open.Push(start.Id);
            while (open.Count > 0)
            {
                string from = open.Pop();
                foreach (ChoreoWire wire in Graph.Wires)
                {
                    if (wire.From != from || wire.Pin != ChoreoWire.NextPin)
                        continue;
                    if (wire.To == start.Id)
                        return true;
                    if (Graph.FindNode(wire.To) is { } next && EndsAtOnce(next) && seen.Add(next.Id))
                        open.Push(next.Id);
                }
            }
            return false;
        }

        private static bool EndsAtOnce(ChoreoNode node) => node.Kind == ChoreoNodeKind.SetValue;

        // Every signal in use the graph's enum doesn't have (or signals = another enum): the node and the value.
        public List<(ChoreoNode Node, string Signal)> LostSignals(string signals)
        {
            ChoreoSignalsDesc? desc = Catalog.SignalEnum(signals);
            List<(ChoreoNode, string)> lost = new();
            foreach (ChoreoNode node in Graph.Nodes)
            {
                if (node.Kind == ChoreoNodeKind.GraphSignal && node.Signal.Length > 0 && desc?.Current(node.Signal) is null)
                    lost.Add((node, node.Signal));
                foreach (ChoreoSignalPin pin in node.Signals)
                    if (desc?.Current(pin.Name) is null)
                        lost.Add((node, pin.Name));
            }
            return lost;
        }

        // The nodes that act on or name a slot.
        public List<ChoreoNode> SlotUsers(string slot) => Graph.Nodes.Where(n => n.Slot == slot && (slot != ChoreoSlot.SelfId || DescOf(n)?.UsesSlot == true) || n.PutResultIn == slot || n.PutContextIn == slot
            || n.SlotLinks.ContainsValue(slot) || n.Signals.Exists(s => s.PutContextIn == slot)
            || n.Branches.Exists(b => b.Condition is { } c && (c.Slot == slot && c.Key.Length > 0 || c.SlotLinks.ContainsValue(slot)))).ToList();

        // The nodes that read or write a Blackboard entry.
        public List<ChoreoNode> EntryUsers(string entry) => Graph.Nodes.Where(n => n.Entry == entry || n.Links.ContainsValue(entry)
            || n.Branches.Exists(b => b.Condition is { } c && c.Links.ContainsValue(entry))).ToList();

        // The nodes that need the entry to keep its type.
        public List<ChoreoNode> EntryReaders(string entry) => Graph.Nodes.Where(n => n.Links.ContainsValue(entry)
            || n.Branches.Exists(b => b.Condition is { } c && c.Links.ContainsValue(entry))).ToList();

        // The nodes that fit the slot as it is and wouldn't with type.
        public List<ChoreoNode> LostByType(ChoreoSlot slot, string type)
        {
            HashSet<ChoreoNode> before = Misfits(slot);
            string was = slot.Type;
            slot.Type = type;
            HashSet<ChoreoNode> after = Misfits(slot);
            slot.Type = was;
            return after.Where(n => !before.Contains(n)).ToList();
        }

        private HashSet<ChoreoNode> Misfits(ChoreoSlot slot)
        {
            HashSet<ChoreoNode> misfits = new();
            foreach (ChoreoNode node in Graph.Nodes)
            {
                if (DescOf(node) is not { } desc)
                    continue;
                if (desc.UsesSlot && node.Slot == slot.Id && !Fits(slot, desc.SlotType))
                    misfits.Add(node);
                foreach (ChoreoParamDesc param in desc.Params)
                    if (param.IsSlot && (LinkOf(node.SlotLinks, param) ?? ChoreoSlot.SelfId) == slot.Id && !Fits(slot, param.SlotType))
                        misfits.Add(node);
            }
            return misfits;
        }
    }

    internal static class SerializedNames
    {
        // "MoveSpeed" -> "Move Speed".
        public static string Nicify(string name)
        {
            System.Text.StringBuilder text = new();
            for (int i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]) && !char.IsUpper(name[i - 1]))
                    text.Append(' ');
                text.Append(name[i]);
            }
            return text.ToString();
        }
    }
}
