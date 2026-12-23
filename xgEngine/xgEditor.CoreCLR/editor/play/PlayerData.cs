// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // What a game needs from the editor before it runs without it: Play Standalone and Build Game share it.
    internal static class PlayerData
    {
        // Writes GameSettings.xgs and builds the Start Scene, so the player reads current data. Returns false without a
        // scene to start with.
        public static bool Prepare()
        {
            GameSettingsData? settings = GameSettingsBuilder.Write();
            if (settings is null || ProjectService.Assets is not { } assets)
                return false;
            if (settings.StartScene.Length == 0)
            {
                Debug.LogWarning("[Play] No Start Scene (Project Settings > Game); the standalone starts with an empty world");
                return false;
            }
            if (assets.PathOf(settings.StartScene) is not { } path || !SceneAsset.IsScene(path))
            {
                Debug.LogWarning($"[Play] The Start Scene {settings.StartScene} is missing (Project Settings > Game)");
                return false;
            }
            if (SceneManager.Scenes.FirstOrDefault(s => s.Guid == settings.StartScene) is { IsDirty: true })
                Debug.LogWarning($"[Play] {path} has unsaved changes; the standalone plays the saved version");
            assets.RequestBuild(path);
            assets.BuildAll();
            if (assets.Pipeline.FindFile(settings.StartScene, SceneDataAssets.ProcessedExtension) is not null)
                return true;
            Debug.LogError($"[Play] {path} didn't build; the standalone starts with an empty world");
            return false;
        }

        // Games draw with the renderer the editor runs with.
        public static string Renderer => ScriptRuntime.RendererModule;

        // An EngineConfig value of the default gameconfig.json next to xge.exe; empty without one, as the engine reads it.
        public static string EngineDefault(string key)
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty) ?? string.Empty, "gameconfig.json");
                if (File.Exists(path) && JsonNode.Parse(File.ReadAllText(path))?["EngineConfig"]?[key] is JsonNode value)
                    return value.GetValue<string>();
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException)
            {
            }
            return string.Empty;
        }
    }
}
