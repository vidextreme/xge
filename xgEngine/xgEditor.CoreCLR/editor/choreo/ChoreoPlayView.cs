// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The play of a graph the panel shows: picked from the running and just ended ones, with what it did so far.
    internal sealed class ChoreoPlayView
    {
        internal sealed record Item(int Id, ActorID Actor, string Name, string State, bool Preview, float Time)
        {
            public bool IsOver => State is "finished" or "failed" or "stopped";
            public string Label => $"{(Name.Length > 0 ? Name : "Actor")} #{Id}";
        }

        internal sealed record LogRow(string Kind, float Time, string Node, int Run, string Detail);
        internal sealed record Flow(int Depth, string Node, string State, float Elapsed, string Branch);

        private const int RefreshMs = 50;

        private int _id;
        private bool _picked;
        private string _guid = string.Empty;
        private long _read;
        private JsonObject? _data;

        public List<Item> Plays { get; private set; } = new();
        public List<LogRow> Log { get; } = new();
        public List<Flow> Flows { get; } = new();
        public Item? Shown => Plays.Find(p => p.Id == _id);
        public int Id => _id;
        // Counts what was read, for lists that follow it.
        public int Version { get; private set; }

        public bool IsRunning => Shown is { IsOver: false };
        public bool IsSuspended => _data?["suspended"]?.GetValue<bool>() == true && IsRunning;
        public bool IsMuted => _data?["muted"]?.GetValue<bool>() == true && IsRunning;
        public string? HeldAt => IsRunning ? _data?["held"]?.GetValue<string>() : null;
        public string Label => Shown?.Label ?? "No Play";

        public static List<Item> List(string guid)
        {
            List<Item> plays = new();
            if (guid.Length == 0 || JsonNode.Parse(ChoreoScripts.Plays(guid)) is not JsonArray saved)
                return plays;
            foreach (JsonNode? play in saved)
                plays.Add(new Item(play!["id"]!.GetValue<int>(), new ActorID(play["actor"]!.GetValue<ulong>()), play["name"]!.GetValue<string>(),
                    play["state"]!.GetValue<string>(), play["preview"]!.GetValue<bool>(), (float)play["time"]!.GetValue<double>()));
            return plays;
        }

        // Shows a play. picked: it stays, also when newer ones start.
        public void Show(int id, bool picked)
        {
            if (_id != id)
                Forget();
            _id = id;
            _picked = picked;
            _read = 0;
        }

        public void Clear()
        {
            Forget();
            Plays = new List<Item>();
            _id = 0;
            _picked = false;
            _guid = string.Empty;
        }

        private void Forget()
        {
            _data = null;
            Log.Clear();
            Flows.Clear();
            Version++;
        }

        // Once a frame: the plays of the graph and the state of the one shown.
        public void Update(string guid)
        {
            if (_guid != guid)
            {
                Clear();
                _guid = guid;
            }
            long now = Environment.TickCount64;
            if (now - _read < RefreshMs)
                return;
            _read = now;
            Plays = List(guid);
            Item? shown = Shown;
            if (shown is null || !_picked || shown.IsOver && Plays.Exists(p => !p.IsOver))
            {
                Item? next = Plays.FindLast(p => !p.IsOver && p.Actor == Selection.ActiveActor) ?? Plays.FindLast(p => !p.IsOver) ?? shown ?? Plays.LastOrDefault();
                if (next is not null && next.Id != _id)
                    Show(next.Id, false);
            }
            if (Shown is null)
            {
                if (_data is not null)
                    Forget();
                return;
            }
            if (ChoreoScripts.Snapshot(_id, Log.Count) is not { } text || JsonNode.Parse(text) is not JsonObject data)
                return;
            _data = data;
            foreach (JsonNode? row in data["log"] as JsonArray ?? new JsonArray())
                Log.Add(new LogRow(row![0]!.GetValue<string>(), (float)row[1]!.GetValue<double>(), row[2]?.GetValue<string>() ?? string.Empty, row[3]!.GetValue<int>(), row[4]?.GetValue<string>() ?? string.Empty));
            Flows.Clear();
            foreach (JsonNode? row in data["flows"] as JsonArray ?? new JsonArray())
                Flows.Add(new Flow(row![0]!.GetValue<int>(), row[1]!.GetValue<string>(), row[2]!.GetValue<string>(), (float)row[3]!.GetValue<double>(), row[4]?.GetValue<string>() ?? string.Empty));
            Version++;
        }

        public void Command(string command)
        {
            ChoreoScripts.Command(_id, command);
            _read = 0;
        }

        // ------------------------------------------------------------
        // Values
        // ------------------------------------------------------------

        public JsonObject? Node(string id) => _data?["nodes"]?[id] as JsonObject;
        public string StateOf(string node) => Node(node)?["state"]?.GetValue<string>() ?? string.Empty;
        public (int Count, float Last, string About)? Wire(string id) => _data?["wires"]?[id] is JsonArray wire
            ? (wire[0]!.GetValue<int>(), (float)wire[1]!.GetValue<double>(), wire[2]?.GetValue<string>() ?? string.Empty) : null;
        public string? Slot(string id) => _data?["slots"]?[id]?.GetValue<string>();
        public string? Entry(string id) => _data?["values"]?[id]?.GetValue<string>();

        // The values known of a node, by name; empty when it has not been reached.
        public List<(string Name, string Value)> ValuesOf(string id)
        {
            List<(string, string)> values = new();
            if (Node(id) is not { } node)
                return values;
            foreach (JsonNode? input in node["inputs"] as JsonArray ?? new JsonArray())
                values.Add((input![0]!.GetValue<string>(), input[1]?.GetValue<string>() ?? "None"));
            if (node["progress"]?.GetValue<string>() is { } progress)
                values.Add(("Progress", progress));
            if (node["result"]?.GetValue<string>() is { Length: > 0 } result)
                values.Add((StateOf(id).Length > 0 ? "Last Result" : "Result", result));
            foreach (JsonNode? signal in node["signals"] as JsonArray ?? new JsonArray())
                values.Add((signal![0]!.GetValue<string>(), signal[1]?.GetValue<string>() is { Length: > 0 } about ? about : "sent"));
            return values;
        }
    }
}
