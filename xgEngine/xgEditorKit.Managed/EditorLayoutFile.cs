// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // The editor's remembered UI (UserSettings/EditorLayout.json): the main window rect and its maximized/fullscreen
    // state, the panel tools (type, instance, open, their own state) and ImGui's layout text (docking, floating windows)
    // as lines. Pure: the editor's EditorLayout reads and applies it.
    public sealed class EditorLayoutFile
    {
        public const int Version = 1;

        public readonly record struct WindowState(int X, int Y, int Width, int Height, bool Maximized, bool Fullscreen);
        public readonly record struct Area(int X, int Y, int Width, int Height);

        public sealed class PanelEntry
        {
            public string Type = string.Empty;
            public int Instance;
            public bool Open = true;
            public JsonObject? State;
        }

        public WindowState? Window;
        public readonly List<PanelEntry> Panels = new();
        public string ImGuiText = string.Empty;

        public PanelEntry? Find(string type, int instance) => Panels.FirstOrDefault(p => p.Type == type && p.Instance == instance);

        public static EditorLayoutFile Parse(string json)
        {
            EditorLayoutFile layout = new();
            if (JsonNode.Parse(json) is not JsonObject root)
                return layout;
            if (root["window"] is JsonObject window)
                layout.Window = new WindowState(Int(window, "x"), Int(window, "y"), Int(window, "width"), Int(window, "height"),
                    Bool(window, "maximized"), Bool(window, "fullscreen"));
            if (root["panels"] is JsonArray panels)
                foreach (JsonNode? node in panels)
                    if (node is JsonObject panel && panel["type"] is JsonValue type && type.TryGetValue(out string? name) && !string.IsNullOrEmpty(name))
                        layout.Panels.Add(new PanelEntry
                        {
                            Type = name,
                            Instance = Int(panel, "instance"),
                            Open = !panel.ContainsKey("open") || Bool(panel, "open"),
                            State = panel["state"]?.DeepClone() as JsonObject,
                        });
            if (root["imgui"] is JsonArray lines)
                layout.ImGuiText = string.Join("\n", lines.Select(l => l is JsonValue v && v.TryGetValue(out string? s) ? s : string.Empty)) + "\n";
            return layout;
        }

        public string ToJSON()
        {
            JsonObject root = new() { ["version"] = Version };
            if (Window is WindowState w)
                root["window"] = new JsonObject
                {
                    ["x"] = w.X, ["y"] = w.Y, ["width"] = w.Width, ["height"] = w.Height, ["maximized"] = w.Maximized, ["fullscreen"] = w.Fullscreen,
                };
            JsonArray panels = new();
            foreach (PanelEntry panel in Panels)
            {
                JsonObject item = new() { ["type"] = panel.Type, ["instance"] = panel.Instance, ["open"] = panel.Open };
                if (panel.State is { Count: > 0 })
                    item["state"] = panel.State.DeepClone();
                panels.Add(item);
            }
            root["panels"] = panels;
            JsonArray lines = new();
            foreach (string line in ImGuiText.Replace("\r\n", "\n").TrimEnd('\n').Split('\n'))
                if (ImGuiText.Length > 0)
                    lines.Add(line);
            root["imgui"] = lines;
            return root.ToJsonString(JSONFile.Options) + "\r\n";
        }

        // Keeps a window rect on screen: when its title strip (the top 32 px) doesn't overlap any display's work area by at
        // least 64 x 24 px, it's centred on the first display at its size (shrunk to fit). No displays = unchanged.
        public static WindowState Clamp(WindowState window, IReadOnlyList<Area> workAreas)
        {
            if (workAreas.Count == 0)
                return window;
            foreach (Area area in workAreas)
            {
                int overlapX = Math.Min(window.X + window.Width, area.X + area.Width) - Math.Max(window.X, area.X);
                int overlapY = Math.Min(window.Y + 32, area.Y + area.Height) - Math.Max(window.Y, area.Y);
                if (overlapX >= 64 && overlapY >= 24)
                    return window;
            }
            Area first = workAreas[0];
            int width = Math.Min(window.Width, first.Width);
            int height = Math.Min(window.Height, first.Height);
            return window with { X = first.X + (first.Width - width) / 2, Y = first.Y + (first.Height - height) / 2, Width = width, Height = height };
        }

        private static int Int(JsonObject json, string key) =>
            json[key] is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : 0;

        private static bool Bool(JsonObject json, string key) =>
            json[key] is JsonValue value && value.TryGetValue(out bool flag) && flag;
    }

    // A panel tool that remembers its own UI state (folder, filters, camera...) in the editor layout.
    public interface IPersistentPanel
    {
        JsonObject? SaveState();
        void LoadState(JsonObject state);
    }

    // Reading values back from a panel's saved state (missing or mistyped keys give the fallback).
    public static class LayoutState
    {
        public static string Text(JsonObject state, string key, string fallback = "") =>
            state[key] is JsonValue value && value.TryGetValue(out string? text) && text is not null ? text : fallback;

        public static float Number(JsonObject state, string key, float fallback) =>
            state[key] is JsonValue value && value.TryGetValue(out double number) ? (float)number : fallback;

        public static int Integer(JsonObject state, string key, int fallback) =>
            state[key] is JsonValue value && value.TryGetValue(out double number) ? (int)Math.Round(number) : fallback;

        public static bool Flag(JsonObject state, string key, bool fallback) =>
            state[key] is JsonValue value && value.TryGetValue(out bool flag) ? flag : fallback;

        public static IEnumerable<string> Texts(JsonObject state, string key) =>
            state[key] is JsonArray array ? array.OfType<JsonValue>().Select(v => v.TryGetValue(out string? s) ? s : null).OfType<string>() : Enumerable.Empty<string>();

        public static JsonArray Array(IEnumerable<string> values)
        {
            JsonArray array = new();
            foreach (string value in values.Order(StringComparer.Ordinal))
                array.Add(value);
            return array;
        }

        public static TEnum Enum<TEnum>(JsonObject state, string key, TEnum fallback) where TEnum : struct, System.Enum =>
            System.Enum.TryParse(Text(state, key), true, out TEnum parsed) ? parsed : fallback;
    }
}
