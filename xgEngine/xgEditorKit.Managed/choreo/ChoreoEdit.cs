// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg.math;

namespace xg.editor
{
    // The changes the Choreo Graph Editor makes to a graph. No UI and no undo.
    public static class ChoreoEdit
    {
        public const string ClipFormat = "xge.choreo";

        public static readonly string[] ColorNames = ["Grey", "Blue", "Teal", "Green", "Yellow", "Orange", "Red", "Purple"];
        private static readonly string[] _colors = ["", "#4f7fc4", "#3f9e93", "#5f9e4a", "#b89a3a", "#c47a3c", "#bf5252", "#8468c0"];

        // A comment's colour as #rrggbb, or null for grey.
        public static string? ColorOf(string color)
        {
            int named = Array.IndexOf(ColorNames, color);
            return named == 0 || color.Length == 0 ? null : named > 0 ? _colors[named] : color;
        }

        public static bool IsFixed(ChoreoNode node) => node.Kind is ChoreoNodeKind.Start or ChoreoNodeKind.Entry;

        // A new node of a kind, with the branches a composition starts with.
        public static ChoreoNode Create(ChoreoGraphData graph, string page, ChoreoNodeKind kind, float x, float y)
        {
            ChoreoNode node = new() { Page = page, Kind = kind, X = Snap(x), Y = Snap(y) };
            int branches = kind == ChoreoNodeKind.Repeat ? 1 : node.HasBranches ? 2 : 0;
            for (int i = 0; i < branches; i++)
                node.Branches.Add(new ChoreoBranch());
            if (kind == ChoreoNodeKind.Pick)
                node.ChooseBy = ChoreoPickBy.Random;
            graph.Nodes.Add(node);
            return node;
        }

        public static float Snap(float value) => MathF.Round(value / 10.0f) * 10.0f;

        // The pin a Lives With link leaves from: the target ends with the node it comes from.
        public const string LivesPin = "lives";

        // Why a node can't live with another, or null.
        public static string? CanLiveWith(ChoreoGraphData graph, ChoreoNode node, ChoreoNode owner)
        {
            if (node == owner || graph.WouldCircle(node, owner))
                return "It would live with itself";
            if (node.Page != owner.Page)
                return "Lives With stays on one page";
            if (!owner.TakesTime)
                return $"{ChoreoScope.KindName(owner.Kind)} takes no time";
            return node.TakesTime ? null : $"{ChoreoScope.KindName(node.Kind)} takes no time";
        }

        // Why a wire can't go from a pin to a node, or null.
        public static string? CanLink(ChoreoGraphData graph, string from, string pin, string to)
        {
            if (graph.FindNode(from) is not { } source || graph.FindNode(to) is not { } target)
                return "The node no longer exists";
            if (source.Page != target.Page)
                return "Wires stay on one page";
            if (pin == LivesPin)
                return target.LivesWith == from ? "This link is already there" : CanLiveWith(graph, target, source);
            if (!target.HasInput)
                return $"{ChoreoScope.KindName(target.Kind)} has no input";
            if (from == to && pin == ChoreoWire.NextPin && target.Kind != ChoreoNodeKind.Step)
                return "It would only go back to itself";
            if (graph.Wires.Exists(w => w.From == from && w.Pin == pin && w.To == to))
                return "This wire is already there";
            return null;
        }

        public static ChoreoWire? Link(ChoreoGraphData graph, string from, string pin, string to)
        {
            if (CanLink(graph, from, pin, to) is not null)
                return null;
            if (pin == LivesPin)
            {
                graph.FindNode(to)!.LivesWith = from;
                return null;
            }
            ChoreoWire wire = new() { From = from, Pin = pin, To = to };
            graph.Wires.Add(wire);
            return wire;
        }

        // Removes nodes (never Start or Entry) with their wires. A Terminus leaves its subpage.
        public static void RemoveNodes(ChoreoGraphData graph, IEnumerable<string> ids)
        {
            HashSet<string> removed = ids.Where(id => graph.FindNode(id) is { } node && !IsFixed(node)).ToHashSet();
            graph.Nodes.RemoveAll(n => removed.Contains(n.Id));
            graph.Wires.RemoveAll(w => removed.Contains(w.From) || removed.Contains(w.To));
            foreach (ChoreoNode node in graph.Nodes)
                if (removed.Contains(node.LivesWith))
                    node.LivesWith = string.Empty;
        }

        // Removes a branch and its wires; the later ones move up.
        public static void RemoveBranch(ChoreoGraphData graph, ChoreoNode node, int index)
        {
            if (index < 0 || index >= node.Branches.Count)
                return;
            node.Branches.RemoveAt(index);
            graph.Wires.RemoveAll(w => w.From == node.Id && w.Pin == ChoreoWire.BranchPin(index));
            foreach (ChoreoWire wire in graph.Wires)
                if (wire.From == node.Id && ChoreoWire.BranchOf(wire.Pin) is int branch && branch > index)
                    wire.Pin = ChoreoWire.BranchPin(branch - 1);
        }

        public static void MoveBranch(ChoreoGraphData graph, ChoreoNode node, int index, int offset)
        {
            int other = index + offset;
            if (index < 0 || other < 0 || index >= node.Branches.Count || other >= node.Branches.Count)
                return;
            (node.Branches[index], node.Branches[other]) = (node.Branches[other], node.Branches[index]);
            foreach (ChoreoWire wire in graph.Wires)
                if (wire.From == node.Id && ChoreoWire.BranchOf(wire.Pin) is int branch)
                    wire.Pin = branch == index ? ChoreoWire.BranchPin(other) : branch == other ? ChoreoWire.BranchPin(index) : wire.Pin;
        }

        // Moves a wire within the order of its pin, which is the order its targets start in.
        public static void MoveWire(ChoreoGraphData graph, ChoreoWire wire, int offset)
        {
            List<ChoreoWire> same = graph.Wires.Where(w => w.From == wire.From && w.Pin == wire.Pin).ToList();
            int at = same.IndexOf(wire), to = at + offset;
            if (at < 0 || to < 0 || to >= same.Count)
                return;
            int a = graph.Wires.IndexOf(wire), b = graph.Wires.IndexOf(same[to]);
            (graph.Wires[a], graph.Wires[b]) = (graph.Wires[b], graph.Wires[a]);
        }

        public static void SetSignal(ChoreoGraphData graph, ChoreoNode node, string name, bool on)
        {
            if (on == node.Signals.Exists(s => s.Name == name))
                return;
            if (on)
                node.Signals.Add(new ChoreoSignalPin { Name = name });
            else
            {
                node.Signals.RemoveAll(s => s.Name == name);
                graph.Wires.RemoveAll(w => w.From == node.Id && w.Pin == ChoreoWire.SignalPin(name));
            }
        }

        // Gives a signal pin another value; its wires stay.
        public static void ReplaceSignal(ChoreoGraphData graph, ChoreoNode node, string name, string with)
        {
            if (node.Signals.Find(s => s.Name == name) is not { } pin || node.Signals.Exists(s => s.Name == with))
                return;
            pin.Name = with;
            foreach (ChoreoWire wire in graph.Wires)
                if (wire.From == node.Id && wire.Pin == ChoreoWire.SignalPin(name))
                    wire.Pin = ChoreoWire.SignalPin(with);
        }

        // ------------------------------------------------------------
        // Pages
        // ------------------------------------------------------------

        public static IEnumerable<ChoreoPage> Subpages(ChoreoGraphData graph, string page) => graph.Pages.Where(p => p.Parent == page);

        // The page with every subpage below it.
        public static List<ChoreoPage> Below(ChoreoGraphData graph, string page)
        {
            List<ChoreoPage> pages = new();
            if (graph.FindPage(page) is { } first)
                pages.Add(first);
            for (int i = 0; i < pages.Count; i++)
                foreach (ChoreoPage child in Subpages(graph, pages[i].Id))
                    if (!pages.Contains(child))
                        pages.Add(child);
            return pages;
        }

        // From the top page down to the page.
        public static List<ChoreoPage> Trail(ChoreoGraphData graph, string page)
        {
            List<ChoreoPage> trail = new();
            for (ChoreoPage? at = graph.FindPage(page); at is not null && !trail.Contains(at); at = graph.FindPage(at.Parent))
                trail.Insert(0, at);
            return trail;
        }

        // Adds a subpage with its Entry.
        public static ChoreoPage AddSubpage(ChoreoGraphData graph, string parent, string name)
        {
            ChoreoPage page = new() { Name = name, Parent = parent };
            graph.Pages.Add(page);
            graph.Nodes.Add(new ChoreoNode { Page = page.Id, Kind = ChoreoNodeKind.Entry });
            return page;
        }

        public static string? PageNameProblem(ChoreoGraphData graph, string name, string except = "") =>
            name.Trim().Length == 0 ? "Enter a name" : graph.Pages.Exists(p => p.Id != except && string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase)) ? "There is already a page with this name" : null;

        // Why the page can't be removed, or null.
        public static string? RemovePageProblem(ChoreoGraphData graph, string page) =>
            Below(graph, page).Exists(p => graph.Start?.Page == p.Id) ? "The page with Start can't be removed" : null;

        // Removes a page, its subpages and everything on them, and the Terminus that leads to it.
        public static void RemovePage(ChoreoGraphData graph, string page)
        {
            if (RemovePageProblem(graph, page) is not null)
                return;
            HashSet<string> pages = Below(graph, page).Select(p => p.Id).ToHashSet();
            HashSet<string> nodes = graph.Nodes.Where(n => pages.Contains(n.Page) || n.Kind == ChoreoNodeKind.Terminus && pages.Contains(n.Subpage)).Select(n => n.Id).ToHashSet();
            graph.Pages.RemoveAll(p => pages.Contains(p.Id));
            graph.Nodes.RemoveAll(n => nodes.Contains(n.Id));
            graph.Wires.RemoveAll(w => nodes.Contains(w.From) || nodes.Contains(w.To));
            graph.Comments.RemoveAll(c => pages.Contains(c.Page));
        }

        // Why the nodes can't move to a subpage, or null.
        public static string? MoveToSubpageProblem(ChoreoGraphData graph, IReadOnlyCollection<string> ids, Func<ChoreoNode, string> title)
        {
            List<ChoreoNode> nodes = ids.Select(graph.FindNode).OfType<ChoreoNode>().ToList();
            if (nodes.Count == 0)
                return "Select the Steps to move";
            if (nodes.Find(IsFixed) is { } stays)
                return $"{title(stays)} stays where it is";
            if (nodes.Exists(n => n.Kind == ChoreoNodeKind.GraphSignal))
                return "A Graph Signal can't be on a subpage";
            if (graph.Wires.Exists(w => ids.Contains(w.From) && !ids.Contains(w.To)))
                return "A wire leaves the selection. A subpage has no way back";
            return FirstOf(graph, ids) is null ? "The selection needs one first Step, since a subpage has a single Entry" : null;
        }

        private static string? FirstOf(ChoreoGraphData graph, IReadOnlyCollection<string> ids)
        {
            HashSet<string> into = graph.Wires.Where(w => !ids.Contains(w.From) && ids.Contains(w.To)).Select(w => w.To).ToHashSet();
            into.UnionWith(ids.Where(id => !graph.Wires.Exists(w => w.To == id)));
            return into.Count == 1 ? into.First() : null;
        }

        // Moves nodes to a new subpage and leaves its Terminus, which it returns.
        public static ChoreoNode? MoveToSubpage(ChoreoGraphData graph, IReadOnlyCollection<string> ids, string name)
        {
            if (MoveToSubpageProblem(graph, ids, _ => string.Empty) is not null || FirstOf(graph, ids) is not { } firstId || graph.FindNode(firstId) is not { } first)
                return null;
            string from = first.Page;
            float x = first.X, y = first.Y;
            ChoreoPage page = AddSubpage(graph, from, name);
            ChoreoNode terminus = new() { Page = from, Kind = ChoreoNodeKind.Terminus, Subpage = page.Id, X = x, Y = y };
            foreach (ChoreoWire wire in graph.Wires)
            {
                if (wire.To == firstId && !ids.Contains(wire.From))
                    wire.To = terminus.Id;
                if (!ids.Contains(wire.From))
                    continue;
                for (int i = 0; i + 1 < wire.Points.Count; i += 2)
                {
                    wire.Points[i] -= x;
                    wire.Points[i + 1] += 60.0f - y;
                }
            }
            foreach (string id in ids)
            {
                ChoreoNode node = graph.FindNode(id)!;
                node.Page = page.Id;
                node.X -= x;
                node.Y += 60.0f - y;
                if (node.Kind == ChoreoNodeKind.Terminus && graph.FindPage(node.Subpage) is { } moved)
                    moved.Parent = page.Id;
            }
            foreach (ChoreoNode node in graph.Nodes)
                if (node.LivesWith.Length > 0 && graph.FindNode(node.LivesWith)?.Page != node.Page)
                    node.LivesWith = string.Empty;
            graph.Nodes.Add(terminus);
            graph.Wires.Add(new ChoreoWire { From = graph.EntryOf(page.Id)!.Id, To = firstId });
            return terminus;
        }

        // ------------------------------------------------------------
        // Copy and paste
        // ------------------------------------------------------------

        // The nodes and the wires between them as clipboard text; null without anything to copy. Start and Entry stay out.
        public static string? Copy(ChoreoGraphData graph, IReadOnlyCollection<string> ids)
        {
            List<ChoreoNode> nodes = graph.Nodes.Where(n => ids.Contains(n.Id) && !IsFixed(n)).ToList();
            if (nodes.Count == 0)
                return null;
            HashSet<string> copied = nodes.Select(n => n.Id).ToHashSet();
            ChoreoGraphData clip = new();
            clip.Nodes.AddRange(nodes);
            clip.Wires.AddRange(graph.Wires.Where(w => copied.Contains(w.From) && copied.Contains(w.To)));
            JsonObject json = clip.ToJSON();
            return new JsonObject { ["format"] = ClipFormat, ["version"] = 1, ["nodes"] = json["nodes"]?.DeepClone(), ["wires"] = json["wires"]?.DeepClone() }.ToJsonString(JSONFile.Options);
        }

        public static bool IsClip(string text) => text.Contains(ClipFormat, StringComparison.Ordinal);

        // Pastes nodes on a page, at the place given or a little beside the originals. Returns the new ids; empty when the
        // text isn't a copy or nothing of it may go there.
        public static List<string> Paste(ChoreoGraphData graph, string page, string text, Vector2? at)
        {
            List<string> added = new();
            ChoreoGraphData clip;
            try
            {
                if (!IsClip(text) || JsonNode.Parse(text) is not JsonObject json || json["format"]?.GetValue<string>() != ClipFormat)
                    return added;
                clip = ChoreoGraphData.FromJSON(json);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return added;
            }
            bool subpage = graph.FindPage(page)?.IsSubpage == true;
            clip.Nodes.RemoveAll(n => IsFixed(n) || n.Kind == ChoreoNodeKind.GraphSignal && subpage
                || n.Kind == ChoreoNodeKind.Terminus && (graph.FindPage(n.Subpage)?.Parent != page || graph.TerminusOf(n.Subpage) is not null));
            if (clip.Nodes.Count == 0)
                return added;
            float dx = 30.0f, dy = 40.0f;
            if (at is { } place)
            {
                dx = Snap(place.x - clip.Nodes.Min(n => n.X));
                dy = Snap(place.y - clip.Nodes.Min(n => n.Y));
            }
            Dictionary<string, string> ids = new();
            foreach (ChoreoNode node in clip.Nodes)
            {
                string id = ChoreoGraphData.NewId();
                ids[node.Id] = id;
                node.Id = id;
                node.Page = page;
                node.X += dx;
                node.Y += dy;
                node.Bookmark = false;
                graph.Nodes.Add(node);
                added.Add(id);
            }
            foreach (ChoreoNode node in clip.Nodes)
                node.LivesWith = ids.GetValueOrDefault(node.LivesWith, string.Empty);
            foreach (ChoreoWire wire in clip.Wires)
                if (ids.TryGetValue(wire.From, out string? from) && ids.TryGetValue(wire.To, out string? to))
                {
                    List<float> points = wire.Points.Select((p, i) => p + (i % 2 == 0 ? dx : dy)).ToList();
                    graph.Wires.Add(new ChoreoWire { From = from, Pin = wire.Pin, To = to, Points = points });
                }
            return added;
        }

        // ------------------------------------------------------------
        // Slots, Blackboard and values
        // ------------------------------------------------------------

        public static string UniqueName(string name, IEnumerable<string> taken)
        {
            HashSet<string> names = new(taken, StringComparer.OrdinalIgnoreCase);
            if (!names.Contains(name))
                return name;
            int number = 2;
            while (names.Contains($"{name} {number}"))
                number++;
            return $"{name} {number}";
        }

        // Removes a slot; what used it goes to Self, and what filled it stops.
        public static void RemoveSlot(ChoreoGraphData graph, string slot)
        {
            if (slot == ChoreoSlot.SelfId || graph.Slots.RemoveAll(s => s.Id == slot) == 0)
                return;
            static void Drop(Dictionary<string, string> links, string id)
            {
                foreach (string name in links.Where(l => l.Value == id).Select(l => l.Key).ToArray())
                    links.Remove(name);
            }
            foreach (ChoreoNode node in graph.Nodes)
            {
                if (node.Slot == slot)
                    node.Slot = ChoreoSlot.SelfId;
                if (node.PutResultIn == slot)
                    node.PutResultIn = string.Empty;
                if (node.PutContextIn == slot)
                    node.PutContextIn = string.Empty;
                Drop(node.SlotLinks, slot);
                foreach (ChoreoSignalPin signal in node.Signals)
                    if (signal.PutContextIn == slot)
                        signal.PutContextIn = string.Empty;
                foreach (ChoreoBranch branch in node.Branches)
                    if (branch.Condition is { } condition)
                    {
                        if (condition.Slot == slot)
                            condition.Slot = ChoreoSlot.SelfId;
                        Drop(condition.SlotLinks, slot);
                    }
            }
        }

        // Removes an entry; what read it goes back to its own value.
        public static void RemoveEntry(ChoreoGraphData graph, string entry)
        {
            graph.Blackboard.RemoveAll(e => e.Id == entry);
            foreach (ChoreoNode node in graph.Nodes)
            {
                if (node.Entry == entry)
                    node.Entry = string.Empty;
                foreach (string name in node.Links.Where(l => l.Value == entry).Select(l => l.Key).ToArray())
                    node.Links.Remove(name);
                foreach (ChoreoBranch branch in node.Branches)
                    if (branch.Condition is { } condition)
                        foreach (string name in condition.Links.Where(l => l.Value == entry).Select(l => l.Key).ToArray())
                            condition.Links.Remove(name);
            }
        }

        // Changes an entry's type and converts its default and what Set Value nodes write to it.
        public static void SetEntryType(ChoreoGraphData graph, ChoreoEntry entry, string type)
        {
            if (entry.Type == type)
                return;
            entry.Value = ChoreoValues.Convert(entry.Value, entry.Type, type);
            foreach (ChoreoNode node in graph.Nodes)
                if (node.Kind == ChoreoNodeKind.SetValue && node.Entry == entry.Id)
                    node.Value = ChoreoValues.Convert(node.Value, entry.Type, type);
            entry.Type = type;
        }

        public static void SetValue(ChoreoNode node, ChoreoParamDesc param, JsonNode? field)
        {
            Clear(node, param);
            node.Values[param.Name] = field;
        }

        public static void SetLink(ChoreoNode node, ChoreoParamDesc param, string entry)
        {
            Clear(node, param);
            node.Links[param.Name] = entry;
        }

        // Back to the Step asset's value, or the code's default.
        public static void Clear(ChoreoNode node, ChoreoParamDesc param)
        {
            foreach (string name in param.Former.Append(param.Name))
            {
                node.Values.Remove(name);
                node.Links.Remove(name);
            }
        }

        // Turns a node into a plain Step with the values it had.
        public static void Unlink(ChoreoScope scope, ChoreoNode node)
        {
            if (scope.Asset(node.Asset) is not { } asset)
                return;
            JsonObject values = asset.Values.DeepClone().AsObject();
            foreach ((string name, JsonNode? value) in node.Values)
                values[name] = value?.DeepClone();
            foreach (string linked in node.Links.Keys)
                values.Remove(linked);
            if (node.Title.Length == 0)
                node.Title = scope.AssetName(node.Asset);
            node.Values = values;
            node.Step = asset.Step;
            node.Asset = string.Empty;
        }
    }
}
