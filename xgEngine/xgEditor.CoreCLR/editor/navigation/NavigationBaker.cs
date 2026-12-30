// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Bakes Nav Surfaces and keeps the result: the navmesh is written next to its scene as "<Scene>/<Scene> Navmesh.xcn",
    // imported, and then set on the surface. A scene that was never saved keeps it in memory until it is.
    internal static class NavigationBaker
    {
        private const string Asset = "{0} Navmesh";

        private sealed class Bake
        {
            public required ActorID Actor;
            public required uint Navmesh;
            public BackgroundTask? Task;
            public bool Baked;
            public string? Path;
            public bool Canceled;
        }

        private static readonly List<Bake> _bakes = new();
        private static readonly Dictionary<ulong, (long Checked, uint Version, string? Problem)> _checks = new();

        public static bool IsBaking(ActorID actor) => _bakes.Any(b => b.Actor.Value == actor.Value && !b.Baked);
        public static bool IsAnyBaking => _bakes.Any(b => !b.Baked);

        // Every bake has ended, and its file is set on its surface.
        public static bool IsIdle => _bakes.Count == 0;

        // Why nothing can be baked, or null.
        public static string? Blocked => !Navigation.IsAvailable ? NavigationRuntime.Missing : PlayMode.IsActive ? "Stop playing to bake." : null;

        // The Nav Surfaces of the open scenes.
        public static IEnumerable<ActorID> Surfaces()
        {
            List<ActorID> found = new();
            ComponentData.AllActive<NavSurfaceData>(out ReadOnlySpan<ActorID> owners);
            foreach (ActorID owner in owners)
                if (SceneManager.SceneOfTree(owner) is not null)
                    found.Add(owner);
            return found;
        }

        public static bool Start(ActorID actor)
        {
            if (Blocked is { } blocked)
            {
                Debug.LogWarning($"[Navigation] {blocked}");
                return false;
            }
            if (!ComponentData.TryGet(actor, out NavSurfaceData data))
                return false;
            if (NavigationProjectSettings.Active.AgentType(data.AgentType) is null)
            {
                Debug.LogWarning($"[Navigation] {ActorTree.GetName(actor)}: its agent type was removed. Pick another one.");
                return false;
            }
            if (!Navigation.BakeSurface(actor))
            {
                Debug.LogWarning($"[Navigation] {ActorTree.GetName(actor)} can't be baked; the Console says why");
                return false;
            }
            End(_bakes.FirstOrDefault(b => b.Actor.Value == actor.Value));
            Bake bake = new() { Actor = actor, Navmesh = Navigation.SurfaceNavmesh(actor) };
            bake.Task = BackgroundTasks.Add($"Bake {ActorTree.GetName(actor)}", Icon.SceneGrid, () => bake.Canceled = true, "Baking");
            bake.Task.Start();
            _bakes.Add(bake);
            _checks.Remove(actor.Value);
            return true;
        }

        // Takes the navmesh off the surface. Its file stays.
        public static void Clear(ActorID actor)
        {
            End(_bakes.FirstOrDefault(b => b.Actor.Value == actor.Value));
            if (!ComponentData.Has<NavSurfaceData>(actor))
                return;
            ComponentData.Get<NavSurfaceData>(actor).Navmesh = default;
            Navigation.ClearSurface(actor);
            _checks.Remove(actor.Value);
            SceneManager.Touch(SceneManager.SceneOfTree(actor));
        }

        public static void Update()
        {
            foreach (Bake bake in _bakes.ToArray())
            {
                if (bake.Canceled && !bake.Baked)
                    Navigation.CancelBake(bake.Navmesh);
                if (bake.Canceled || !ComponentData.Has<NavSurfaceData>(bake.Actor))
                    End(bake);
                else if (!bake.Baked)
                    Follow(bake);
                else if (bake.Path is null)
                    Save(bake);
                else
                    Assign(bake);
            }
        }

        private static void Follow(Bake bake)
        {
            NavmeshInfo info = Navigation.GetInfo(bake.Navmesh);
            if (info.State == NavmeshState.Baking)
            {
                bake.Task?.Report(info.TilesTotal > 0 ? info.TilesDone / (float)info.TilesTotal : -1.0f, $"{info.TilesDone} of {info.TilesTotal} tiles");
                return;
            }
            if (info.State != NavmeshState.Ready)
            {
                Debug.LogWarning($"[Navigation] {ActorTree.GetName(bake.Actor)} wasn't baked");
                End(bake);
                return;
            }
            Complete(bake);
            bake.Baked = true;
            string missing = info.MissingCollisions > 0 ? $"; {info.MissingCollisions} Collider Mesh(es) left out, their collision isn't built" : string.Empty;
            Debug.Log(FormattableString.Invariant($"[Navigation] Baked {ActorTree.GetName(bake.Actor)}: {info.TileCount} tile(s), {info.PolygonCount} polygons from {info.ColliderCount} collider(s) in {info.BakeMs:0} ms{missing}"));
            if (info.PolygonCount == 0)
                Debug.LogWarning($"[Navigation] {ActorTree.GetName(bake.Actor)}: no collider has ground that this agent type can stand on. Only colliders that don't move count");
            if (SceneManager.SceneOfTree(bake.Actor) is { Path: null })
                Debug.LogWarning("[Navigation] Save the scene to keep its navmesh");
        }

        private static void Save(Bake bake)
        {
            if (ProjectService.Assets is not { } assets || SceneManager.SceneOfTree(bake.Actor) is not { Path: { } scene })
                return;
            byte[] bytes = Navigation.SaveSurface(bake.Actor);
            if (bytes.Length == 0)
            {
                End(bake);
                return;
            }
            string path = Target(assets, bake.Actor, scene);
            if (assets.WriteBlocked(path) is { } blocked)
            {
                Debug.LogWarning($"[Navigation] {blocked}");
                End(bake);
                return;
            }
            string full = assets.FullPath(path), temp = full + ".bake~";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, full, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Navigation] Can't write {path}: {e.Message}");
                End(bake);
                return;
            }
            bake.Path = path;
            assets.RequestBuild(path);
        }

        // The surface's own file, or a new one next to its scene.
        private static string Target(AssetDatabase assets, ActorID actor, string scene)
        {
            string own = ComponentData.Get<NavSurfaceData>(actor).Navmesh.ToString();
            HashSet<string> taken = new(StringComparer.OrdinalIgnoreCase);
            foreach (ActorID other in Surfaces())
                if (other.Value != actor.Value && assets.PathOf(ComponentData.Get<NavSurfaceData>(other).Navmesh.ToString()) is { } used)
                    taken.Add(used);
            foreach (Bake other in _bakes)
                if (other.Actor.Value != actor.Value && other.Path is { } writing)
                    taken.Add(writing);
            string name = Path.GetFileNameWithoutExtension(scene), folder = $"{Path.GetDirectoryName(scene)?.Replace('\\', '/')}/{name}";
            if (assets.PathOf(own) is { } current && NavmeshAssets.IsNavmesh(current) && !taken.Contains(current) && current.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                return current;
            string stem = string.Format(Asset, name), path = $"{folder}/{stem}{NavmeshAssets.Extension}";
            for (int i = 2; taken.Contains(path) || File.Exists(assets.FullPath(path)); i++)
                path = $"{folder}/{stem} {i}{NavmeshAssets.Extension}";
            return path;
        }

        private static void Assign(Bake bake)
        {
            if (ProjectService.Assets is not { } assets || assets.IsBuilding(bake.Path!))
                return;
            if (assets.GuidOf(bake.Path!) is not { } guid || assets.Pipeline.FindFile(guid, NavmeshAssets.ProcessedExtension) is null)
            {
                if (assets.LastBuildOf(bake.Path!) is { Status: AssetBuildStatus.Failed or AssetBuildStatus.PreviouslyFailed } failed)
                {
                    Debug.LogError($"[Navigation] {bake.Path} wasn't imported: {failed.Error}");
                    End(bake);
                }
                return;
            }
            AssetReference navmesh = AssetReference.FromText(guid);
            ref NavSurfaceData data = ref ComponentData.Get<NavSurfaceData>(bake.Actor);
            if (data.Navmesh.ToString() != guid)
            {
                data.Navmesh = navmesh;
                SceneManager.Touch(SceneManager.SceneOfTree(bake.Actor));
            }
            Debug.Log($"[Navigation] Saved {bake.Path}");
            End(bake);
        }

        private static void Complete(Bake bake)
        {
            if (bake.Task is { } task)
                BackgroundTasks.Complete(task);
            bake.Task = null;
        }

        private static void End(Bake? bake)
        {
            if (bake is null)
                return;
            Complete(bake);
            _bakes.Remove(bake);
        }

        // Why the surface's navmesh is out of date, or null. Compared with the scene about once a second.
        public static string? OutOfDate(ActorID actor)
        {
            uint version = Navigation.GetVersion(Navigation.SurfaceNavmesh(actor));
            long now = Environment.TickCount64;
            if (_checks.TryGetValue(actor.Value, out var last) && last.Version == version && now - last.Checked < 1000)
                return last.Problem;
            string? problem = PlayMode.IsActive ? last.Problem : Compare(actor);
            _checks[actor.Value] = (now, version, problem);
            return problem;
        }

        private static string? Compare(ActorID actor)
        {
            if (!Navigation.GetInputs(actor, out NavigationInputs now, out NavigationInputs baked))
                return null;
            return now.Surface != baked.Surface ? "The surface's settings changed."
                : now.AgentType != baked.AgentType ? $"The {NavigationProjectSettings.Active.AgentTypeName(ComponentData.Get<NavSurfaceData>(actor).AgentType)} agent type changed."
                : now.Colliders != baked.Colliders ? "Colliders moved."
                : now.Areas != baked.Areas ? "A Nav Area changed."
                : now.Links != baked.Links ? "A Nav Link changed." : null;
        }
    }
}
