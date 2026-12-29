// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Applies the open project's ProjectSettings/Navigation.json to the engine: re-read at most once a second, only when the
    // file's write time changed (or after the Navigation settings page applies).
    internal static class NavigationRuntime
    {
        public const string Missing = "No navigation module is set in the engine config, so nothing can be baked and paths are not found.";

        private static string _path = string.Empty;
        private static DateTime _stamp;
        private static long _lastCheck;

        public static void Reload() => _stamp = default;

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string path = NavigationProjectSettings.PathIn(assets.Index.ProjectRoot);
            long now = Environment.TickCount64;
            if (path == _path && _stamp != default && now - _lastCheck < 1000)
                return;
            _lastCheck = now;
            DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue.AddTicks(1);
            if (path == _path && stamp == _stamp)
                return;
            _path = path;
            _stamp = stamp;
            NavigationProjectSettings.Active = NavigationProjectSettings.FromJSON(Read(path));
            Apply(NavigationProjectSettings.Active);
        }

        private static void Apply(NavigationProjectSettings settings)
        {
            NavigationSettings native = Navigation.GetSettings();
            int count = Math.Min(settings.AgentTypes.Count, NavigationProjectSettings.MaxAgentTypes);
            native.AgentTypeCount = (uint)count;
            for (int i = 0; i < count; i++)
            {
                NavAgentTypeSettings type = settings.AgentTypes[i];
                Unsafe.Add(ref native.AgentTypes0, i) = new NavigationAgentType { ID = (uint)type.Id, Radius = type.Radius, Height = type.Height, StepHeight = type.StepHeight, MaxSlope = type.MaxSlope };
            }
            uint[] colors = Enumerable.Repeat(0x8f6fd8u, NavigationProjectSettings.MaxAreas).ToArray();
            for (int i = 0; i < NavigationProjectSettings.MaxAreas; i++)
            {
                NavAreaSettings? area = settings.Area((uint)i);
                Unsafe.Add(ref native.AreaCosts0, i) = area?.Cost ?? 1.0f;
                if (area is not null && NavigationProjectSettings.TryColor(area.Color, out uint rgb))
                    colors[i] = rgb;
            }
            Navigation.ApplySettings(native);
            NavigationGizmos.AreaColors = colors;
            NavigationGizmos.LinkBroken = id => NavLinkEditor.State(id, out _) == false;
            Debug.Log($"[Navigation] Project settings: {count} agent type(s), {settings.Areas.Count} area(s)");
        }

        private static JsonObject? Read(string path)
        {
            try
            {
                return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Navigation] Can't read {path}: {e.Message}");
                return null;
            }
        }
    }
}
