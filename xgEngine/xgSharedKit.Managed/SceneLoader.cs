// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;

namespace xg
{
    // A scene SceneLoader loaded: its asset and the actors it made (some may have been destroyed since).
    public sealed class LoadedScene
    {
        internal LoadedScene(ResourceGUID scene, uint id)
        {
            Scene = scene;
            Id = id;
        }

        public ResourceGUID Scene { get; }
        public IReadOnlyList<Actor> Actors { get; internal set; } = Array.Empty<Actor>();
        // False while LoadAsync still works on it.
        public bool IsLoaded { get; internal set; }

        internal uint Id { get; }
        internal Operation? Loading { get; set; }
    }

    // Opens built scenes (Library/Data/Scenes/<guid>.xds, or the player's data folder) in the calling module, next to the
    // ones already loaded: creates their actors with their parents, transforms and components, and applies the saved field
    // and data values. The game module opens the Start Scene this way when the player starts (GameScriptHost.Init). A built
    // scene is a Prefab with several roots, spawned through the same path. The pipeline and mood of its Scene Settings
    // compete with those of the other scenes (Moods.SetScenes), and so does its Dispatch Graph (DispatchGraph.SetScenes). Composition overrides aren't applied yet.
    //
    // Unload takes a scene's actors away again. It knows only scenes this module loaded: in play mode the scenes open in
    // the editor aren't among them.
    public static class SceneLoader
    {
        public const string Extension = "xds";
        public const int LayoutVersion = Prefab.LayoutVersion;

        private static readonly List<LoadedScene> _scenes = new();

        // The scenes this module loaded or is loading, in the order they were requested.
        public static IReadOnlyList<LoadedScene> Scenes => _scenes;

        public static bool IsLoaded(ResourceGUID scene) => _scenes.Any(s => s.IsLoaded && s.Scene.Equals(scene));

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
            LoadedScene loaded = new(scene, Moods.ReserveScene());
            _scenes.Add(loaded);
            int components = actors!.Sum(a => (a?["components"] as JsonArray)?.Count ?? 0);
            Actor[] made = Array.Empty<Actor>();
            if (prefab.ActorCount > 0)
                prefab.SpawnAll(null, out made);
            Finish(loaded, made, Prefab.ReadSceneSettings(bytes), Prefab.ReadSceneGraph(bytes));
            Debug.Log($"[Scenes] Loaded {scene}: {prefab.ActorCount} actor(s), {components} component(s)");
            if (prefab.MissingCount > 0)
                Debug.LogError($"[Scenes] Scene {scene}: {prefab.MissingCount} component(s) or field(s) couldn't be restored; see the messages above");
            if (skippedOverrides > 0)
                Debug.LogWarning($"[Scenes] Scene {scene}: {skippedOverrides} Composition Actor override(s) not applied (not supported at runtime yet)");
            return true;
        }

        // Reads and parses the scene on a worker, then spawns its actors over several frames (Prefab.SpawnAllAsync: inside
        // the game update, roots inactive until everything exists). Its settings count from then on, but in the order the
        // loads were requested. The result is the scene's root actors.
        public static Operation<List<Actor>> LoadAsync(ResourceGUID scene)
        {
            ScriptThread.CheckMain("SceneLoader.LoadAsync");
            Operation<Prefab> read = new();
            SceneRenderSettings settings = default;
            DispatchSceneGraph graph = default;
            LoadedScene loaded = new(scene, Moods.ReserveScene());
            _scenes.Add(loaded);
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
                        graph = Prefab.ReadSceneGraph(bytes);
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
                        read.Succeed(prefab);
                        return;
                    }
                    Debug.LogError("[Scenes] " + error);
                    read.Fail(error!);
                }, JobQueue.Main);
            });
            Operation<List<Actor>> operation = Prefab.Chain(read, prefab => prefab.SpawnAllAsync(null, made => Finish(loaded, made, settings, graph)));
            loaded.Loading = operation;
            operation.Completed += done =>
            {
                loaded.Loading = null;
                if (done.Status == OperationStatus.Succeeded)
                    Debug.Log($"[Scenes] Loaded {scene} (async): {((Operation<List<Actor>>)done).Result!.Count} root(s)");
                else if (!loaded.IsLoaded)
                    _scenes.Remove(loaded);
            };
            return operation;
        }

        // Destroys the actors of a scene, wherever they were moved since, with everything under them, and drops its
        // settings: when they were in use, the look fades to the next scene's over the Blend Duration of this one. A scene
        // that is still loading is canceled. Of a scene loaded twice it takes the later one. False when it isn't loaded.
        public static bool Unload(ResourceGUID scene)
        {
            if (_scenes.LastOrDefault(s => s.Scene.Equals(scene)) is { } loaded)
                return Unload(loaded);
            Debug.LogWarning($"[Scenes] Scene {scene} wasn't loaded by this module's SceneLoader, so it can't unload it");
            return false;
        }

        public static bool Unload(LoadedScene scene)
        {
            ScriptThread.CheckMain("SceneLoader.Unload");
            if (!_scenes.Remove(scene))
                return false;
            if (!scene.IsLoaded)
            {
                scene.Loading?.Cancel();
                return true;
            }
            Moods.RemoveScene(scene.Id);
            DispatchGraph.RemoveScene(scene.Id);
            int destroyed = 0;
            foreach (Actor actor in scene.Actors)
                if (actor.IsValid)
                {
                    actor.Destroy();
                    destroyed++;
                }
            scene.IsLoaded = false;
            scene.Actors = Array.Empty<Actor>();
            Debug.Log($"[Scenes] Unloaded {scene.Scene}: {destroyed} actor(s) destroyed with their children");
            return true;
        }

        private static void Finish(LoadedScene scene, Actor[] actors, SceneRenderSettings settings, DispatchSceneGraph graph)
        {
            scene.Actors = actors;
            scene.IsLoaded = true;
            settings.Id = graph.Scene = scene.Id;
            Moods.AddScene(settings);
            DispatchGraph.AddScene(graph);
        }
    }
}
