// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // XG_UI_TEST_PREFAB=<step>[,<step>...][|<stage>...]: stages run 120 frames apart from frame 200 (pair with
    // XG_UI_TEST_HIERARCHY_STATE=loadscene:<scene> so the actors exist). Steps:
    //   create:<actor>=<Assets/...xcf>   writes a prefab from the actor (no dialog) and makes it an instance
    //   place:<Assets/...xcf>[@<actor>]   places an instance (beside the actor, else in the active scene) and selects it
    //   set:<actor>=<Type>.<field>=<value> sets a component field (number, bool or text) on any actor
    //   move:<actor>=x;y;z                 sets the local position
    //   add:<parent>=<name>                creates an actor under the parent; remove:<actor> destroys it
    //   apply:<actor> / revert:<actor> / unpack:<actor> / variant:<actor>=<path> on the actor's instance
    //   edit:<Assets/...xcf> opens the Prefab Editor (with XG_UI_TEST_PREFAB_EDIT for its view)
    //   select:<actor>, log (every instance with its overrides), save (the active scene)
    public static class PrefabSmoke
    {
        private static string[]? _stages;
        private static int _frames;

        public static void Update()
        {
            if (_stages is null)
            {
                string? hook = Environment.GetEnvironmentVariable("XG_UI_TEST_PREFAB");
                if (string.IsNullOrEmpty(hook))
                    return;
                _stages = hook.Split('|');
            }
            _frames++;
            if (_frames < 200 || (_frames - 200) % 120 != 0)
                return;
            int stage = (_frames - 200) / 120;
            if (stage >= _stages.Length)
                return;
            foreach (string step in _stages[stage].Split(','))
                Run(step.Trim());
        }

        private static ActorID Find(string name)
        {
            List<ActorID> open = new();
            ActorTree.GetRoots(open);
            List<ActorID> children = new();
            while (open.Count > 0)
            {
                ActorID actor = open[^1];
                open.RemoveAt(open.Count - 1);
                if (ActorTree.GetName(actor) == name)
                    return actor;
                children.Clear();
                ActorTree.GetChildren(actor, children);
                open.AddRange(children);
            }
            Debug.LogWarning($"[Prefabs] Hook: no actor named {name}");
            return ActorID.InvalidID;
        }

        private static void Run(string step)
        {
            int colon = step.IndexOf(':');
            string verb = colon > 0 ? step[..colon] : step;
            string arg = colon > 0 ? step[(colon + 1)..] : string.Empty;
            int eq = arg.IndexOf('=');
            string target = eq > 0 ? arg[..eq] : arg;
            string value = eq > 0 ? arg[(eq + 1)..] : string.Empty;
            switch (verb)
            {
                case "create":
                {
                    ActorID actor = Find(target);
                    if (actor.Value != 0)
                        Debug.Log($"[Prefabs] Hook create {target}: {PrefabCreate.FromActorBlockedReason(actor) ?? PrefabCreate.WriteFromActor(actor, value) ?? "failed"}");
                    break;
                }
                case "place":
                {
                    string[] parts = arg.Split('@');
                    ActorPlace place = parts.Length > 1 && Find(parts[1]) is var beside && beside.Value != 0 ? ActorPlace.Beside(beside) : SceneManager.CurrentPlace();
                    Actor? placed = PrefabInstances.Place(parts[0], place);
                    if (placed is not null)
                        Selection.Set(placed.ID);
                    break;
                }
                case "set":
                {
                    ActorID actor = Find(target);
                    string[] parts = value.Split('=', 2);
                    int dot = parts[0].LastIndexOf('.');
                    if (actor.Value == 0 || parts.Length < 2 || dot < 0)
                        break;
                    string type = parts[0][..dot];
                    string field = parts[0][(dot + 1)..];
                    object? component = SceneManager.ComponentsOf(actor).FirstOrDefault(c => c.GetType().Name == type);
                    FieldInfo? info = component?.GetType().GetField(field, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                    if (component is null || info is null)
                    {
                        Debug.LogWarning($"[Prefabs] Hook: no {type}.{field} on {target}");
                        break;
                    }
                    info.SetValue(component, Convert.ChangeType(parts[1], info.FieldType, CultureInfo.InvariantCulture));
                    Debug.Log($"[Prefabs] Hook set {target} {type}.{field} = {parts[1]}");
                    break;
                }
                case "move":
                {
                    ActorID actor = Find(target);
                    float[] v = value.Split(';', ' ').SelectMany(s => s.Split('/')).Where(s => s.Length > 0).Select(s => float.Parse(s, CultureInfo.InvariantCulture)).ToArray();
                    if (actor.Value != 0 && ActorRegistry.TryGet(actor, out Actor? owned) && v.Length == 3)
                    {
                        Transform transform = owned.Transform is Transform t && t.IsValid ? t : owned.AddTransform();
                        TransformData local = transform.Local;
                        local.PositionX = v[0];
                        local.PositionY = v[1];
                        local.PositionZ = v[2];
                        transform.Local = local;
                    }
                    break;
                }
                case "add":
                {
                    ActorID parent = Find(target);
                    if (parent.Value != 0)
                        SceneManager.CreateActor(value, ActorPlace.Under(parent));
                    break;
                }
                case "remove":
                {
                    ActorID actor = Find(target);
                    if (actor.Value != 0 && ActorRegistry.TryGet(actor, out Actor? owned))
                        owned.Destroy();
                    break;
                }
                case "apply" when PrefabInstances.Of(Find(target)) is { } instance:
                    PrefabInstances.Apply(instance, PrefabInstances.Capture(instance).ToList(), instance.Guid);
                    break;
                case "revert" when PrefabInstances.Of(Find(target)) is { } instance:
                    PrefabInstances.RevertAll(instance);
                    break;
                case "unpack" when PrefabInstances.OfRoot(Find(target)) is { } instance:
                    PrefabInstances.Unpack(instance);
                    break;
                case "variant" when PrefabInstances.OfRoot(Find(target)) is { } instance:
                    PrefabCreate.WriteVariant(instance, value);
                    break;
                case "select":
                    Selection.Set(Find(target));
                    break;
                case "edit":
                    PrefabEditorPanel.Open(arg);
                    break;
                case "save":
                    if (SceneManager.Active is { } scene)
                        SceneManager.Save(scene);
                    break;
                case "log":
                    foreach (PrefabInstance instance in PrefabInstances.All)
                    {
                        List<PrefabOverride> overrides = PrefabInstances.Capture(instance);
                        Debug.Log($"[Prefabs] Instance {ActorTree.GetName(instance.Root)} of {instance.Name}: {instance.Actors.Count} actor(s), {overrides.Count} override(s){(instance.IsBroken ? ", broken" : string.Empty)}");
                        foreach (PrefabOverride entry in overrides)
                            Debug.Log($"[Prefabs]   {PrefabApply.Describe(entry, p => instance.ActorAt(p) is var a && a.Value != 0 ? ActorTree.GetName(a) : p)}");
                    }
                    break;
                default:
                    Debug.LogWarning($"[Prefabs] Hook: can't run {step}");
                    break;
            }
        }
    }
    // XG_PREFAB_RUNTIME_TEST=<Assets/...xcf>[,<Assets/...xcs>]: checks the runtime actor API on SampleGame's Showcase scene
    // (Sun > Planet > Moon) 240 frames in, and again 60 frames later; run it in play mode (XG_UI_TEST_PLAY=play) so
    // deferred destroys count down. Capture and Spawn with internal and external references, Clone, ToJSON/FromJSON,
    // Copy/Move/GetOrAdd components (own and game types), Find/Root/Children, Destroy(seconds), DestroyChildren,
    // Prefab.Load of the built prefab and SceneLoader.Load of the built scene. Logs [PrefabTest] lines.
    internal sealed class ActiveProbe : Component, IComponentUpdate<ActiveProbe>
    {
        public int Updates;
        public int Activated;
        public int Deactivated;

        public static void OnUpdate(ActiveProbe probe, float deltaTime) => probe.Updates++;

        protected override void OnActivated() => Activated++;

        protected override void OnDeactivated() => Deactivated++;
    }

    public static class PrefabRuntimeSmoke
    {
        private static string[]? _args;
        private static int _frames;
        private static Actor? _copy;
        private static Actor? _clone;
        private static readonly List<(int Frame, TaskCompletionSource Done)> _waits = new();

        private static Task Frames(int count)
        {
            TaskCompletionSource done = new(TaskCreationOptions.None);
            _waits.Add((_frames + count, done));
            return done.Task;
        }

        public static void Update()
        {
            if (_args is null)
            {
                string? hook = Environment.GetEnvironmentVariable("XG_PREFAB_RUNTIME_TEST");
                if (string.IsNullOrEmpty(hook))
                    return;
                _args = hook.Split(',');
            }
            _frames++;
            for (int i = _waits.Count - 1; i >= 0; i--)
            {
                if (_waits[i].Frame > _frames)
                    continue;
                TaskCompletionSource done = _waits[i].Done;
                _waits.RemoveAt(i);
                done.SetResult();
            }
            try
            {
                if (_frames == 240)
                    Run();
                else if (_frames == 300)
                    Later();
            }
            catch (Exception e)
            {
                Debug.LogError($"[PrefabTest] threw: {e}");
            }
        }

        private static void Log(string text) => Debug.Log("[PrefabTest] " + text);

        private static Actor Named(string name) =>
            ActorRegistry.Actors.FirstOrDefault(a => a.IsValid && a.Name == name) ?? throw new InvalidOperationException($"no actor {name}");

        private static object? Orbiter(Actor actor)
        {
            List<object> components = new();
            ActorTree.GetComponents(actor.ID, components);
            return components.FirstOrDefault(c => c.GetType().FullName == "SampleGame.Orbiter");
        }

        private static ulong FaceOf(Actor actor) =>
            Orbiter(actor) is object orbiter && orbiter.GetType().GetField("Face")?.GetValue(orbiter) is object face
                && ulong.TryParse(face.GetType().GetProperty("ID")?.GetValue(face)?.ToString(), out ulong id) ? id : 0;

        private static void SetFace(Actor actor, ActorID target)
        {
            if (Orbiter(actor) is object orbiter && orbiter.GetType().GetField("Face")?.GetValue(orbiter) is object face)
                face.GetType().GetMethod("ReadJSON")?.Invoke(face, new object[] { new System.Text.Json.Nodes.JsonObject { ["$actorRef"] = (ulong)target } });
        }

        private static ResourceGUID GuidOf(string path) =>
            ProjectService.Assets?.GuidOf(path) is string text && ResourceID.TryParse(text, out ResourceID id) ? id.File : default;

        private static void Run()
        {
            Actor sun = Named("Sun");
            Actor planet = Named("Planet");
            Actor moon = Named("Moon");
            Actor pedestal = Named("Pedestal");
            SetFace(moon, planet.ID);
            SetFace(planet, pedestal.ID);

            Prefab captured = sun.Capture();
            Log($"Capture Sun: {captured.ActorCount} actor(s), {captured.RootCount} root(s)");
            _copy = captured.Spawn(new Vector3(0.0f, 6.0f, 0.0f), Quaternion.Identity);
            _copy.Name = "Sun Copy";
            Actor? copyPlanet = _copy.Find("Planet");
            Actor? copyMoon = _copy.Find("Planet/Moon");
            Log($"Spawn: world y {_copy.Transform?.World.PositionY:0.##}, Planet {copyPlanet is not null}, Moon {copyMoon is not null}, " +
                $"Moon.Face -> copied Planet {copyMoon is not null && copyPlanet is not null && FaceOf(copyMoon) == (ulong)copyPlanet.ID}, " +
                $"Planet.Face -> Pedestal {copyPlanet is not null && FaceOf(copyPlanet) == (ulong)pedestal.ID}, Orbiter on copy {copyMoon is not null && Orbiter(copyMoon) is not null}");

            _clone = planet.Clone();
            Actor? cloneMoon = _clone.Find("Moon");
            Log($"Clone Planet: parent Sun {ActorTree.GetParent(_clone.ID) is ActorID p && (ulong)p == (ulong)sun.ID}, same local {_clone.Transform?.Local.PositionX == planet.Transform?.Local.PositionX}, " +
                $"Moon.Face -> clone {cloneMoon is not null && FaceOf(cloneMoon) == (ulong)_clone.ID}, children {_clone.ChildCount}");

            Prefab round = Prefab.FromJSON(captured.ToJSON(), "Round");
            Log($"ToJSON/FromJSON: {round.ActorCount} actor(s)");

            Actor a = Actor.Create("Hook A", new Vector3(1.0f, 2.0f, 3.0f), Quaternion.Identity);
            Actor b = Actor.Create("Hook B", a);
            HookComponent hook = a.AddComponent<HookComponent>();
            hook.Ammo = 9;
            HookComponent? copied = a.CopyComponent<HookComponent>(b);
            hook.Ammo = 4;
            HookComponent over = Actor.CopyComponent(hook, b, CopyMode.Overwrite);
            hook.Ammo = 5;
            HookComponent kept = Actor.CopyComponent(hook, b, CopyMode.SkipIfPresent);
            List<HookComponent> hooks = new();
            b.GetComponents(hooks);
            Log($"Copy: added {copied is not null && !ReferenceEquals(copied, hook)}, overwrite {ReferenceEquals(over, copied) && over.Ammo == 4}, skip {ReferenceEquals(kept, copied) && kept.Ammo == 4}, count {hooks.Count}");
            a.MoveComponent(hook, b);
            b.GetComponents(hooks);
            Log($"Move: owner B {ReferenceEquals(ActorRegistry.GetOwner(hook), b)}, A has none {!a.HasComponent<HookComponent>()}, B has {hooks.Count}, Ammo {hook.Ammo}");
            Actor.CopyComponent(a.Transform!, b);
            Log($"Copy Transform: B local x {b.Transform?.Local.PositionX:0.##}; GetOrAdd {ReferenceEquals(b.GetOrAddComponent<HookComponent>(), hooks[0])}; TryGet on A {a.TryGetComponent(out HookComponent? _)}");
            if (Orbiter(moon) is object orbiter)
            {
                object game = Actor.CopyComponent(orbiter, b);
                Log($"Copy game component: {game.GetType().Name} on B {Orbiter(b) is not null}, Radius {game.GetType().GetField("Radius")?.GetValue(game)} = {orbiter.GetType().GetField("Radius")?.GetValue(orbiter)}");
            }
            Log($"Hierarchy: B root A {ReferenceEquals(b.Root, a)}, B child of A {b.IsChildOf(a)}, A children {a.Children.Count()}, Find {a.Find("Hook B")?.Name}, Moon root {moon.Root.Name}");
            a.Destroy();
            Log($"Destroy parent: B gone {!b.IsValid}");

            _copy.Destroy(0.3f);
            _clone.DestroyChildren();
            Log($"DestroyChildren: clone children {_clone.ChildCount}");

            if (_args!.Length > 0 && _args[0].Length > 0)
            {
                Prefab? loaded = Prefab.Load(GuidOf(_args[0]));
                Actor? spawned = loaded?.Spawn(new Vector3(-6.0f, 0.0f, 0.0f), Quaternion.Identity);
                Log($"Load {_args[0]}: {loaded?.ActorCount ?? 0} actor(s), spawned {spawned?.Name} with {spawned?.ChildCount ?? 0} child(ren), cached {ReferenceEquals(Prefab.Load(GuidOf(_args[0])), loaded)}");
            }
            if (_args!.Length > 0 && _args[0].Length > 0)
                _ = LoadAsyncCheck(GuidOf(_args[0]));
            _ = Report("ActiveCheck", ActiveCheck());
            if (_args!.Length > 0 && _args[0].Length > 0)
                _ = Report("SpawnAsyncCheck", SpawnAsyncCheck(GuidOf(_args[0]), _args.Length > 1 ? GuidOf(_args[1]) : default));
            if (_args.Length > 1)
            {
                int before = ActorRegistry.Actors.Count(x => x.IsValid && x.Name == "Moon");
                bool ok = SceneLoader.Load(GuidOf(_args[1]));
                Log($"SceneLoader {_args[1]}: {ok}, Moon actors {before} -> {ActorRegistry.Actors.Count(x => x.IsValid && x.Name == "Moon")}");
            }
        }

        private static async Task Report(string name, Task task)
        {
            try
            {
                await task;
            }
            catch (Exception e)
            {
                Debug.LogError($"[PrefabTest] {name} threw: {e}");
            }
        }

        private static (int Active, int All) MeshCounts()
        {
            int active = ComponentData.AllActive<MeshRendererData>(out _).Length;
            int all = ComponentData.All<MeshRendererData>(out _).Length;
            return (active, all);
        }

        private static async Task ActiveCheck()
        {
            Actor a = Actor.Create("Active A");
            Actor b = Actor.Create("Active B", a);
            ActiveProbe probe = b.AddComponent<ActiveProbe>();
            b.AddComponent<MeshRenderer>();
            await Frames(2);
            (int Active, int All) before = MeshCounts();
            int updates = probe.Updates;
            a.SetActive(false);
            (int Active, int All) off = MeshCounts();
            Log($"Active off: B self {b.ActiveSelf}, B in hierarchy {b.ActiveInHierarchy}, A self {a.ActiveSelf}, deactivated {probe.Deactivated}, " +
                $"mesh active {before.Active} -> {off.Active}, all {before.All} -> {off.All}, updated before {updates > 0}");
            updates = probe.Updates;
            await Frames(3);
            Log($"Active off frames: updates while inactive {probe.Updates - updates}");
            a.SetActive(true);
            (int Active, int All) on = MeshCounts();
            await Frames(2);
            Log($"Active on: B in hierarchy {b.ActiveInHierarchy}, activated {probe.Activated}, mesh active {on.Active}, updates resumed {probe.Updates > updates}");

            b.SetActive(false);
            JsonArray json = a.Capture().ToJSON();
            Actor copy = Prefab.FromJSON(json, "Active Copy").Spawn();
            Actor? copyB = copy.Children.FirstOrDefault();
            Log($"Active capture: B saved inactive {json[1]?["active"]?.GetValue<bool>() == false}, copy B self {copyB?.ActiveSelf}, copy A {copy.ActiveInHierarchy}, " +
                $"copy probe updates attached {copyB?.GetComponent<ActiveProbe>() is not null}");
            Actor c = Actor.Create("Active C");
            a.SetActive(false);
            c.SetParent(a, false);
            bool under = c.ActiveInHierarchy;
            c.SetParent((Actor?)null, false);
            Log($"Active reparent: under inactive {under}, back at root {c.ActiveInHierarchy}");
            a.Destroy();
            c.Destroy();
            copy.Destroy();
            Log($"Active destroy: mesh active {MeshCounts().Active}, all {MeshCounts().All} (was {before.Active}/{before.All} with B)");
        }

        private static async Task SpawnAsyncCheck(ResourceGUID prefabGuid, ResourceGUID sceneGuid)
        {
            Prefab prefab = Prefab.Load(prefabGuid) ?? throw new InvalidOperationException("no prefab");
            float budget = Prefab.SpawnBudgetMs;
            Prefab.SpawnBudgetMs = 0.0f;
            int start = _frames;
            Operation<Actor> spawn = prefab.SpawnAsync(new Vector3(0.0f, 12.0f, 0.0f), Quaternion.Identity);
            Operation<Actor> canceled = prefab.SpawnAsync();
            await Frames(1);
            int partial = ActorRegistry.Actors.Count(x => x.IsValid && x.Name == prefab.Name && !x.ActiveInHierarchy);
            float progress = spawn.Progress;
            canceled.Cancel();
            Actor root = await spawn;
            Prefab.SpawnBudgetMs = budget;
            await Frames(1);
            Log($"SpawnAsync: frames {_frames - start}, held inactive roots after 1 frame {partial}, progress then {progress:0.00}, root active {root.ActiveInHierarchy}, " +
                $"children {root.ChildCount}, y {root.Transform?.World.Position.y}, canceled {canceled.Status}, spawning left {Prefab.SpawningCount}, " +
                $"inactive leftovers {ActorRegistry.Actors.Count(x => x.IsValid && x.Name == prefab.Name && !x.ActiveInHierarchy)}");
            Operation<Actor> chained = Prefab.SpawnAsync(new PrefabRef(prefabGuid), new Vector3(0.0f, 18.0f, 0.0f), Quaternion.Identity);
            Actor second = await chained;
            Log($"SpawnAsync PrefabRef: {second.Name} active {second.ActiveInHierarchy}");
            root.Destroy();
            second.Destroy();
            if (sceneGuid.IsZero)
                return;
            List<Actor> roots = await SceneLoader.LoadAsync(sceneGuid);
            Log($"SceneLoader.LoadAsync: {roots.Count} root(s), all active {roots.All(r => r.ActiveInHierarchy)}");
        }

        private static async Task LoadAsyncCheck(ResourceGUID guid)
        {
            int main = Environment.CurrentManagedThreadId;
            int start = _frames;
            Prefab.ClearCache();
            Operation<Prefab> first = Prefab.LoadAsync(guid);
            Operation<Prefab> second = Prefab.LoadAsync(guid);
            Operation<Prefab> canceled = Prefab.LoadAsync(guid);
            canceled.Cancel();
            Log($"LoadAsync started: running {!first.IsDone}, canceled {canceled.Status}");
            Prefab prefab = await first;
            Prefab other = await second;
            Log($"LoadAsync: {prefab.ActorCount} actor(s), resumed on main {Environment.CurrentManagedThreadId == main}, frames waited {_frames - start}, " +
                $"shared {ReferenceEquals(prefab, other)}, cached {ReferenceEquals(Prefab.Load(guid), prefab)}, instant again {Prefab.LoadAsync(guid).IsDone}");
            try
            {
                await canceled;
            }
            catch (OperationCanceledException)
            {
                Log("LoadAsync: the canceled load threw OperationCanceledException");
            }
            try
            {
                await Prefab.LoadAsync(new ResourceGUID(1, 2));
            }
            catch (InvalidOperationException e)
            {
                Log($"LoadAsync: a missing prefab threw ({e.Message})");
            }
            Actor spawned = (await Prefab.LoadAsync(guid)).Spawn(new Vector3(0.0f, -6.0f, 0.0f), Quaternion.Identity);
            Log($"LoadAsync: spawned {spawned.Name} after the await");
        }

        private static void Later()
        {
            Log($"Later: Sun Copy destroyed {_copy is not null && !_copy.IsValid}, clone alive {_clone?.IsValid}");
        }
    }
    // XG_PREFAB_BENCH=<count>[,<count>...]: times Prefab spawning 300 frames in (edit mode; SampleGame for the game
    // component case). Per count and case (bare actors, + MeshRenderer and an own managed component, + a game component
    // added across modules): parse (JSON text to Prefab, the part a LoadAsync moves off the main thread), SpawnAll (cold
    // and warm), Capture + ToJSON, Destroy. Logs [PrefabBench] lines.
    public static class PrefabBenchmark
    {
        private static int[]? _counts;
        private static int _frames;

        public static void Update()
        {
            if (_counts is null)
            {
                string? hook = Environment.GetEnvironmentVariable("XG_PREFAB_BENCH");
                if (string.IsNullOrEmpty(hook))
                    return;
                _counts = hook.Split(',').Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            }
            if (++_frames != 300)
                return;
            try
            {
                Run();
            }
            catch (Exception e)
            {
                Debug.LogError($"[PrefabBench] threw: {e}");
            }
        }

        private static JsonObject Template(string name, Action<Actor> build)
        {
            Actor actor = Actor.Create(name, new Vector3(1.0f, 2.0f, 3.0f), Quaternion.Identity);
            build(actor);
            JsonObject json = (JsonObject)Prefab.Capture(actor, false).ToJSON()[0]!.DeepClone();
            actor.Destroy();
            return json;
        }

        private static JsonArray Tree(JsonObject template, int count)
        {
            JsonArray actors = new() { new JsonObject { ["name"] = "Bench", ["parent"] = -1 } };
            for (int i = 0; i < count; i++)
            {
                JsonObject actor = (JsonObject)template.DeepClone();
                actor["name"] = $"Bench {i}";
                actor["parent"] = 0;
                actors.Add(actor);
            }
            return actors;
        }

        private static double Ms(System.Diagnostics.Stopwatch watch) => watch.Elapsed.TotalMilliseconds;

        private static void Run()
        {
            List<(string Name, JsonObject Template)> cases = new()
            {
                ("bare", Template("Bare", _ => { })),
                ("mesh+managed", Template("Mesh", a =>
                {
                    a.AddComponent<MeshRenderer>();
                    a.AddComponent<HookComponent>().Ammo = 3;
                })),
            };
            string orbiter = "SampleGame.Orbiter, SampleGame.CoreCLR";
            JsonObject game = Template("Game", a => ActorTree.AddComponent(a.ID, orbiter));
            if (game["components"] is JsonArray parts && parts.Count > 0)
                cases.Add(("game component", game));
            else
                Debug.Log("[PrefabBench] no SampleGame.Orbiter: skipping the game component case");

            foreach (int count in _counts!)
            {
                foreach ((string name, JsonObject template) in cases)
                {
                    string text = Tree(template, count).ToJsonString();
                    System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                    Prefab prefab = Prefab.FromJSON((JsonArray)JsonNode.Parse(text)!, "Bench");
                    double parse = Ms(watch);

                    double[] spawn = new double[2];
                    double destroy = 0.0;
                    double capture = 0.0;
                    for (int round = 0; round < 2; round++)
                    {
                        watch.Restart();
                        Actor root = prefab.Spawn((Actor?)null);
                        spawn[round] = Ms(watch);
                        if (round == 1)
                        {
                            watch.Restart();
                            int captured = root.Capture().ToJSON().Count;
                            capture = Ms(watch);
                            if (captured != count + 1)
                                Debug.LogWarning($"[PrefabBench] captured {captured} of {count + 1}");
                        }
                        watch.Restart();
                        root.Destroy();
                        destroy = Ms(watch);
                    }
                    Debug.Log($"[PrefabBench] {count} {name}: parse {parse:0.0} ms, spawn cold {spawn[0]:0.0} ms, warm {spawn[1]:0.0} ms " +
                        $"({spawn[1] * 1000.0 / count:0.0} us/actor), capture+ToJSON {capture:0.0} ms, destroy {destroy:0.0} ms, {text.Length / 1024} KB JSON");
                }
            }
        }
    }
}
