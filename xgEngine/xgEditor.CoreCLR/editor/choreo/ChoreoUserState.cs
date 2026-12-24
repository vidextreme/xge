// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What this user keeps for a Choreo Graph: breakpoints, the Watch list and where each page was looked at.
    public sealed class ChoreoUserGraph
    {
        public readonly List<(string Node, bool On)> Breakpoints = new();
        public readonly List<(string Node, string Value)> Watch = new();
        public readonly Dictionary<string, (Vector2 Pan, float Zoom)> Views = new();
        public string Page = string.Empty;
    }

    // UserSettings/ChoreoGraphs.json: per graph GUID, and how the panel shows graphs.
    public static class ChoreoUserState
    {
        private static readonly Dictionary<string, ChoreoUserGraph> _graphs = new();
        private static string _loaded = string.Empty;
        private static bool _dirty;
        private static long _dirtyAt;

        public static float NotesFrom { get; private set; } = 0.5f;
        public static bool Minimap { get; private set; } = true;

        private static string? File => ProjectService.Current is { } project ? System.IO.Path.Combine(project.Root, "UserSettings", "ChoreoGraphs.json") : null;

        public static ChoreoUserGraph Of(string guid)
        {
            Load();
            if (!_graphs.TryGetValue(guid, out ChoreoUserGraph? graph))
                _graphs[guid] = graph = new ChoreoUserGraph();
            return graph;
        }

        // The breakpoints that are on, by graph.
        public static IEnumerable<(string Guid, string[] Nodes)> Breakpoints()
        {
            Load();
            foreach ((string guid, ChoreoUserGraph graph) in _graphs)
                if (graph.Breakpoints.Exists(b => b.On))
                    yield return (guid, graph.Breakpoints.Where(b => b.On).Select(b => b.Node).ToArray());
        }

        public static void SetNotesFrom(float zoom)
        {
            NotesFrom = zoom;
            Changed();
        }

        public static void SetMinimap(bool on)
        {
            Minimap = on;
            Changed();
        }

        public static void Changed()
        {
            _dirty = true;
            _dirtyAt = Environment.TickCount64;
        }

        // Writes a little after the last change; now = at once (shutdown).
        public static void Update(bool now = false)
        {
            if (!_dirty || !now && Environment.TickCount64 - _dirtyAt < 1000 || File is not { } file)
                return;
            _dirty = false;
            JsonObject graphs = new();
            foreach ((string guid, ChoreoUserGraph graph) in _graphs.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                if (guid.Length == 0 || graph.Breakpoints.Count == 0 && graph.Watch.Count == 0 && graph.Views.Count == 0)
                    continue;
                graphs[guid] = new JsonObject
                {
                    ["page"] = graph.Page,
                    ["breakpoints"] = new JsonArray(graph.Breakpoints.Select(b => (JsonNode)new JsonObject { ["node"] = b.Node, ["on"] = b.On }).ToArray()),
                    ["watch"] = new JsonArray(graph.Watch.Select(w => (JsonNode)new JsonObject { ["node"] = w.Node, ["value"] = w.Value }).ToArray()),
                    ["views"] = new JsonObject(graph.Views.OrderBy(v => v.Key, StringComparer.Ordinal).Select(v => KeyValuePair.Create(v.Key,
                        (JsonNode?)new JsonArray(JSONNumber.Write(MathF.Round(v.Value.Pan.x)), JSONNumber.Write(MathF.Round(v.Value.Pan.y)), JSONNumber.Write(v.Value.Zoom))))),
                };
            }
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                JSONFile.WriteText(file, new JsonObject { ["notesFrom"] = JSONNumber.Write(NotesFrom), ["minimap"] = Minimap, ["graphs"] = graphs }.ToJsonString(JSONFile.Options) + "\r\n");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Choreo] Could not save {file}: {e.Message}");
            }
        }

        private static void Load()
        {
            if (File is not { } file || _loaded == file)
                return;
            _loaded = file;
            _graphs.Clear();
            try
            {
                if (!System.IO.File.Exists(file) || JsonNode.Parse(System.IO.File.ReadAllText(file)) is not JsonObject json)
                    return;
                NotesFrom = json["notesFrom"] is JsonValue from ? JSONNumber.ReadSingle(from) : 0.5f;
                Minimap = json["minimap"]?.GetValue<bool>() ?? true;
                foreach ((string guid, JsonNode? saved) in json["graphs"] as JsonObject ?? new JsonObject())
                {
                    ChoreoUserGraph graph = _graphs[guid] = new ChoreoUserGraph { Page = saved?["page"]?.GetValue<string>() ?? string.Empty };
                    foreach (JsonNode? point in saved?["breakpoints"] as JsonArray ?? new JsonArray())
                        graph.Breakpoints.Add((point!["node"]!.GetValue<string>(), point["on"]!.GetValue<bool>()));
                    foreach (JsonNode? watch in saved?["watch"] as JsonArray ?? new JsonArray())
                        graph.Watch.Add((watch!["node"]!.GetValue<string>(), watch["value"]!.GetValue<string>()));
                    foreach ((string page, JsonNode? view) in saved?["views"] as JsonObject ?? new JsonObject())
                        if (view is JsonArray { Count: 3 } numbers)
                            graph.Views[page] = (new Vector2(JSONNumber.ReadSingle(numbers[0]!.AsValue()), JSONNumber.ReadSingle(numbers[1]!.AsValue())), JSONNumber.ReadSingle(numbers[2]!.AsValue()));
                }
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or NullReferenceException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Choreo] {file} can't be read: {e.Message}");
            }
        }
    }
}
