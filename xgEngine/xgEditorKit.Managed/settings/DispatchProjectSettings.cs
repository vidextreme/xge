// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg.editor
{
    // One group of the project's Dispatch Graph.
    public sealed class DispatchProjectGroup
    {
        public string Name = string.Empty;
        public DispatchFlow Flow;
        // Groups of the same flow that finish before this one starts.
        public readonly List<string> After = new();
        public bool Parallel;
        public bool Enabled = true;
        // Where the panel shows it, from the corner of its flow's area.
        public float X = DispatchProjectSettings.FirstX;
        public float Y = DispatchProjectSettings.FirstY;
        // Editor only: the icon chosen for it, or null.
        public EditorIcon? Icon;

        public bool IsDefault => Name == Dispatch.DefaultGroup;
    }

    // The project's dispatch groups (ProjectSettings/Dispatch.json) and the order they run in. Default always exists, in
    // the Before Physics flow. The Dispatch Graph panel edits it; a player build gets it in GameSettings.xgs (or a config's
    // "DispatchSettings" table).
    public sealed class DispatchProjectSettings
    {
        public const string Id = "Dispatch";
        public const string BeforePhysicsKey = "BeforePhysics";
        public const string AfterPhysicsKey = "AfterPhysics";
        public const float FirstX = 30.0f;
        public const float FirstY = 44.0f;
        public const float ColumnStep = 250.0f;
        public const float RowStep = 80.0f;

        public readonly List<DispatchProjectGroup> Groups = new() { new DispatchProjectGroup { Name = Dispatch.DefaultGroup } };

        // The open project's saved settings (the editor's DispatchGraphDriver keeps it current).
        public static DispatchProjectSettings Active { get; set; } = new();

        public static string PathIn(string projectRoot) => System.IO.Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public static string Label(DispatchFlow flow) => flow == DispatchFlow.BeforePhysics ? "Before Physics" : "After Physics";

        public DispatchProjectGroup? Find(string name) => Groups.Find(g => g.Name == name);

        public IEnumerable<DispatchProjectGroup> NextOf(string name) => Groups.Where(g => g.After.Contains(name));

        // The groups in the order they run, a flow after the other.
        public List<DispatchProjectGroup> InOrder()
        {
            List<DispatchProjectGroup> order = new();
            foreach (DispatchFlow flow in (ReadOnlySpan<DispatchFlow>)[DispatchFlow.BeforePhysics, DispatchFlow.AfterPhysics])
            {
                List<DispatchProjectGroup> left = Groups.Where(g => g.Flow == flow).ToList();
                while (left.Count > 0)
                {
                    int next = Math.Max(left.FindIndex(g => !g.After.Any(a => left.Exists(l => l.Name == a))), 0);
                    order.Add(left[next]);
                    left.RemoveAt(next);
                }
            }
            return order;
        }

        // Whether first runs before then through one link or more.
        public bool RunsBefore(string first, string then)
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            bool Reaches(string at) => seen.Add(at) && Find(at) is { } group && group.After.Any(a => a == first || Reaches(a));
            return Reaches(then);
        }

        // Why a group can't have this name, or null.
        public string? NameProblem(string name, string? current = null)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "Enter a name";
            if (name.Trim() != name)
                return "A group name can't start or end with a space";
            if (!char.IsAsciiLetter(name[0]) || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or ' ')))
                return "Use letters, digits, spaces and _, a letter first";
            return Groups.Any(g => g.Name != current && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)) ? "That group already exists" : null;
        }

        // Why then can't be linked to run after first, or null.
        public string? LinkProblem(string first, string then)
        {
            if (Find(first) is not { } a || Find(then) is not { } b)
                return "Engine stages can't be linked";
            if (a == b)
                return "A group can't run after itself";
            if (a.Flow != b.Flow)
                return $"{Label(DispatchFlow.BeforePhysics)} always runs before {Label(DispatchFlow.AfterPhysics)}";
            if (b.After.Contains(first))
                return "Already linked";
            return RunsBefore(then, first) ? $"Would close a circle: {then} already runs before {first}" : null;
        }

        public string? Create(string name, DispatchFlow flow, float? x = null, float? y = null)
        {
            if (NameProblem(name) is { } problem)
                return problem;
            DispatchProjectGroup[] around = Groups.Where(g => g.Flow == flow).ToArray();
            Groups.Add(new DispatchProjectGroup
            {
                Name = name,
                Flow = flow,
                X = x ?? (around.Length == 0 ? FirstX : around.Max(g => g.X) + ColumnStep),
                Y = y ?? FirstY,
            });
            return null;
        }

        public string? Rename(string group, string name)
        {
            if (group == name)
                return null;
            if (Find(group) is not { IsDefault: false } found)
                return $"{group} can't be renamed";
            if (NameProblem(name, group) is { } problem)
                return problem;
            found.Name = name;
            foreach (DispatchProjectGroup other in Groups)
                for (int i = 0; i < other.After.Count; i++)
                    if (other.After[i] == group)
                        other.After[i] = name;
            return null;
        }

        public string? Remove(string group)
        {
            if (Find(group) is not { IsDefault: false } found)
                return $"{group} can't be removed";
            Groups.Remove(found);
            foreach (DispatchProjectGroup other in Groups)
                other.After.Remove(group);
            return null;
        }

        public string? Link(string first, string then)
        {
            if (LinkProblem(first, then) is { } problem)
                return problem;
            Find(then)!.After.Add(first);
            return null;
        }

        public bool Unlink(string first, string then) => Find(then)?.After.Remove(first) == true;

        // Links stay inside a flow, so the group loses its links.
        public string? SetFlow(string group, DispatchFlow flow)
        {
            if (Find(group) is not { IsDefault: false } found)
                return $"{group} always runs in {Label(DispatchFlow.BeforePhysics)}";
            if (found.Flow == flow)
                return null;
            found.After.Clear();
            foreach (DispatchProjectGroup other in Groups)
                other.After.Remove(group);
            float x = Groups.Where(g => g.Flow == flow).Select(g => g.X + ColumnStep).DefaultIfEmpty(FirstX).Max();
            (found.Flow, found.X, found.Y) = (flow, x, FirstY);
            return null;
        }

        // Rows by how many groups run before one, each group under the first it runs after where there is room.
        public void Arrange()
        {
            foreach (IGrouping<DispatchFlow, DispatchProjectGroup> flow in InOrder().GroupBy(g => g.Flow))
            {
                Dictionary<string, (int Row, int Column)> places = new(StringComparer.Ordinal);
                HashSet<(int, int)> taken = new();
                foreach (DispatchProjectGroup group in flow)
                {
                    (int Row, int Column)[] before = group.After.Where(places.ContainsKey).Select(a => places[a]).ToArray();
                    int row = before.Length == 0 ? 0 : before.Max(b => b.Row) + 1;
                    int column = before.Length == 0 ? 0 : before.Min(b => b.Column);
                    while (!taken.Add((row, column)))
                        column++;
                    places[group.Name] = (row, column);
                    (group.X, group.Y) = (FirstX + column * ColumnStep, FirstY + row * RowStep);
                }
            }
        }

        // Why the engine can't use these groups (a file edited by hand), or null.
        public string? Problem()
        {
            foreach (DispatchProjectGroup group in Groups)
            {
                if (NameProblem(group.Name, group.Name) is { } name)
                    return $"\"{group.Name}\": {name}";
                if (Groups.Count(g => string.Equals(g.Name, group.Name, StringComparison.OrdinalIgnoreCase)) > 1)
                    return $"Two groups are named {group.Name}";
                foreach (string after in group.After)
                {
                    if (Find(after) is not { } first)
                        return $"{group.Name} runs after {after}, which doesn't exist";
                    if (first.Flow != group.Flow)
                        return $"{group.Name} and {after} are in different flows";
                }
                if (RunsBefore(group.Name, group.Name))
                    return $"{group.Name} runs after itself through its links";
            }
            return null;
        }

        // What the engine takes (DispatchGraph.SetGroups).
        public List<DispatchGroupSetting> ToEngine() => Groups.Select(g => new DispatchGroupSetting(g.Name, g.Flow, g.After.ToArray(),
            (g.Parallel ? DispatchGroupFlags.Parallel : DispatchGroupFlags.None) | (g.Enabled ? DispatchGroupFlags.None : DispatchGroupFlags.Off))).ToList();

        public static DispatchProjectSettings FromJSON(JsonObject root)
        {
            DispatchProjectSettings settings = new();
            foreach (DispatchFlow flow in (ReadOnlySpan<DispatchFlow>)[DispatchFlow.BeforePhysics, DispatchFlow.AfterPhysics])
            {
                if (root[KeyOf(flow)] is not JsonArray entries)
                    continue;
                foreach (JsonObject entry in entries.OfType<JsonObject>())
                {
                    if (Text(entry["Name"]) is not { Length: > 0 } name)
                        continue;
                    DispatchProjectGroup group;
                    if (name == Dispatch.DefaultGroup)
                    {
                        group = settings.Groups.Find(g => g.IsDefault)!;
                        settings.Groups.Remove(group);
                    }
                    else
                        group = new DispatchProjectGroup { Name = name, Flow = flow, Parallel = Flag(entry["Parallel"], false), Enabled = Flag(entry["Enabled"], true) };
                    settings.Groups.Add(group);
                    if (entry["After"] is JsonArray after)
                        foreach (JsonNode? first in after)
                            if (Text(first) is { Length: > 0 } link && !group.After.Contains(link))
                                group.After.Add(link);
                    if (entry["At"] is JsonArray { Count: 2 } at && Number(at[0]) is { } x && Number(at[1]) is { } y)
                        (group.X, group.Y) = (x, y);
                    if (!group.IsDefault && Text(entry["Icon"]) is { Length: > 0 } icon)
                        group.Icon = new EditorIcon(icon, Text(entry["IconColor"]) is { Length: > 0 } color ? color : null);
                }
            }
            return settings;
        }

        public void WriteTo(JsonObject root) => Write(root, true);

        public JsonObject ToConfigTable()
        {
            JsonObject table = new();
            Write(table, false);
            return table;
        }

        private void Write(JsonObject root, bool forEditor)
        {
            foreach (DispatchFlow flow in (ReadOnlySpan<DispatchFlow>)[DispatchFlow.BeforePhysics, DispatchFlow.AfterPhysics])
            {
                JsonArray entries = new();
                foreach (DispatchProjectGroup group in Groups.Where(g => g.Flow == flow))
                {
                    JsonObject entry = new() { ["Name"] = group.Name };
                    if (group.After.Count > 0)
                        entry["After"] = new JsonArray(group.After.Select(a => (JsonNode?)a).ToArray());
                    if (group.Parallel)
                        entry["Parallel"] = true;
                    if (!group.Enabled)
                        entry["Enabled"] = false;
                    if (forEditor)
                        entry["At"] = new JsonArray(group.X, group.Y);
                    if (forEditor && group.Icon is { } icon)
                    {
                        entry["Icon"] = icon.Name;
                        if (icon.Color is not null)
                            entry["IconColor"] = icon.Color;
                    }
                    entries.Add((JsonNode)entry);
                }
                root[KeyOf(flow)] = entries;
            }
        }

        private static string KeyOf(DispatchFlow flow) => flow == DispatchFlow.BeforePhysics ? BeforePhysicsKey : AfterPhysicsKey;
        private static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? text) ? text : null;
        private static bool Flag(JsonNode? node, bool otherwise) => node is JsonValue v && v.TryGetValue(out bool on) ? on : otherwise;
        private static float? Number(JsonNode? node) => node is JsonValue v && v.TryGetValue(out float number) && float.IsFinite(number) ? number : null;
    }
}
