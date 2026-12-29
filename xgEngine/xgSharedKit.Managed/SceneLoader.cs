// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg
{
    // Opens a built scene (Library/Data/Scenes/<guid>.xdn, or the player's data folder) in the calling module: creates
    // its actors with their parents, transforms and components, and applies the saved field and data values. The game
    // module opens the Start Scene this way when the player starts (GameScriptHost.Init). A built scene is a Prefab with
    // several roots, spawned through the same path, and its pipeline and mood come into use (Moods.AddScene). Composition
    // overrides aren't applied yet.
    public static class SceneLoader
    {
        public const string Extension = "xdn";
        public const int LayoutVersion = Prefab.LayoutVersion;

        public static bool Load(ResourceGUID scene)
        {
            ScriptThread.CheckMain("SceneLoader.Load");
            byte[]? bytes = Resources.ReadFile(scene, Extension);
            if (bytes is null)
            {
                Debug.LogError($"[Scenes] Scene {scene} isn't built ({scene}.{Extension} is in no data folder)");
                return false;
            }
            if (Prefab.ReadActors(bytes, $"Scene {scene}", out JsonArray? actors, out int skippedOverrides) is string error)
            {
                Debug.LogError("[Scenes] " + error);
                return false;
            }
            Prefab prefab = Prefab.FromJSON(actors!, $"Scene {scene}");
            AddSettings(Prefab.ReadSceneSettings(bytes));
            int components = actors!.Sum(a => (a?["components"] as JsonArray)?.Count ?? 0);
            if (prefab.ActorCount > 0)
                prefab.SpawnAll();
            Debug.Log($"[Scenes] Loaded {scene}: {prefab.ActorCount} actor(s), {components} component(s)");
            if (prefab.MissingCount > 0)
                Debug.LogError($"[Scenes] Scene {scene}: {prefab.MissingCount} component(s) or field(s) couldn't be restored; see the messages above");
            if (skippedOverrides > 0)
                Debug.LogWarning($"[Scenes] Scene {scene}: {skippedOverrides} Composition Actor override(s) not applied (not supported at runtime yet)");
            return true;
        }

        // Reads and parses the scene on a worker, then spawns its actors over several frames (Prefab.SpawnAllAsync: inside
        // the game update, roots inactive until everything exists). The result is the scene's root actors.
        public static Operation<List<Actor>> LoadAsync(ResourceGUID scene)
        {
            ScriptThread.CheckMain("SceneLoader.LoadAsync");
            Operation<Prefab> read = new();
            SceneRenderSettings settings = default;
            Jobs.Schedule(() =>
            {
                string? error;
                Prefab? prefab = null;
                try
                {
                    byte[]? bytes = Resources.ReadFile(scene, Extension);
                    if (bytes is null)
                        error = $"Scene {scene} isn't built ({scene}.{Extension} is in no data folder)";
                    else if ((error = Prefab.ReadActors(bytes, $"Scene {scene}", out JsonArray? actors, out _)) is null)
                    {
                        prefab = Prefab.FromJSON(actors!, $"Scene {scene}");
                        settings = Prefab.ReadSceneSettings(bytes);
                    }
                }
                catch (Exception e)
                {
                    error = $"Scene {scene}: {e.Message}";
                }
                Jobs.Schedule(() =>
                {
                    if (prefab is not null)
                    {
                        AddSettings(settings);
                        read.Succeed(prefab);
                        return;
                    }
                    Debug.LogError("[Scenes] " + error);
                    read.Fail(error!);
                }, JobQueue.Main);
            });
            Operation<List<Actor>> operation = Prefab.Chain(read, prefab => prefab.SpawnAllAsync());
            operation.Completed += done =>
            {
                if (done.Status == OperationStatus.Succeeded)
                    Debug.Log($"[Scenes] Loaded {scene} (async): {((Operation<List<Actor>>)done).Result!.Count} root(s)");
            };
            return operation;
        }

        private static void AddSettings(in SceneRenderSettings settings)
        {
            if (!settings.IsEmpty)
                Moods.AddScene(settings);
        }
    }
}
