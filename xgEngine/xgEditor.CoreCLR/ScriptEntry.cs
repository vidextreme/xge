// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
﻿using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using xg;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Test hook: a managed subsystem registered through xg.Subsystem. Logs its lifecycle.
    internal sealed class SampleSubsystem : ISubsystem
    {
        public string Name { get; set; } = "sample";

        public void Initialize() => Debug.Log($"[Debug] Subsystem {Name}: initialized");
        public void Update(float dt) { }
        public void Shutdown() => Debug.Log($"[Debug] Subsystem {Name}: shutdown");
    }

    // Test hook (XG_RESOURCE_TEST_TEXTURE=<asset path>): builds the image asset, acquires its texture through the resource
    // system by breadcrumb <asset guid>/<texture item guid> (loaded on a job worker, uploaded on the main thread) and binds
    // it to the Scene panel's view.
    internal static class TextureSmoke
    {
        static ResourceHandle _handle;
        static bool _waiting;
        static int _frames;

        public static void Init()
        {
            string? path = Environment.GetEnvironmentVariable("XG_RESOURCE_TEST_TEXTURE");
            if (string.IsNullOrEmpty(path) || xgEditor.CoreCLR.ProjectService.Assets is not { } assets)
                return;
            assets.BuildAll();
            string? guid = assets.GuidOf(path);
            xg.editor.AssetMeta meta = xg.editor.AssetMeta.Read(assets.FullPath(xg.editor.AssetMeta.PathFor(path)));
            xg.editor.AssetItem? item = meta.Items.FirstOrDefault(i => i.Kind == xg.editor.TextureAssets.ItemKind && !i.Missing);
            uint type = Resources.FindType(Resources.TextureType);
            if (guid is null || item is null || type == 0)
            {
                Debug.LogWarning($"[Textures] test: no texture for {path} (guid {guid ?? "none"}, item {item?.Guid ?? "none"}, type {type})");
                return;
            }
            ResourceID id = ResourceID.Parse($"{guid}/{item.Guid}");
            _handle = Resources.Acquire(type, id);
            _waiting = true;
            Debug.Log($"[Textures] test: acquired {id} for {path}, state {_handle.State}");
        }

        public static void Update()
        {
            if (!_waiting)
                return;
            ++_frames;
            ResourceState state = _handle.State;
            if (state == ResourceState.Pending)
                return;
            _waiting = false;
            if (state != ResourceState.Ready || !Resources.GetTexture(_handle, out TextureInfo info))
            {
                Debug.LogWarning($"[Textures] test: {state} after {_frames} frame(s)");
                return;
            }
            Debug.Log($"[Textures] test: Ready after {_frames} frame(s): {info.Width}x{info.Height}, {info.MipCount} mip(s), {info.Format}, usage {info.Usage}, sRGB {(info.Flags & 1) != 0}, texture id {info.TextureId}");
            foreach (ScenePanel panel in xg.imui.ImUI.RegisteredPanels.OfType<ScenePanel>())
                panel.SetTexture(info.TextureId, (int)Math.Min(info.Usage, 2u));
        }
    }

    // Test hook (XG_RESOURCE_TEST_MODEL=<asset path>): builds the mesh asset, acquires its "model" resource by the asset
    // GUID (loaded on a job worker, GPU meshes created on the main thread) and draws it next to the Scene panel's test
    // cube, scaled to about 2 units tall and standing on the grid at x = -2.
    // Test hook (XG_TRANSFORM_TEST=1): native transforms through the managed proxy. Parent/child world poses, keep-world
    // reparenting, an actor without a transform in the middle, change versions, and destroying a parent's subtree.
    // XG_TRANSFORM_TEST=play (with XG_UI_TEST_PLAY=play,stop): transforms changed, added or removed during play are put back
    // at Stop. XG_TRANSFORM_TEST_INSPECT=<actor name>: gives that actor a posed transform (for the Inspector card).
    internal static class TransformSmoke
    {
        static int _failures;
        static Actor? _playActor;
        static Actor? _playAdded;
        static Actor? _playRemoved;
        static bool _playChanged;
        static bool _playChecked;
        static string? _inspectTarget = Environment.GetEnvironmentVariable("XG_TRANSFORM_TEST_INSPECT");
        static int _frames;

        static void Check(string label, Vector3 actual, float x, float y, float z)
        {
            bool ok = MathF.Abs(actual.x - x) < 1e-3f && MathF.Abs(actual.y - y) < 1e-3f && MathF.Abs(actual.z - z) < 1e-3f;
            if (!ok)
                _failures++;
            Debug.Log($"[Transforms] {(ok ? "PASS" : "FAIL")} {label}: ({actual.x:F3}, {actual.y:F3}, {actual.z:F3}) expected ({x:F3}, {y:F3}, {z:F3})");
        }

        static void Check(string label, bool ok)
        {
            if (!ok)
                _failures++;
            Debug.Log($"[Transforms] {(ok ? "PASS" : "FAIL")} {label}");
        }

        public static void Init()
        {
            string? mode = Environment.GetEnvironmentVariable("XG_TRANSFORM_TEST");
            if (mode == "play")
            {
                _playActor = Actor.Create("TransformTest Play");
                _playActor.AddTransform().LocalPosition = new Vector3(1, 2, 3);
                _playAdded = Actor.Create("TransformTest Play Added");
                _playRemoved = Actor.Create("TransformTest Play Removed");
                _playRemoved.AddTransform().LocalPosition = new Vector3(4, 5, 6);
                return;
            }
            if (mode != "1")
                return;
            try
            {
                Run();
            }
            catch (Exception e)
            {
                _failures++;
                Debug.LogException(e);
            }
            Debug.Log($"[Transforms] done, {_failures} failure(s)");
        }

        public static void Update()
        {
            _frames++;
            if (_inspectTarget is not null && _frames > 10)
            {
                foreach (Actor actor in ActorRegistry.Actors)
                {
                    if (actor.Name != _inspectTarget)
                        continue;
                    Transform t = actor.AddTransform();
                    t.SetLocal(new Vector3(1.5f, 0.25f, -3), Transform.FromEuler(new Vector3(10, 45, 0)), new Vector3(1, 1, 1));
                    Debug.Log($"[Transforms] gave '{_inspectTarget}' a transform, euler {t.LocalEulerAngles}");
                    _inspectTarget = null;
                    break;
                }
            }
            if (_playActor is null || _playChecked)
                return;
            if (!_playChanged && PlayMode.State == PlayState.Playing)
            {
                _playActor.Transform!.LocalPosition = new Vector3(9, 9, 9);
                _playAdded!.AddTransform();
                _playRemoved!.RemoveTransform();
                _playChanged = true;
                Debug.Log("[Transforms] changed transforms during play");
            }
            else if (_playChanged && PlayMode.State == PlayState.Edit)
            {
                _playChecked = true;
                Check("play: moved transform restored", _playActor.Transform!.LocalPosition, 1, 2, 3);
                Check("play: transform added in play removed", _playAdded!.Transform is null);
                Check("play: transform removed in play re-added", _playRemoved!.Transform is { } r && MathF.Abs(r.LocalPosition.y - 5) < 1e-3f);
                Vector3 e = Transform.ToEuler(Transform.FromEuler(new Vector3(30, -60, 15)));
                Check("euler round trip", e, 30, -60, 15);
                Debug.Log($"[Transforms] play done, {_failures} failure(s)");
            }
        }

        static void Run()
        {
            Actor parent = Actor.Create("TransformTest Parent");
            Actor child = Actor.Create("TransformTest Child");
            child.Parent = parent;
            Check("no transform by default", parent.Transform is null && child.GetComponent<Transform>() is null);

            Transform pt = parent.AddTransform();
            Transform ct = (Transform)child.AddComponent(typeof(Transform));
            Check("identity local", ct.LocalPosition.x == 0 && ct.LocalScale.y == 1 && ct.LocalRotation.w == 1);

            pt.LocalPosition = new Vector3(10, 0, 0);
            ct.LocalPosition = new Vector3(1, 2, 3);
            Check("child world = parent + local", ct.Position, 11, 2, 3);

            float h = MathF.Sqrt(0.5f);
            pt.LocalRotation = new Quaternion(0, h, 0, h);
            Check("parent yaw 90 rotates child", ct.Position, 13, 2, -1);

            ulong before = Transform.CurrentVersion;
            pt.LocalScale = new Vector3(2, 2, 2);
            List<ActorID> changed = new();
            Transform.CollectChanged(before, changed);
            Check($"changed after scale ({changed.Count})", changed.Count >= 1);
            Check("parent scale 2", ct.Position, 16, 4, -2);
            pt.LocalScale = new Vector3(1, 1, 1);

            Check("reparent to root keeps world", ct.SetParent(null));
            Check("world kept", ct.Position, 13, 2, -1);
            Check("local = world at root", ct.LocalPosition, 13, 2, -1);

            Check("reparent keepWorld=false", ct.SetParent(pt, keepWorld: false));
            Check("local kept", ct.LocalPosition, 13, 2, -1);
            Check("world follows parent", ct.Position, 9, 2, -13);

            Actor mid = Actor.Create("TransformTest Mid");
            mid.Parent = parent;
            Check("reparent under untransformed mid", child.SetParent(mid.ID));
            Check("mid passes parent world through", ct.Position, 9, 2, -13);
            pt.LocalPosition = new Vector3(0, 5, 0);
            Check("parent move reaches grandchild", ct.Position, -1, 7, -13);

            Check("cycle rejected", !parent.SetParent(child.ID));

            child.RemoveTransform();
            Check("transform removed", child.Transform is null && !Transform.Exists(child.ID));

            ActorID childId = child.ID;
            ActorID midId = mid.ID;
            parent.Destroy();
            Check("children destroyed with parent", !child.IsValid && !mid.IsValid);
            Check("native subtree gone", ActorTree.GetName(childId).Length == 0 && ActorTree.GetName(midId).Length == 0);
        }
    }

    internal struct SpinData : IComponentData
    {
        public float Angle;
        public float Speed;
        public int Doomed;
    }

    internal struct LiftData : IComponentData
    {
        public float Height;
    }

    // Test component for XG_DATA_TEST: two data structs, one plain data update and one that reads the native transform.
    internal sealed class DataSpinner : ComponentDataSet<SpinData, LiftData>,
                                      IComponentDataUpdate<DataSpinner, SpinData>,
                                      IComponentDataUpdate<DataSpinner, LiftData, TransformData>
    {
        internal static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte> Threads = new();
        internal static int InvokeCount;
        internal static bool InvokeOnMain = true;

        public static void OnDataUpdate(ref SpinData data, in DataUpdateContext context)
        {
            Threads.TryAdd(Environment.CurrentManagedThreadId, 0);
            data.Angle += data.Speed * context.DeltaTime;
            if (data.Doomed == 1)
            {
                data.Doomed = 2;
                context.Commands.Destroy(context.Actor);
            }
            if (data.Speed > 1.5f)
                context.Commands.Invoke(() =>
                {
                    InvokeCount++;
                    InvokeOnMain &= ScriptThread.IsMain && !ScriptThread.InDataPass;
                });
        }

        public static void OnDataUpdate(ref LiftData lift, in TransformData transform, in DataUpdateContext context)
        {
            lift.Height = transform.PositionY;
        }
    }

    // Test hook (XG_DATA_TEST=1, with XG_UI_TEST_PLAY=play,frames,stop): 3000 DataSpinner actors (enough for range jobs),
    // every other one with a transform at y = index. In play: angles advance, LiftData follows the transform only where
    // there is one, command buffers destroy flagged actors and run main-thread callbacks; after Stop the data is restored.
    internal static class DataSmoke
    {
        const int Count = 3000;
        static readonly List<Actor> _actors = new();
        static int _playFrames;
        static bool _checkedPlay;
        static bool _checkedStop;
        static int _failures;

        static void Check(string label, bool ok)
        {
            if (!ok)
                _failures++;
            Debug.Log($"[Data] {(ok ? "PASS" : "FAIL")} {label}");
        }

        public static void Init()
        {
            if (Environment.GetEnvironmentVariable("XG_DATA_TEST") != "1")
                return;
            for (int i = 0; i < Count; i++)
            {
                Actor actor = Actor.Create($"DataTest {i}");
                DataSpinner spinner = actor.AddComponent<DataSpinner>();
                ref SpinData spin = ref spinner.Data1;
                spin.Speed = i == 0 ? 2.0f : 1.0f;
                spin.Doomed = i >= Count - 10 ? 1 : 0;
                if (i % 2 == 0)
                    actor.AddTransform().LocalPosition = new Vector3(0, i, 0);
                _actors.Add(actor);
            }
            ComponentData.All<SpinData>(out ReadOnlySpan<ActorID> owners);
            Check($"pool holds {owners.Length} SpinData", owners.Length == Count);
            DataSpinner shared = _actors[1].AddComponent<DataSpinner>();
            Check("second component shares the element", Unsafe.AreSame(ref shared.Data1, ref _actors[1].GetComponent<DataSpinner>()!.Data1));
            _actors[1].RemoveComponent<DataSpinner>();
            Check("element kept while one component holds it", ComponentData.Has<SpinData>(_actors[1].ID));
        }

        public static void Update()
        {
            if (_actors.Count == 0)
                return;
            if (PlayMode.State == PlayState.Playing && !_checkedPlay && ++_playFrames == 30)
            {
                _checkedPlay = true;
                float angle = _actors[1].GetComponent<DataSpinner>()!.Data1.Angle;
                Check($"angle advanced ({angle:F3})", angle > 0.05f);
                Check($"speed 2 advances twice as fast ({_actors[0].GetComponent<DataSpinner>()!.Data1.Angle:F3})",
                    MathF.Abs(_actors[0].GetComponent<DataSpinner>()!.Data1.Angle - 2 * angle) < 1e-3f);
                Check($"transformed lift = y ({_actors[100].GetComponent<DataSpinner>()!.Data2.Height})", _actors[100].GetComponent<DataSpinner>()!.Data2.Height == 100);
                Check("untransformed lift skipped", _actors[101].GetComponent<DataSpinner>()!.Data2.Height == 0);
                Check($"ran on {DataSpinner.Threads.Count} thread(s)", DataSpinner.Threads.Count > 1);
                Check($"command callbacks ran on main thread ({DataSpinner.InvokeCount})", DataSpinner.InvokeCount > 0 && DataSpinner.InvokeOnMain);
                int doomedAlive = _actors.Skip(Count - 10).Count(a => a.IsValid);
                ComponentData.All<SpinData>(out ReadOnlySpan<ActorID> owners);
                Check($"destroyed by command buffer ({doomedAlive} alive, pool {owners.Length})", doomedAlive == 0 && owners.Length == Count - 10);
            }
            if (_checkedPlay && !_checkedStop && PlayMode.State == PlayState.Edit)
            {
                _checkedStop = true;
                Check($"angle restored after Stop ({_actors[1].GetComponent<DataSpinner>()!.Data1.Angle})", _actors[1].GetComponent<DataSpinner>()!.Data1.Angle == 0);
                Debug.Log($"[Data] done, {_failures} failure(s)");
            }
        }
    }

    // Test component for XG_PHYSICS_TEST=managed: counts its fixed updates and contact events.
    internal sealed class PhysicsProbe : Component, IComponentFixedUpdate<PhysicsProbe>, IPhysicsContacts
    {
        public static int FixedCalls;
        public static int Contacts;
        public static ActorID LastOther;

        public static void OnFixedUpdate(PhysicsProbe component, float fixedDeltaTime) => FixedCalls++;

        public void OnContactBegin(in PhysicsContact contact, ActorID other)
        {
            Contacts++;
            LastOther = other;
        }
    }

    // Test hook (XG_PHYSICS_TEST=managed, with XG_UI_TEST_PLAY=play and a config whose PhysicsModule is xgPhysicsJolt): a
    // ground ColliderShape and a ball (ColliderShape + RigidBody + PhysicsProbe) made from C#. After 1.5 s of play it checks the
    // ball rests on the ground, the fixed-update count, the contact callback and a ray cast, stops play and checks the
    // ball's pose came back; logs [PhysicsManaged] lines.
    // XG_PHYSICS_TEST=material with XG_UI_TEST_PLAY=play on SampleGame: once play starts, slides a box with
    // Assets/Physics/Ice.xpm and a plain one across the floor and drops a sphere with Bouncy.xpm next to a plain one;
    // 3 s later logs how far each slid and how high each bounced.
    internal static class PhysicsMaterialSmoke
    {
        static int _frames = -1;
        static Actor? _iceBox, _plainBox, _bouncy, _plainBall;
        static float _bouncyPeak, _plainPeak;
        static bool _bouncyLanded, _plainLanded;
        static System.Diagnostics.Stopwatch? _clock;

        static Actor Body(string name, Vector3 position, Action<ColliderShape> shape, string? material)
        {
            Actor actor = Actor.Create(name);
            actor.AddTransform().LocalPosition = position;
            ColliderShape collider = actor.AddComponent<ColliderShape>();
            shape(collider);
            if (material is not null && ProjectService.Assets?.GuidOf(material) is { } guid)
                collider.Material = AssetReference.FromText(guid);
            actor.AddComponent<RigidBody>();
            return actor;
        }

        static void Track(Actor? ball, ref bool landed, ref float peak)
        {
            if (ball?.Transform is not { } transform)
                return;
            float y = transform.LocalPosition.y;
            if (!landed && y < 0.6f)
                landed = true;
            else if (landed)
                peak = MathF.Max(peak, y);
        }

        public static void Update()
        {
            if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") != "material" || !PlayMode.IsActive)
                return;
            _frames++;
            if (_frames == 0)
            {
                Actor floor = Actor.Create("MaterialFloor");
                floor.AddTransform().LocalPosition = new Vector3(0, -0.5f, 0);
                floor.AddComponent<ColliderShape>().Size = new Vector3(60, 1, 60);
                _iceBox = Body("IceBox", new Vector3(-3, 0.5f, 0), c => c.Size = new Vector3(1, 1, 1), "Assets/Physics/Ice.xpm");
                _plainBox = Body("PlainBox", new Vector3(3, 0.5f, 0), c => c.Size = new Vector3(1, 1, 1), null);
                _bouncy = Body("BouncyBall", new Vector3(-3, 3, 8), c => { c.Shape = ColliderPrimitive.Sphere; c.Radius = 0.5f; }, "Assets/Physics/Bouncy.xpm");
                _plainBall = Body("PlainBall", new Vector3(3, 3, 8), c => { c.Shape = ColliderPrimitive.Sphere; c.Radius = 0.5f; }, null);
                Debug.Log($"[PhysicsMaterial] Ice {_iceBox.GetComponent<ColliderShape>()?.Material.IsNone == false}, Bouncy {_bouncy.GetComponent<ColliderShape>()?.Material.IsNone == false}");
            }
            else if (_frames == 5)
            {
                _iceBox!.GetComponent<RigidBody>()!.Velocity = new Vector3(0, 0, 6);
                _plainBox!.GetComponent<RigidBody>()!.Velocity = new Vector3(0, 0, 6);
                _clock = System.Diagnostics.Stopwatch.StartNew();
            }
            if (_frames > 5)
            {
                Track(_bouncy, ref _bouncyLanded, ref _bouncyPeak);
                Track(_plainBall, ref _plainLanded, ref _plainPeak);
            }
            if (_clock is { Elapsed.TotalSeconds: >= 3.0 })
            {
                _clock = null;
                float ice = _iceBox!.Transform!.LocalPosition.z, plain = _plainBox!.Transform!.LocalPosition.z;
                Debug.Log($"[PhysicsMaterial] {(ice > plain * 2.0f ? "PASS" : "FAIL")} ice box slid {ice:F2} m, plain box {plain:F2} m");
                Debug.Log($"[PhysicsMaterial] {(_bouncyPeak > 1.5f && _bouncyPeak > _plainPeak + 0.8f ? "PASS" : "FAIL")} bouncy ball rose to {_bouncyPeak:F2} m after landing, plain ball {_plainPeak:F2} m");
            }
        }
    }

    // XG_PHYSICS_TEST=zone with XG_UI_TEST_PLAY=play: a 10 m box zone with half the world's gravity (blend 2 m); one
    // sphere falls inside it and one outside. Logs the zone gravity queries at once and the fall speeds 0.5 s later.
    internal static class PhysicsZoneSmoke
    {
        static int _frames = -1;
        static Actor? _inside, _outside;
        static System.Diagnostics.Stopwatch? _clock;

        static Actor Ball(string name, Vector3 position)
        {
            Actor actor = Actor.Create(name);
            actor.AddTransform().LocalPosition = position;
            ColliderShape collider = actor.AddComponent<ColliderShape>();
            collider.Shape = ColliderPrimitive.Sphere;
            collider.Radius = 0.25f;
            actor.AddComponent<RigidBody>();
            return actor;
        }

        public static void Update()
        {
            if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") != "zone" || !PlayMode.IsActive)
                return;
            _frames++;
            Vector3 world = Physics.Gravity;
            if (_frames == 0)
            {
                Actor zoneActor = Actor.Create("HalfGravityZone");
                zoneActor.AddTransform().LocalPosition = new Vector3(0, 100, 0);
                PhysicsZone zone = zoneActor.AddComponent<PhysicsZone>();
                zone.Size = new Vector3(10, 10, 10);
                zone.Gravity = world * 0.5f;
                zone.Data1.BlendDistance = 2.0f;
                _inside = Ball("ZoneInside", new Vector3(0, 104, 0));
                _outside = Ball("ZoneOutside", new Vector3(30, 104, 0));
            }
            else if (_frames == 2)
            {
                float edge = Physics.GetGravityAt(new Vector3(6, 100, 0)).y;
                float center = Physics.GetGravityAt(new Vector3(0, 100, 0)).y;
                float far = Physics.GetGravityAt(new Vector3(30, 100, 0)).y;
                Debug.Log($"[PhysicsZone] {(MathF.Abs(center - world.y * 0.5f) < 1e-3f && MathF.Abs(edge - world.y * 0.75f) < 1e-3f && MathF.Abs(far - world.y) < 1e-3f ? "PASS" : "FAIL")} gravity at the centre {center:F3}, 1 m into the blend {edge:F3}, outside {far:F3} (world {world.y:F3})");
                _inside!.GetComponent<RigidBody>()!.Velocity = default;
                _outside!.GetComponent<RigidBody>()!.Velocity = default;
                _clock = System.Diagnostics.Stopwatch.StartNew();
            }
            else if (_clock is { Elapsed.TotalSeconds: >= 0.5 })
            {
                _clock = null;
                float inside = _inside!.GetComponent<RigidBody>()!.Velocity.y, outside = _outside!.GetComponent<RigidBody>()!.Velocity.y;
                float ratio = outside != 0.0f ? inside / outside : 0.0f;
                Debug.Log($"[PhysicsZone] {(MathF.Abs(ratio - 0.5f) < 0.06f ? "PASS" : "FAIL")} fall speed inside {inside:F2} m/s, outside {outside:F2} m/s (ratio {ratio:F2}, expected 0.5)");
            }
        }
    }

    // XG_PHYSICS_TEST=hull with XG_PHYSICS_TEST_MODEL=<Assets/...fbx> and XG_UI_TEST_PLAY=play: turns the model's
    // collision on (mesh mode) and rebuilds it before play; in play drops the model as a dynamic convex hull onto a floor,
    // and drops a sphere onto a static triangle-mesh copy. 3 s later logs where both came to rest.
    internal static class PhysicsHullSmoke
    {
        static int _editFrames, _frames = -1;
        static Actor? _hull, _ball, _meshActor;
        static AssetReference _model;
        static System.Diagnostics.Stopwatch? _clock;
        static bool _caught;

        public static void Update()
        {
            if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") != "hull" || Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_MODEL") is not { Length: > 0 } path)
                return;
            if (!PlayMode.IsActive)
            {
                if (++_editFrames != 10 || ProjectService.Assets is not { } assets)
                    return;
                xg.editor.AssetMeta meta = xg.editor.AssetMetaStore.Read(assets.FullPath(path));
                System.Text.Json.Nodes.JsonObject import = meta.Importer["import"] as System.Text.Json.Nodes.JsonObject ?? new();
                import["collision"] = new System.Text.Json.Nodes.JsonObject { ["mode"] = "mesh", ["maxHullVertices"] = 32 };
                bool set = assets.SetImportSettings(path, (System.Text.Json.Nodes.JsonObject)import.DeepClone());
                assets.BuildAll();
                _model = AssetReference.FromText(assets.GuidOf(path));
                Debug.Log($"[PhysicsHull] Collision on for {path}: {set}, model {(_model.IsNone ? "missing" : "found")}");
                return;
            }
            _frames++;
            if (_frames == 0)
            {
                if (_model.IsNone)
                    _model = AssetReference.FromText(ProjectService.Assets?.GuidOf(path));
                Actor floor = Actor.Create("HullFloor");
                floor.AddTransform().LocalPosition = new Vector3(0, -0.5f, 0);
                floor.AddComponent<ColliderShape>().Size = new Vector3(80, 1, 80);
                _hull = Actor.Create("HullBody");
                _hull.AddTransform().LocalPosition = new Vector3(-4, 3, 20);
                ColliderMesh hull = _hull.AddComponent<ColliderMesh>();
                hull.Mode = ColliderMeshMode.ConvexHull;
                hull.Mesh = _model;
                _hull.AddComponent<RigidBody>();
                _meshActor = Actor.Create("MeshStatic");
                Transform meshTransform = _meshActor.AddTransform();
                meshTransform.LocalPosition = new Vector3(4, 2, 20);
                meshTransform.LocalScale = new Vector3(5, 5, 5);
                ColliderMesh mesh = _meshActor.AddComponent<ColliderMesh>();
                mesh.Mode = ColliderMeshMode.TriangleMesh;
                mesh.Mesh = _model;
                _ball = Actor.Create("MeshBall");
                _ball.AddTransform().LocalPosition = new Vector3(4, 9, 20);
                ColliderShape ball = _ball.AddComponent<ColliderShape>();
                ball.Shape = ColliderPrimitive.Sphere;
                ball.Radius = 0.1f;
                _ball.AddComponent<RigidBody>();
            }
            else if (_frames == 3)
            {
                bool loaded = Physics.TryGetCollision(_model.Guid, default, out CollisionInfo info);
                int downHits = 0, upHits = 0;
                Vector3? drop = null;
                for (int gx = 0; gx < 8; gx++)
                    for (int gz = 0; gz < 8; gz++)
                    {
                        float x = 4 + (info.BoundsMin.x + (info.BoundsMax.x - info.BoundsMin.x) * (gx + 0.5f) / 8) * 5;
                        float z = 20 + (info.BoundsMin.z + (info.BoundsMax.z - info.BoundsMin.z) * (gz + 0.5f) / 8) * 5;
                        if (Physics.Raycast(new Vector3(x, 9, z), new Vector3(0, -1, 0), out PhysicsHit down) && down.Actor == _meshActor!.ID)
                        {
                            downHits++;
                            if (drop is not { } best || down.Point.y > best.y)
                                drop = down.Point;
                        }
                        if (Physics.Raycast(new Vector3(x, 1, z), new Vector3(0, 1, 0), out PhysicsHit up) && up.Actor == _meshActor!.ID)
                            upHits++;
                    }
                Debug.Log($"[PhysicsHull] {(downHits > 0 && upHits > 0 ? "PASS" : "FAIL")} rays hit the scaled triangle mesh: {downHits}/64 from above, {upHits}/64 from below");
                Vector3 target = drop ?? new Vector3(4, 0, 20);
                _ball!.Transform!.LocalPosition = new Vector3(target.x, target.y + 1.0f, target.z);
                _ball.GetComponent<RigidBody>()!.Velocity = default;
                Debug.Log($"[PhysicsHull] Collision {(loaded ? "loaded" : "missing")}: hull {info.HullPointCount} points, {info.HullTriangleCount} faces, mesh {info.MeshTriangleCount} triangles, bounds {info.BoundsMin} .. {info.BoundsMax}");
                _clock = System.Diagnostics.Stopwatch.StartNew();
            }
            else if (_clock is { Elapsed.TotalSeconds: < 3.0 } running)
            {
                if (running.Elapsed.TotalSeconds > 0.3 && _ball!.Transform!.LocalPosition.y > 2.0f && MathF.Abs(_ball.GetComponent<RigidBody>()!.Velocity.y) < 0.3f)
                    _caught = true;
            }
            else if (_clock is not null)
            {
                _clock = null;
                Physics.TryGetCollision(_model.Guid, default, out CollisionInfo info);
                float hullY = _hull!.Transform!.LocalPosition.y, speed = _hull.GetComponent<RigidBody>()!.Velocity.Length();
                float rest = -info.BoundsMin.y;
                Debug.Log($"[PhysicsHull] {(MathF.Abs(hullY - rest) < 0.35f + info.BoundsMax.y - info.BoundsMin.y && hullY > -0.05f && speed < 0.2f ? "PASS" : "FAIL")} hull body rests at y {hullY:F2} (speed {speed:F2}, model bottom {info.BoundsMin.y:F2})");
                float ballY = _ball!.Transform!.LocalPosition.y;
                Debug.Log($"[PhysicsHull] {(_caught ? "PASS" : "FAIL")} sphere {(_caught ? "came to rest on" : "never rested on")} the scaled triangle mesh (now at y {ballY:F2}; mesh spans y {2.0f + info.BoundsMin.y * 5.0f:F2} .. {2.0f + info.BoundsMax.y * 5.0f:F2})");
            }
        }
    }

    // XG_PHYSICS_TEST=hulledit with XG_PHYSICS_TEST_MODEL=<Assets/...fbx or engine/meshes/...> (XG_PHYSICS_TEST_COLLISION=
    // none|convex|mesh|keep, default convex; keep leaves the import settings alone): sets the model's collision import mode, authors a floor and a dynamic ColliderMesh (convex hull)
    // scene actor in edit mode, then plays and logs after 3 s whether the hull fell.
    internal static class PhysicsHullEditSmoke
    {
        static int _editFrames;
        static Actor? _hull;
        static System.Diagnostics.Stopwatch? _clock;
        static bool _done;

        public static void Update()
        {
            if (_done || Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") != "hulledit" || Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_MODEL") is not { Length: > 0 } path)
                return;
            if (!PlayMode.IsActive)
            {
                ++_editFrames;
                if (ProjectService.Assets is not { } assets)
                    return;
                if (_editFrames == 10 && Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_COLLISION") != "keep")
                {
                    string mode = Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_COLLISION") ?? "convex";
                    xg.editor.AssetMeta meta = xg.editor.AssetMetaStore.Read(assets.FullPath(path));
                    System.Text.Json.Nodes.JsonObject import = meta.Importer["import"] as System.Text.Json.Nodes.JsonObject ?? new();
                    if (mode == "none")
                        import.Remove("collision");
                    else
                        import["collision"] = new System.Text.Json.Nodes.JsonObject { ["mode"] = mode, ["maxHullVertices"] = 32 };
                    if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_MESHMODE") is { Length: > 0 } meshMode && meshMode.Split(':') is { Length: 2 } bits)
                    {
                        if (import["collision"] is not System.Text.Json.Nodes.JsonObject collision)
                            import["collision"] = collision = new System.Text.Json.Nodes.JsonObject { ["mode"] = "none", ["maxHullVertices"] = 32 };
                        collision["meshes"] = new System.Text.Json.Nodes.JsonObject { [bits[0]] = new System.Text.Json.Nodes.JsonObject { ["mode"] = bits[1] } };
                    }
                    assets.SetImportSettings(path, (System.Text.Json.Nodes.JsonObject)import.DeepClone());
                    assets.BuildAll();
                    Debug.Log($"[PhysicsHullEdit] Collision mode {mode} for {path}");
                }
                else if (_editFrames == 20)
                {
                    Actor floor = SceneManager.CreateActor("EditFloor")!;
                    floor.AddTransform().LocalPosition = new Vector3(0, -0.5f, 0);
                    floor.AddComponent<ColliderShape>().Size = new Vector3(80, 1, 80);
                    _hull = SceneManager.CreateActor("EditHull")!;
                    _hull.AddTransform().LocalPosition = new Vector3(0, 3, 0);
                    ColliderMesh hull = _hull.AddComponent<ColliderMesh>();
                    hull.Mode = ColliderMeshMode.ConvexHull;
                    hull.Mesh = AssetReference.FromText(xg.editor.EngineAssets.IsEnginePath(path) ? xg.editor.EngineAssets.GuidOf(path) : assets.GuidOf(path));
                    var items = xg.editor.AssetBrowser.Current?.CollisionItemsOf(hull.Mesh.ToString());
                    Debug.Log($"[PhysicsHullEdit] collision items: {string.Join(" ", items?.Select(i => $"{i.Mesh}={i.ItemGuid[..8]}(hull {i.Summary.HullPoints}, tris {i.Summary.MeshTriangles})") ?? Array.Empty<string>())}");
                    if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST_ITEM") is { Length: > 0 } itemMesh)
                    {
                        string? itemGuid = items?.FirstOrDefault(i => i.Mesh == itemMesh).ItemGuid;
                        Debug.Log($"[PhysicsHullEdit] {(itemGuid is null ? "FAIL no" : "PASS found the")} collision item of {itemMesh}");
                        if (itemGuid is not null)
                            hull.MeshItem = new ResourceGUID(Convert.ToUInt64(itemGuid[..16], 16), Convert.ToUInt64(itemGuid[16..], 16));
                    }
                    _hull.AddComponent<RigidBody>();
                }
                else if (_editFrames == 40)
                {
                    Debug.Log($"[PhysicsHullEdit] edit mode: {Physics.Stats.Bodies} bodies");
                    PlayMode.Play();
                }
                return;
            }
            _clock ??= System.Diagnostics.Stopwatch.StartNew();
            if (_clock.Elapsed.TotalSeconds < 3.0 || _hull is null)
                return;
            _done = true;
            float y = _hull.Transform!.LocalPosition.y;
            Debug.Log($"[PhysicsHullEdit] {(y < 2.5f ? "PASS" : "FAIL")} the dynamic hull is at y {y:F2} after 3 s of play (started at 3), {Physics.Stats.Bodies} bodies");
            PlayMode.Stop();
        }
    }

    internal static class PhysicsSmoke
    {
        static Actor? _ground;
        static Actor? _ball;
        static System.Diagnostics.Stopwatch? _clock;
        static bool _checkedPlay;
        static int _editFrames;
        static int _failures;

        static void Check(string label, bool ok)
        {
            if (!ok)
                _failures++;
            Debug.Log($"[PhysicsManaged] {(ok ? "PASS" : "FAIL")} {label}");
        }

        public static void Init()
        {
            if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") != "managed")
                return;
            _ground = Actor.Create("PhysicsGround");
            _ground.AddTransform().LocalPosition = new Vector3(0, -0.5f, 0);
            _ground.AddComponent<ColliderShape>().Size = new Vector3(20, 1, 20);
            _ball = Actor.Create("PhysicsBall");
            _ball.AddTransform().LocalPosition = new Vector3(0, 1.5f, 0);
            ColliderShape sphere = _ball.AddComponent<ColliderShape>();
            sphere.Shape = ColliderPrimitive.Sphere;
            sphere.Radius = 0.5f;
            RigidBody body = _ball.AddComponent<RigidBody>();
            _ball.AddComponent<PhysicsProbe>();
            Check($"backend {Physics.BackendName}, fixed step {Physics.FixedDeltaTime:F4}", Physics.IsAvailable && MathF.Abs(Physics.FixedDeltaTime - 1.0f / 60.0f) < 1e-5f);
            Check($"RigidBody defaults (mass {body.Mass}, gravity {body.GravityFactor}, {body.MotionType})",
                body.Mass == 1.0f && body.GravityFactor == 1.0f && body.MotionType == PhysicsMotionType.Dynamic);
        }

        static int _settingsFrames;

        // XG_PHYSICS_TEST=settings (with a project whose ProjectSettings/Physics.json sets them): logs what reached the
        // engine 120 frames in.
        static void CheckSettings()
        {
            if (++_settingsFrames != 120)
                return;
            xg.editor.PhysicsProjectSettings file = PhysicsRuntime.Current;
            Vector3 gravity = Physics.Gravity;
            Check($"gravity {gravity} from Physics.json", MathF.Abs(gravity.y - file.Gravity[1]) < 1e-4f && MathF.Abs(gravity.x - file.Gravity[0]) < 1e-4f);
            Check($"fixed step {Physics.FixedDeltaTime:F4} = 1/{file.FixedUpdateHz}, max steps {Physics.MaxFixedSteps}",
                MathF.Abs(Physics.FixedDeltaTime - 1.0f / file.FixedUpdateHz) < 1e-6f && Physics.MaxFixedSteps == file.MaxFixedSteps);
            bool matrix = true;
            for (uint a = 0; a < xg.editor.PhysicsProjectSettings.LayerCount; a++)
                for (uint b = 0; b < xg.editor.PhysicsProjectSettings.LayerCount; b++)
                    matrix &= Physics.GetLayerCollision(a, b) == file.Collides((int)a, (int)b);
            Check($"layer matrix matches ({file.LayerName(1)} with itself: {Physics.GetLayerCollision(1, 1)})", matrix);
            PhysicsSettings native = Physics.GetSettings();
            Check($"solver {native.VelocitySteps}/{native.PositionSteps}, sleep {native.AllowSleep}",
                native.VelocitySteps == file.VelocitySteps && native.PositionSteps == file.PositionSteps && (native.AllowSleep != 0) == file.AllowSleep);
            Debug.Log($"[PhysicsManaged] settings done, {_failures} failure(s)");
        }

        public static void Update()
        {
            if (Environment.GetEnvironmentVariable("XG_PHYSICS_TEST") == "settings")
                CheckSettings();
            if (_ball is null)
                return;
            if (!_checkedPlay)
            {
                if (PlayMode.State != PlayState.Playing)
                    return;
                _clock ??= System.Diagnostics.Stopwatch.StartNew();
                if (_clock.Elapsed.TotalSeconds < 1.5)
                    return;
                _checkedPlay = true;
                double seconds = _clock.Elapsed.TotalSeconds;
                float y = _ball.Transform!.LocalPosition.y;
                Check($"ball rests at y {y:F3} (expected 0.5)", y > 0.45f && y < 0.55f);
                double rate = PhysicsProbe.FixedCalls / seconds;
                Check($"{PhysicsProbe.FixedCalls} fixed updates in {seconds:F2} s = {rate:F1} per second", rate > 55 && rate < 65);
                Check($"{PhysicsProbe.Contacts} contact begin(s), other is the ground", PhysicsProbe.Contacts >= 1 && PhysicsProbe.LastOther.Value == _ground!.ID.Value);
                bool hit = Physics.Raycast(new Vector3(0, 5, 0), new Vector3(0, -1, 0), out PhysicsHit result);
                Check($"ray down hits the ball at y {result.Point.y:F3}", hit && result.Actor.Value == _ball.ID.Value && MathF.Abs(result.Point.y - 1.0f) < 0.06f);
                Vector3 velocity = _ball.GetComponent<RigidBody>()!.Velocity;
                Check($"ball speed {velocity.Length():F3} at rest", velocity.Length() < 0.1f);
                PlayMode.Stop();
                return;
            }
            if (PlayMode.State != PlayState.Edit || ++_editFrames != 10)
                return;
            float restored = _ball.Transform!.LocalPosition.y;
            Check($"ball back at y {restored:F3} after Stop", MathF.Abs(restored - 1.5f) < 1e-4f);
            Check($"{Physics.Stats.Bodies} bodies rebuilt after Stop", Physics.Stats.Bodies == 2);
            Debug.Log($"[PhysicsManaged] done, {_failures} failure(s)");
        }
    }

    internal static unsafe class ModelSmoke
    {
        static ResourceHandle _handle;
        static bool _waiting;
        static int _frames;

        public static void Init()
        {
            string? path = Environment.GetEnvironmentVariable("XG_RESOURCE_TEST_MODEL");
            if (string.IsNullOrEmpty(path) || xgEditor.CoreCLR.ProjectService.Assets is not { } assets)
                return;
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            assets.BuildAll();
            string? guid = assets.GuidOf(path);
            uint type = Resources.FindType(Resources.ModelType);
            xg.editor.AssetBuildManifest? manifest = guid is null ? null : assets.Pipeline.ManifestOf(guid);
            Debug.Log($"[Models] test: built {path} in {clock.ElapsedMilliseconds} ms: {(manifest?.Error ?? string.Join(" ", manifest?.Tags ?? new List<string>()))}");
            if (guid is null || type == 0 || manifest is null || manifest.Error is not null)
            {
                Debug.LogWarning($"[Models] test: no model for {path} (guid {guid ?? "none"}, type {type})");
                return;
            }
            ResourceID id = ResourceID.Parse(guid);
            _handle = Resources.Acquire(type, id);
            _waiting = true;
            Debug.Log($"[Models] test: acquired {id}, state {_handle.State}");
        }

        public static void Update()
        {
            if (!_waiting)
                return;
            ++_frames;
            ResourceState state = _handle.State;
            if (state == ResourceState.Pending)
                return;
            _waiting = false;
            if (state != ResourceState.Ready || !Resources.GetModel(_handle, out ModelInfo info))
            {
                Debug.LogWarning($"[Models] test: {state} after {_frames} frame(s)");
                return;
            }
            float height = info.BoundsMax[1] - info.BoundsMin[1];
            float extent = Math.Max(height, Math.Max(info.BoundsMax[0] - info.BoundsMin[0], info.BoundsMax[2] - info.BoundsMin[2]));
            float scale = extent > 0.0f ? 2.0f / extent : 1.0f;
            float[] place =
            {
                scale, 0, 0, 0,
                0, scale, 0, 0,
                0, 0, scale, 0,
                -2.0f - (info.BoundsMin[0] + info.BoundsMax[0]) * 0.5f * scale, -info.BoundsMin[1] * scale, -(info.BoundsMin[2] + info.BoundsMax[2]) * 0.5f * scale, 1,
            };
            SceneViews.Draw[] draws = new SceneViews.Draw[info.PartCount];
            long triangles = 0;
            for (int i = 0; i < info.PartCount; i++)
            {
                if (!Resources.GetModelPart(_handle, i, out ModelPartInfo part))
                    continue;
                triangles += part.TriangleCount;
                draws[i].Mesh = part.Mesh;
                for (int row = 0; row < 4; row++)
                    for (int column = 0; column < 4; column++)
                    {
                        float sum = 0.0f;
                        for (int k = 0; k < 4; k++)
                            sum += part.World[row * 4 + k] * place[k * 4 + column];
                        draws[i].World[row * 4 + column] = sum;
                    }
            }
            Debug.Log($"[Models] test: Ready after {_frames} frame(s): {info.PartCount} part(s), {triangles} triangle(s), {info.NodeCount} node(s), " +
                $"bounds {info.BoundsMin[0]:0.##},{info.BoundsMin[1]:0.##},{info.BoundsMin[2]:0.##} .. {info.BoundsMax[0]:0.##},{info.BoundsMax[1]:0.##},{info.BoundsMax[2]:0.##}");
            foreach (ScenePanel panel in xg.imui.ImUI.RegisteredPanels.OfType<ScenePanel>())
                panel.SetDraws(draws);
        }
    }

    // Test hook (XG_RESOURCE_TEST_MATERIAL=<model path>:<material path>[:edit=<param>=<x,y,z,w>]): builds both assets,
    // creates "MeshRenderer Test" (Transform + MeshRenderer) at x = +2, two units tall, and logs [Draw] lines; edit=
    // rewrites the material after 120 frames to show the rebuilt material in the views.
    internal static unsafe class MaterialSmoke
    {
        static Actor? _actor;
        static ResourceHandle _model;
        static bool _placed;
        static int _frames;
        static string? _materialPath;
        static string? _edit;

        public static void Init()
        {
            string? spec = Environment.GetEnvironmentVariable("XG_RESOURCE_TEST_MATERIAL");
            if (string.IsNullOrEmpty(spec) || xgEditor.CoreCLR.ProjectService.Assets is not { } assets)
                return;
            string[] parts = spec.Split(':');
            if (parts.Length < 2)
                return;
            _materialPath = parts[1];
            _edit = parts.Length > 2 && parts[2].StartsWith("edit=", StringComparison.Ordinal) ? parts[2][5..] : null;
            assets.BuildAll();
            foreach (string path in new[] { parts[0], parts[1] })
            {
                string? guid = assets.GuidOf(path);
                xg.editor.AssetBuildManifest? manifest = guid is null ? null : assets.Pipeline.ManifestOf(guid);
                Debug.Log($"[Draw] test: {path}: {(guid is null ? "no asset" : manifest?.Error ?? string.Join(" ", manifest?.Tags ?? new List<string>()))}");
            }
            if (xg.editor.MaterialAsset.IsMaterial(parts[1]) && assets.GuidOf(parts[1]) is string materialGuid)
            {
                xg.editor.MaterialAsset material = xg.editor.MaterialAsset.Read(assets.FullPath(parts[1]));
                string? shaderPath = assets.PathOf(material.Shader);
                if (shaderPath is not null && assets.Pipeline.ManifestOf(material.Shader) is { } shaderManifest)
                    Debug.Log($"[Draw] test: shader {shaderPath}: {shaderManifest.Error ?? string.Join(" ", shaderManifest.Tags)}");
            }
            _actor = Actor.Create("MeshRenderer Test");
            _actor.AddTransform();
            MeshRenderer renderer = _actor.AddComponent<MeshRenderer>();
            renderer.Model = AssetReference.FromText(assets.GuidOf(parts[0]));
            renderer.Material = AssetReference.FromText(assets.GuidOf(parts[1]));
            uint modelType = Resources.FindType(Resources.ModelType);
            if (modelType != 0 && !renderer.Model.IsNone)
                _model = Resources.Acquire(modelType, new ResourceID(renderer.Model.Guid));
            Debug.Log($"[Draw] test: created {_actor.Name} with model {renderer.Model} and material {renderer.Material}");
        }

        public static void Update()
        {
            if (_actor is null)
                return;
            ++_frames;
            if (!_placed && _model.State == ResourceState.Ready && Resources.GetModel(_model, out ModelInfo info))
            {
                _placed = true;
                float extent = Math.Max(info.BoundsMax[1] - info.BoundsMin[1], Math.Max(info.BoundsMax[0] - info.BoundsMin[0], info.BoundsMax[2] - info.BoundsMin[2]));
                float scale = extent > 0.0f ? 2.0f / extent : 1.0f;
                Transform transform = _actor.Transform!;
                transform.LocalScale = new Vector3(scale, scale, scale);
                transform.LocalPosition = new Vector3(2.0f - (info.BoundsMin[0] + info.BoundsMax[0]) * 0.5f * scale, -info.BoundsMin[1] * scale,
                    -(info.BoundsMin[2] + info.BoundsMax[2]) * 0.5f * scale);
                _model.Dispose();
            }
            if (_frames == 60 || _frames == 300)
            {
                int draws = MeshRenderer.DrawCount(out int materialDraws);
                Debug.Log($"[Draw] test: frame {_frames}: {draws} draw(s), {materialDraws} with a resolved material");
            }
            if (_frames == 120 && _edit is not null && _materialPath is not null && xgEditor.CoreCLR.ProjectService.Assets is { } assets)
            {
                string[] pair = _edit.Split('=');
                xg.editor.MaterialAsset material = xg.editor.MaterialAsset.Read(assets.FullPath(_materialPath));
                float[] value = pair[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).Concat(new float[4]).Take(4).ToArray();
                material.Params[pair[0]] = value;
                material.Write(assets.FullPath(_materialPath));
                assets.RequestBuild(_materialPath);
                Debug.Log($"[Draw] test: edited {_materialPath}: {pair[0]} = {pair[1]}");
            }
        }
    }

    // Test hook (XG_RESOURCE_TEST_ARCHETYPE=<model path>[:<material path>]): creates <model>.xco next to the model when it's
    // missing (one Mesh Object per mesh, the material on every part, plus a "Muzzle" proxy one unit above the root),
    // builds it, creates "ArchetypeDriver Test" (Transform + ArchetypeDriver) at the origin, two units tall, and logs
    // [Archetypes] lines: the build, the draw counts and the Muzzle proxy's world position.
    internal static unsafe class ArchetypeSmoke
    {
        static Actor? _actor;
        static ArchetypeDriver? _driver;
        static ResourceHandle _model;
        static bool _placed;
        static int _frames;
        static string? _actorName;

        public static void Init()
        {
            string? spec = Environment.GetEnvironmentVariable("XG_RESOURCE_TEST_ARCHETYPE");
            if (string.IsNullOrEmpty(spec) || ProjectService.Assets is not { } assets)
                return;
            string[] parts = spec.Split(':');
            string modelPath = parts[0];
            assets.BuildAll();
            string objectPath = modelPath[..^Path.GetExtension(modelPath).Length] + xg.editor.ArchetypeAsset.Extension;
            if (assets.GuidOf(objectPath) is null)
            {
                if (AssetTemplates.CreateArchetypeFromModel(modelPath) is not string created)
                {
                    Debug.LogError($"[Archetypes] test: could not create an object from {modelPath}");
                    return;
                }
                objectPath = created;
                xg.editor.ArchetypeAsset asset = xg.editor.ArchetypeAsset.Read(assets.FullPath(objectPath));
                string? material = parts.Length > 1 && parts[1] != "actors" ? assets.GuidOf(parts[1]) : null;
                foreach (xg.editor.ArchetypeNodeAsset node in asset.Objects)
                    foreach (xg.editor.ArchetypePartAsset part in node.Parts)
                        part.Material = material ?? string.Empty;
                xg.editor.ArchetypeNodeAsset root = asset.Objects[0];
                asset.Objects.Add(new xg.editor.ArchetypeNodeAsset
                {
                    Id = xg.editor.AssetMeta.NewGuid(), Name = "Muzzle", Kind = xg.editor.ArchetypeNodeKind.Proxy,
                    Expose = xg.editor.ArchetypeNodeExpose.Proxy, Parent = root.Id, Position = new[] { 0.0f, 1.0f, 0.0f },
                });
                asset.Write(assets.FullPath(objectPath));
                assets.Refresh();
                Debug.Log($"[Archetypes] test: created {objectPath} with {asset.Objects.Count} Objects");
            }
            if (parts.Contains("actors"))
            {
                xg.editor.ArchetypeAsset asset = xg.editor.ArchetypeAsset.Read(assets.FullPath(objectPath));
                xg.editor.ArchetypeNodeAsset? body = asset.Objects.FirstOrDefault(o => o.Kind == xg.editor.ArchetypeNodeKind.Mesh);
                if (body is not null)
                {
                    body.Expose = xg.editor.ArchetypeNodeExpose.Actor;
                    body.Components = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
                    {
                        ["id"] = "a0a0a0a0a0a0a0a0",
                        ["type"] = "xgEditor.CoreCLR.HookComponent, xgEditor.CoreCLR",
                        ["fields"] = new System.Text.Json.Nodes.JsonObject { ["Ammo"] = new System.Text.Json.Nodes.JsonObject { ["type"] = "System.Int32", ["value"] = 7 } },
                    });
                    asset.Write(assets.FullPath(objectPath));
                    _actorName = body.Name;
                    Debug.Log($"[Archetypes] test: exposed {body.Name} as an actor with an authored HookComponent (Ammo 7)");
                }
            }
            assets.RequestBuild(objectPath);
            assets.BuildAll();
            string? guid = assets.GuidOf(objectPath);
            xg.editor.AssetBuildManifest? manifest = guid is null ? null : assets.Pipeline.ManifestOf(guid);
            Debug.Log($"[Archetypes] test: {objectPath}: {(guid is null ? "no asset" : manifest?.Error ?? string.Join(" ", manifest?.Tags ?? new List<string>()))}");
            _actor = Actor.Create("ArchetypeDriver Test");
            _actor.AddTransform();
            _driver = _actor.AddComponent<ArchetypeDriver>();
            _driver.Archetype = AssetReference.FromText(guid);
            uint modelType = Resources.FindType(Resources.ModelType);
            string? modelGuid = assets.GuidOf(modelPath);
            if (modelType != 0 && ResourceID.TryParse(modelGuid, out ResourceID modelId))
                _model = Resources.Acquire(modelType, modelId);
            Debug.Log($"[Archetypes] test: created {_actor.Name} driving {_driver.Archetype}");
        }

        public static void Update()
        {
            if (_actor is null || _driver is null)
                return;
            ++_frames;
            if (!_placed && _model.State == ResourceState.Ready && Resources.GetModel(_model, out ModelInfo info))
            {
                _placed = true;
                float extent = Math.Max(info.BoundsMax[1] - info.BoundsMin[1], Math.Max(info.BoundsMax[0] - info.BoundsMin[0], info.BoundsMax[2] - info.BoundsMin[2]));
                float scale = extent > 0.0f ? 2.0f / extent : 1.0f;
                Transform transform = _actor.Transform!;
                transform.LocalScale = new Vector3(scale, scale, scale);
                transform.LocalPosition = new Vector3(-(info.BoundsMin[0] + info.BoundsMax[0]) * 0.5f * scale, -info.BoundsMin[1] * scale,
                    -(info.BoundsMin[2] + info.BoundsMax[2]) * 0.5f * scale);
                _model.Dispose();
            }
            if (_frames == 60 || _frames == 300)
            {
                int draws = ArchetypeDriver.DrawCount(out int ready);
                string proxy = _driver.TryGetProxy("Muzzle", out TransformData muzzle)
                    ? $"Muzzle at ({muzzle.PositionX:0.###}, {muzzle.PositionY:0.###}, {muzzle.PositionZ:0.###})"
                    : "no Muzzle";
                Debug.Log($"[Archetypes] test: frame {_frames}: {draws} draw(s), {ready} ready archetype(s), {proxy}");
                if (_actorName is not null)
                {
                    ActorID composed = _driver.GetCompositionActor(_actorName);
                    List<object> components = new();
                    if (composed.Value != 0)
                        ActorTree.GetComponents(composed, components);
                    string weapon = components.OfType<HookComponent>().FirstOrDefault() is HookComponent sample ? $"HookComponent Ammo {sample.Ammo}" : "no HookComponent";
                    Debug.Log($"[Archetypes] test: Composition Actor {_actorName} = {composed.Value} (parent {ActorTree.GetParent(composed)?.Value ?? 0}, owner {ArchetypeDriver.CompositionOwner(composed).Value}, driver {_actor.ID.Value}), {components.Count} component(s), {weapon}");
                }
            }
        }
    }

    // Test hooks only (XG_RESOURCE_TEST_ARCHETYPE=<model>:actors, XG_SCENE_TEST): the component they author on a
    // Composition Actor. Internal, so Add Component never lists it.
    internal sealed class HookComponent
    {
        public int Ammo;
    }

    // Test hook (XG_RENDER_FEATURE_TEST=managed[,throw|,misuse|,half][,compute][,post][,types], cross[,types] or
    // sample,managed[,off]): the
    // managed twin of the native grayscale feature type (xgGameKernel). managed registers the "editor.Grayscale" type and
    // adds an instance that turns Scene and Game views gray with engine/assets/shaders/pass.grayscale.hlsl (throw: its
    // setup throws; misuse: it publishes through its read-only slot; either way it is disabled; half: its Amount setting
    // goes to 0.5 once added; compute: the same look from a compute pass with engine/assets/shaders/pass.grayscale.compute.hlsl;
    // post: the instance goes in AfterPost, after the output transform; history: "editor.TemporalBlend" instead, which
    // moves a history texture halfway towards the view colour each frame with engine/assets/shaders/pass.temporal.hlsl
    // and shows it, so a static view converges to its plain capture only when the history carries over). cross adds an instance of the native "kernel.Grayscale" type instead, once xgGameKernel
    // registered it. sample,managed adds instances of SampleGame's sample.ColorAdjust and sample.Vignette (registered by
    // that project's scripts) with the same settings and steps as the native sample test. types lists every registered
    // type. Logs [RenderFeature] lines.
    internal static class RenderFeatureSmoke
    {
        private const string GrayscaleShaderGuid = "018d9343486d413999b851bfc7d3eff0";
        private const string ComputeGrayscaleShaderGuid = "0397c02dff62427e9b50c1ab4ea968b8";
        private const string TemporalShaderGuid = "d4a99918ea634c4bbb5a1277335993f1";

        private readonly struct GrayscaleConstants(uint input0, float strength, uint input1 = 0)
        {
            public readonly uint Input0 = input0, Input1 = input1, Input2 = 0, Input3 = 0;
            public readonly float Strength = strength, Param1 = 0.0f, Param2 = 0.0f, Param3 = 0.0f;
        }

        private struct GrayscaleSettings
        {
            [Setting(Min = 0.0f, Max = 1.0f)]
            public float Amount;

            public GrayscaleSettings()
            {
                Amount = 1.0f;
            }
        }

        [RenderFeature("editor.Grayscale", DisplayName = "Grayscale (managed)", Default = RenderGap.AfterOpaque, Views = RenderViewKinds.Scene | RenderViewKinds.Game, Icon = "Image")]
        private sealed class Grayscale : RenderFeature<GrayscaleSettings>
        {
            [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
            public RenderSlot Target { get; private set; }

            [Slot(RenderSlotAccess.Read, Format = RenderFormatClass.Color)]
            public RenderSlot Source { get; private set; }

            public ulong Shader;
            public bool Throw;
            public bool Misuse;
            public bool Compute;

            protected override void Setup(RenderFeatureBuilder builder)
            {
                if (Throw)
                    throw new InvalidOperationException("RenderFeatureSmoke: the grayscale setup throws on purpose");
                float amount = Settings.Amount;
                if (Shader == 0 || amount <= 0.0f)
                    return;
                RenderTexture color = builder.Get(Target);
                RenderTexture gray = builder.CreateTexture("Grayscale");
                if (Compute)
                {
                    RenderPassBuilder compute = builder.AddComputePass("Grayscale");
                    compute.Read(color);
                    gray = compute.WriteStorage(gray, RenderLoad.DontCare);
                    ulong computeShader = Shader;
                    RenderTexture output = gray;
                    compute.SetExecute(commands =>
                    {
                        GrayscaleConstants constants = new(commands.TextureIndex(color), amount, commands.StorageIndex(output));
                        commands.BindShader(computeShader);
                        commands.PushConstants(constants);
                        commands.DispatchOverTarget(8);
                    });
                    builder.Set(Target, builder.Copy("CopyBack", gray, color));
                    return;
                }
                RenderPassBuilder pass = builder.AddPass("Grayscale");
                pass.Read(color);
                gray = pass.WriteColor(gray, RenderLoad.DontCare);
                ulong shader = Shader;
                pass.SetExecute(commands =>
                {
                    GrayscaleConstants constants = new(commands.TextureIndex(color), amount);
                    commands.BindShader(shader);
                    commands.PushConstants(constants);
                    commands.DrawFullscreen();
                });
                builder.Set(Misuse ? Source : Target, builder.Copy("CopyBack", gray, color));
            }
        }

        [RenderFeature("editor.TemporalBlend", DisplayName = "Temporal Blend (managed)", Default = RenderGap.BeforePost, Views = RenderViewKinds.Scene | RenderViewKinds.Game, Icon = "Image")]
        private sealed class TemporalBlend : RenderFeature
        {
            [Slot(RenderSlotAccess.ReadWrite, Format = RenderFormatClass.Color)]
            public RenderSlot Target { get; private set; }

            public ulong Shader;
            public float Amount = 0.5f;
            public int Restarts;
            public int Blends;

            protected override void Setup(RenderFeatureBuilder builder)
            {
                RenderTexture color = builder.Get(Target);
                if (Shader == 0 || !builder.History("Accumulated", out RenderTexture current, out RenderTexture previous, 1.0f, hdr: true))
                    return;
                if (!previous.IsValid)
                {
                    ++Restarts;
                    current = builder.Copy("Seed", color, current);
                }
                else
                {
                    ++Blends;
                    RenderPassBuilder pass = builder.AddPass("Blend");
                    pass.Read(color);
                    pass.Read(previous);
                    current = pass.WriteColor(current, RenderLoad.DontCare);
                    ulong shader = Shader;
                    float amount = Amount;
                    RenderTexture last = previous;
                    pass.SetExecute(commands =>
                    {
                        GrayscaleConstants constants = new(commands.TextureIndex(color), amount, commands.TextureIndex(last));
                        commands.BindShader(shader);
                        commands.PushConstants(constants);
                        commands.DrawFullscreen();
                    });
                }
                builder.Set(Target, builder.Copy("Resolve", current, color));
            }
        }

        static ResourceHandle _handle;
        static Grayscale? _feature;
        static TemporalBlend? _temporal;
        static bool _history;
        static ulong _crossFeature;
        static bool _cross;
        static bool _throw;
        static bool _misuse;
        static bool _types;
        static bool _half;
        static bool _compute;
        static bool _post;
        static bool _sample;
        static int _sampleStart = -1;
        static bool _off;
        static bool _runtime;
        static string _runtimePipeline = string.Empty;
        static xg.editor.PipelineAsset? _runtimeDraft;
        static ulong _adjust;
        static ulong _vignette;
        static int _frame = -1;
        static int _stateFrame;

        public static void Init()
        {
            string? mode = Environment.GetEnvironmentVariable("XG_RENDER_FEATURE_TEST");
            if (mode is null)
                return;
            _cross = mode.StartsWith("cross", StringComparison.Ordinal);
            _sample = mode.StartsWith("sample", StringComparison.Ordinal) && mode.Contains("managed", StringComparison.Ordinal);
            if (!_cross && !_sample && !mode.StartsWith("managed", StringComparison.Ordinal))
                return;
            _half = mode.Contains("half", StringComparison.Ordinal);
            _compute = mode.Contains("compute", StringComparison.Ordinal);
            _post = mode.Contains("post", StringComparison.Ordinal);
            _off = mode.Contains("off", StringComparison.Ordinal);
            _throw = mode.Contains("throw", StringComparison.Ordinal);
            _misuse = mode.Contains("misuse", StringComparison.Ordinal);
            _types = mode.Contains("types", StringComparison.Ordinal);
            _runtime = mode.Contains("runtime", StringComparison.Ordinal);
            _history = mode.Contains("history", StringComparison.Ordinal);
            _frame = 0;
        }

        public static void Update()
        {
            if (_frame < 0)
                return;
            int frame = _frame++;
            if (_sample)
            {
                UpdateSample(frame);
                return;
            }
            if (_runtime)
            {
                UpdateRuntime(frame);
                return;
            }
            if (_cross)
            {
                if (_crossFeature == 0 && frame > 10 && RenderFeatures.FindType("kernel.Grayscale") != 0)
                {
                    _crossFeature = RenderFeatures.Add("kernel.Grayscale", new RenderFeatureOptions { Name = "FromManaged" });
                    Debug.Log($"[RenderFeature] managed {(_crossFeature != 0 ? "added" : "failed to add")} an instance of kernel.Grayscale");
                    _stateFrame = frame + 60;
                }
                else if (_crossFeature != 0 && frame == _stateFrame)
                {
                    Debug.Log($"[RenderFeature] kernel.Grayscale/FromManaged is {RenderFeatures.GetState(_crossFeature).ToString().ToLowerInvariant()}");
                    Finish();
                }
                else if (frame > 600)
                {
                    Debug.LogError("[RenderFeature] kernel.Grayscale was never registered (run with XG_RENDER_FEATURE_TEST=cross)");
                    _frame = -1;
                }
                return;
            }
            if (frame == 10)
            {
                uint type = Resources.FindType(Resources.ShaderType);
                if (type == 0)
                {
                    Debug.LogError("[RenderFeature] no shader resources");
                    _frame = -1;
                    return;
                }
                _handle = Resources.Acquire(type, ResourceID.Parse(_history ? TemporalShaderGuid : _compute ? ComputeGrayscaleShaderGuid : GrayscaleShaderGuid));
            }
            else if (_history)
            {
                UpdateHistory(frame);
            }
            else if (frame > 10 && _feature is null)
            {
                ResourceState state = _handle.State;
                if (state == ResourceState.Pending)
                    return;
                ulong shader = state == ResourceState.Ready ? Resources.GetShader(_handle) : 0;
                if (shader == 0)
                {
                    Debug.LogError("[RenderFeature] the grayscale pass shader didn't load (engine data built?)");
                    _frame = -1;
                    return;
                }
                _feature = new Grayscale { Shader = shader, Throw = _throw, Misuse = _misuse, Compute = _compute };
                bool added = RenderFeatures.Add(_feature, _post ? new RenderFeatureOptions { Gap = RenderGap.AfterPost } : null);
                Debug.Log($"[RenderFeature] managed {(_compute ? "compute " : string.Empty)}grayscale {(added ? "added" : "failed to add")} (shader {shader}, {_feature.Target}, {_feature.Source}{(_post ? ", AfterPost" : string.Empty)})");
                if (_half && added)
                {
                    _feature.Settings = new GrayscaleSettings { Amount = 0.5f };
                    Debug.Log($"[RenderFeature] managed grayscale Amount={_feature.Settings.Amount} (native {Describe(_feature.Handle)})");
                }
                _stateFrame = frame + 60;
            }
            else if (_feature is not null && frame == _stateFrame)
            {
                Debug.Log($"[RenderFeature] managed grayscale is {_feature.State.ToString().ToLowerInvariant()}");
                Finish();
            }
        }

        private static void UpdateHistory(int frame)
        {
            if (frame <= 10)
                return;
            if (_temporal is null)
            {
                ResourceState state = _handle.State;
                if (state == ResourceState.Pending)
                    return;
                ulong shader = state == ResourceState.Ready ? Resources.GetShader(_handle) : 0;
                if (shader == 0)
                {
                    Debug.LogError("[RenderFeature] the temporal pass shader didn't load (engine data built?)");
                    _frame = -1;
                    return;
                }
                _temporal = new TemporalBlend { Shader = shader };
                bool added = RenderFeatures.Add(_temporal);
                Debug.Log($"[RenderFeature] managed temporal blend {(added ? "added" : "failed to add")} (shader {shader}, {_temporal.Target})");
                _stateFrame = frame + 120;
            }
            else if (frame == _stateFrame)
            {
                Debug.Log($"[RenderFeature] managed temporal blend is {_temporal.State.ToString().ToLowerInvariant()}: {_temporal.Restarts} restart(s), {_temporal.Blends} blend(s)");
                Finish();
            }
        }

        private static void UpdateSample(int frame)
        {
            if (_sampleStart < 0)
            {
                if (RenderFeatures.FindType("sample.ColorAdjust") == 0 || RenderFeatures.FindType("sample.Vignette") == 0)
                {
                    if (frame > 1800)
                    {
                        Debug.LogError("[RenderFeature] the SampleGame feature types never registered (open samples/SampleGame)");
                        _frame = -1;
                    }
                    return;
                }
                _sampleStart = frame;
                RenderFeatureOptions options = new() { Views = RenderViewKinds.Scene | RenderViewKinds.Game };
                _adjust = RenderFeatures.Add("sample.ColorAdjust", options);
                _vignette = RenderFeatures.Add("sample.Vignette", options);
                if (_adjust == 0 || _vignette == 0)
                {
                    Debug.LogError("[RenderFeature] the SampleGame feature types couldn't be added from the editor module");
                    _frame = -1;
                    return;
                }
                RenderFeatures.SetSetting(_adjust, "Exposure", 0.5f);
                RenderFeatures.SetSetting(_adjust, "Contrast", 0.25f);
                RenderFeatures.SetSetting(_adjust, "Saturation", -0.5f);
                RenderFeatures.SetSetting(_adjust, "ColorFilter", new Color(1.0f, 0.9f, 0.8f, 1.0f));
                RenderFeatures.SetSetting(_vignette, "Intensity", 0.6f);
                RenderFeatures.SetSetting(_vignette, "Color", 0.1f, 0.0f, 0.2f);
                LogSample();
            }
            else if (frame == _sampleStart + 60)
            {
                if (_off)
                {
                    RenderFeatures.SetSetting(_adjust, "Exposure", 0.0f);
                    RenderFeatures.SetSetting(_adjust, "Contrast", 0.0f);
                    RenderFeatures.SetSetting(_adjust, "Saturation", 0.0f);
                    RenderFeatures.SetSetting(_adjust, "ColorFilter", new Color(1.0f, 1.0f, 1.0f, 1.0f));
                    RenderFeatures.SetSetting(_vignette, "Intensity", 0.0f);
                }
                else
                {
                    RenderFeatures.SetSetting(_vignette, "Intensity", 5.0f);
                }
                LogSample();
            }
            else if (frame == _sampleStart + 120)
            {
                Debug.Log($"[RenderFeature] managed sample features: sample.ColorAdjust {RenderFeatures.GetState(_adjust).ToString().ToLowerInvariant()}, " +
                    $"sample.Vignette {RenderFeatures.GetState(_vignette).ToString().ToLowerInvariant()}");
                Finish();
            }
        }

        // XG_RENDER_FEATURE_TEST=managed-runtime: runs a draft of the active Scene pipeline with one editor.Grayscale
        // feature, changes it through RenderPipeline.Active, then undoes that with RenderPipelines.Restore.
        private static void UpdateRuntime(int frame)
        {
            if (frame == 30)
            {
                RenderFeatures.RegisterType<Grayscale>();
                _runtimePipeline = PipelineRuntime.DefaultPipeline;
                if ((PipelineRuntime.KindsOf(_runtimePipeline) & RenderViewKinds.Scene) == 0)
                {
                    Debug.LogError("[RenderFeature] runtime: the project's default pipeline doesn't run the Scene views");
                    _frame = -1;
                    return;
                }
                xg.editor.PipelineAsset draft = new();
                xg.editor.PipelineFeatureAsset gray = new() { Id = xg.editor.PipelineAsset.NewId(), Type = "editor.Grayscale", Name = "Runtime Gray", Gap = RenderGap.AfterOpaque };
                gray.Settings["Amount"] = new[] { 0.75f };
                draft.Features.Add(gray);
                _runtimeDraft = draft;
                PipelineRuntime.SetDraft(_runtimePipeline, draft);
                Debug.Log($"[RenderFeature] runtime: draft set for {_runtimePipeline}");
            }
            else if (frame == 120)
            {
                Grayscale? gray = RenderPipeline.Active.Get<Grayscale>();
                Grayscale? named = RenderPipeline.Active.Get<Grayscale>("Runtime Gray");
                Debug.Log($"[RenderFeature] runtime: Get found {(gray is null ? "nothing" : $"\"{gray.Name}\" (pipeline {RenderPipelines.IsApplied(gray.Handle)}, Amount {gray.Settings.Amount}, {gray.State})")}, by name {(named == gray ? "the same" : "another")}");
                if (gray is null)
                {
                    _frame = -1;
                    return;
                }
                gray.Settings = new GrayscaleSettings { Amount = 0.25f };
                gray.Enabled = false;
                Grayscale again = RenderPipeline.Active.Get<Grayscale>()!;
                Debug.Log($"[RenderFeature] runtime: changed to Amount {again.Settings.Amount}, {again.State}; Find {(RenderPipeline.Active.Find("editor.Grayscale") == gray.Handle ? "agrees" : "differs")}");
                RenderPipelines.Restore();
            }
            else if (frame == 180)
            {
                Grayscale? gray = RenderPipeline.Active.Get<Grayscale>();
                Debug.Log($"[RenderFeature] runtime: restored to Amount {gray?.Settings.Amount}, {gray?.State}");
                if (_runtimeDraft is not null)
                    PipelineRuntime.ClearDraft(_runtimePipeline, _runtimeDraft);
                _frame = -1;
            }
        }

        private static void LogSample()
        {
            Debug.Log($"[RenderFeature] managed sample.ColorAdjust: {Describe(_adjust)}");
            Debug.Log($"[RenderFeature] managed sample.Vignette: {Describe(_vignette)}");
        }

        private static string Describe(ulong feature) =>
            string.Join(" ", RenderFeatures.GetSettingsOf(feature).Select(s => $"{s.Name}={string.Join(",", RenderFeatures.GetSetting(feature, s.Name) ?? Array.Empty<float>())}"));

        private static void Finish()
        {
            _frame = -1;
            if (!_types)
                return;
            foreach (RenderFeatureTypeInfo type in RenderFeatures.GetTypes())
            {
                string slots = string.Join(", ", type.Slots.Select(s => $"{s.Name} ({s.Access} {s.Format} -> {s.Default}{(s.Optional ? ", optional" : "")})"));
                string settings = string.Join(", ", type.Settings.Select(s => $"{s.Name} {s.Type} @{s.Offset}{(s.Min < s.Max ? $" [{s.Min}..{s.Max}]" : "")}"));
                Debug.Log($"[RenderFeature] type {type.Id} (\"{type.DisplayName}\") of {(type.Builtin ? "the engine" : $"module {type.Owner}")}: default {type.DefaultGap}, views {type.Views}, " +
                    $"{(type.Creatable ? "creatable" : "code only")}, {type.InstanceCount} instance(s); slots: {slots}; settings ({type.SettingsSize} bytes): {(settings.Length > 0 ? settings : "none")}");
            }
        }
    }

    // Test hook (XG_SCENE_TEST=<scene path>): when the scene file is missing, builds a scene after 30 frames (an empty
    // actor with a child, and an actor drawing Assets/Models/bear.xco), changes the authored HookComponent of its
    // Composition Actor (Ammo 11) once it spawned, saves the scene and logs [Scenes] lines. When the file exists it is
    // opened (as the last scene, or explicitly) and the members and the reapplied override are logged at frame 200.
    internal static class SceneSmoke
    {
        static int _frames;
        static bool _creating;
        static Actor? _gun;

        public static void Update()
        {
            string? path = Environment.GetEnvironmentVariable("XG_SCENE_TEST");
            if (string.IsNullOrEmpty(path) || ProjectService.Assets is not { } assets)
                return;
            _frames++;
            if (_frames == 30)
            {
                if (File.Exists(assets.FullPath(path)))
                {
                    if (SceneManager.Active?.Path != path)
                        SceneManager.Open(path);
                    return;
                }
                _creating = true;
                SceneManager.New();
                Actor? root = SceneManager.CreateActor("Root");
                if (root is not null)
                {
                    root.Transform!.LocalPosition = new Vector3(0.0f, 0.5f, 2.0f);
                    SceneManager.CreateActor("Child", root.ID);
                }
                _gun = SceneManager.CreateFromArchetype("Assets/Models/bear.xco");
                if (_gun is not null)
                    _gun.Transform!.LocalScale = new Vector3(3.0f, 3.0f, 3.0f);
                Debug.Log($"[Scenes] test: built a scene with {SceneManager.Active?.Members.Count} member(s)");
            }
            if (_creating && _frames == 150 && _gun is not null && SceneManager.Active is { } scene)
            {
                ActorID composed = ArchetypeDriver.GetCompositionActor(_gun.ID, "Bear");
                List<object> components = new();
                ActorTree.GetComponents(composed, components);
                if (components.OfType<HookComponent>().FirstOrDefault() is HookComponent hooked)
                    hooked.Ammo = 11;
                Debug.Log($"[Scenes] test: Composition Actor Bear = {composed.Value}, HookComponent {(components.OfType<HookComponent>().Any() ? "set to Ammo 11" : "missing")}");
                SceneManager.Touch(scene);
                SceneManager.Update();
                SceneManager.SaveAs(scene, path);
            }
            if (!_creating && _frames == 200 && SceneManager.Active is { } loaded)
            {
                foreach ((ulong id, string sceneId) in loaded.Members)
                {
                    ActorID actor = new(id);
                    List<object> components = new();
                    ActorTree.GetComponents(actor, components);
                    string parent = ActorTree.GetParent(actor) is { } p ? ActorTree.GetName(p) : "-";
                    string position = ActorRegistry.TryGet(actor, out Actor? owned) && owned.Transform is { } t
                        ? $"({t.LocalPosition.x:0.##}, {t.LocalPosition.y:0.##}, {t.LocalPosition.z:0.##}) scale {t.LocalScale.x:0.##}" : "no transform";
                    string extra = components.OfType<ArchetypeDriver>().FirstOrDefault() is ArchetypeDriver driver
                        ? $", drives {assets.PathOf(driver.Archetype.ToString()) ?? driver.Archetype.ToString()}" : string.Empty;
                    Debug.Log($"[Scenes] test: member {ActorTree.GetName(actor)} ({sceneId[..8]}), parent {parent}, {position}, {components.Count} component(s){extra}");
                    if (extra.Length > 0)
                    {
                        ActorID composed = ArchetypeDriver.GetCompositionActor(actor, "Bear");
                        List<object> composedComponents = new();
                        ActorTree.GetComponents(composed, composedComponents);
                        string ammo = composedComponents.OfType<HookComponent>().FirstOrDefault() is HookComponent hooked ? hooked.Ammo.ToString() : "none";
                        Debug.Log($"[Scenes] test: Composition Actor Bear = {composed.Value}, HookComponent Ammo {ammo}");
                    }
                }
                Debug.Log($"[Scenes] test: {loaded.Name} dirty: {loaded.IsDirty}");
            }
        }
    }

    // Test hook (XG_THUMBNAIL_TEST=<asset path>): deletes the composition's thumbnail after 30 frames so it's rendered
    // again, and logs when it's written.
    internal static class ThumbnailSmoke
    {
        static int _frames;
        static bool _hooked;

        public static void Update()
        {
            string? path = Environment.GetEnvironmentVariable("XG_THUMBNAIL_TEST");
            if (string.IsNullOrEmpty(path) || ++_frames != 30 || ProjectService.Assets is not { } assets || assets.GuidOf(path) is not string guid)
                return;
            if (CompositionThumbnails.PathFor(guid) is string thumbnail && File.Exists(thumbnail))
                File.Delete(thumbnail);
            CompositionThumbnails.Forget(guid);
            if (!_hooked)
            {
                _hooked = true;
                CompositionThumbnails.Written += (written, file) => Debug.Log($"[Debug] Thumbnail test: {file} ({new FileInfo(file).Length} bytes)");
            }
            CompositionThumbnails.Request(guid);
            Debug.Log($"[Debug] Thumbnail test: requested {path}");
        }
    }

    // Test hook (XG_RESOURCE_TEST=1): exercises the shared resource cache, then quits so shutdown cleanup is visible.
    internal static class ResourceSmoke
    {
        const string SharedId = "a0000000000000000000000000000001/c0000000000000000000000000000001";
        const string TransientId = "a0000000000000000000000000000002";
        const string FailingId = "ffffffffffffffff0000000000000001";
        const string DemoOwnedId = "d0000000000000000000000000000001";

        static bool _enabled;
        static int _step;
        static uint _type;
        static ResourceHandle _shared;
        static ResourceHandle _transient;
        static ResourceHandle _demoOwned;

        public static void Init()
        {
            _enabled = Environment.GetEnvironmentVariable("XG_RESOURCE_TEST") == "1";
            if (!_enabled)
                return;
            _type = Resources.RegisterTestType("test.shared");
            _shared = Resources.Acquire(_type, ResourceID.Parse(SharedId));
            Debug.Log($"[Resources] editor shared handle {_shared.Value:x}, state {_shared.State}");
        }

        public static void Update(long frames)
        {
            if (!_enabled)
                return;
            if (_step == 0 && frames >= 5)
            {
                _step++;
                ResourceHandle failing = Resources.Acquire(_type, ResourceID.Parse(FailingId));
                Debug.Log($"[Resources] failing resource state {failing.State}");
                failing.Dispose();
            }
            else if (_step == 1 && frames >= 10)
            {
                _step++;
                ResourceHandle first = Resources.Acquire(_type, ResourceID.Parse(TransientId));
                first.Dispose();
                _transient = Resources.Acquire(_type, ResourceID.Parse(TransientId));
                _transient.Dispose();
                Debug.Log($"[Resources] transient reacquired in one frame: same handle {first.Equals(_transient)}, state {_transient.State}");
            }
            else if (_step == 2 && frames >= 12)
            {
                _step++;
                Debug.Log($"[Resources] transient after collect: state {_transient.State}, second release {Resources.Release(_transient)}");
            }
            else if (_step == 3 && frames >= 20)
            {
                _step++;
                _demoOwned = Resources.Acquire(Resources.FindType("test.demo"), ResourceID.Parse(DemoOwnedId));
                Debug.Log($"[Resources] editor acquired demo-owned resource: state {_demoOwned.State}");
            }
            else if (_step == 4 && frames >= 40)
            {
                _step++;
                ScriptRuntime.RequestQuit();
            }
        }

        public static void Shutdown()
        {
            if (!_enabled)
                return;
            Debug.Log($"[Resources] editor shutdown: demo-owned state {_demoOwned.State}, shared state {_shared.State}");
            _shared.Dispose();
        }
    }

    public static unsafe class ScriptEntry
    {
        // XG_CAMERA_TEST=1[,ortho][,viewport][,clearnone][,save=<Assets/...xcs>]: creates "Main Camera" at frame 60 (0, 1.5,
        // -5, pitched 10 degrees down) and selects it, logs Camera.Main at 90, re-applies XG_UI_TEST_INSPECT_TAB at 150,
        // applies the options at 180, logs the settings and saves the active scene at 200 with save=.
        // XG_CAMERA_TEST=check: creates nothing; sets the main camera's field of view to 30 at 90 (during play with
        // XG_UI_TEST_PLAY=play,frames,stop) and logs the main camera's settings at 90 and 240.
        private static ActorID _cameraTestActor;

        // XG_ENGINE_ASSETS_TEST=1: logs the built-in assets at frame 60 and creates "Built-in Sphere" (sphere, no material:
        // drawn with the default material), "Built-in Cube" (cube + unlit material) and "Broken Material" (quad + a
        // material GUID nothing has, drawn with the error material); logs the draw counts at 180 (all three count as
        // material draws).
        static Mesh _runtimeMesh;
        static RuntimeTexture _runtimeTexture;
        static RuntimeMaterial? _runtimeMaterial;
        static ResourceHandle _runtimeShader;

        // XG_RUNTIME_MESH_TEST=1[,destroy]: makes a two-sided quad, a 4x4 checker texture and a runtime material on the
        // built-in lit shader from data at frame 30, draws them 4 units tall at the origin, 2 up, every frame and logs at 120 (the
        // count and the draws); destroy destroys them at 150 and logs the count again.
        private static void RuntimeMeshTest(int frame, string mode)
        {
            if (frame == 30)
            {
                Vector3 front = new(0.0f, 0.0f, -1.0f);
                Vector3 back = new(0.0f, 0.0f, 1.0f);
                MeshVertex[] vertices =
                {
                    new(new Vector3(-0.5f, -0.5f, 0.0f), front, new Vector2(0.0f, 1.0f)),
                    new(new Vector3(-0.5f, 0.5f, 0.0f), front, new Vector2(0.0f, 0.0f)),
                    new(new Vector3(0.5f, 0.5f, 0.0f), front, new Vector2(1.0f, 0.0f)),
                    new(new Vector3(0.5f, -0.5f, 0.0f), front, new Vector2(1.0f, 1.0f)),
                    new(new Vector3(-0.5f, -0.5f, 0.0f), back, new Vector2(1.0f, 1.0f)),
                    new(new Vector3(-0.5f, 0.5f, 0.0f), back, new Vector2(1.0f, 0.0f)),
                    new(new Vector3(0.5f, 0.5f, 0.0f), back, new Vector2(0.0f, 0.0f)),
                    new(new Vector3(0.5f, -0.5f, 0.0f), back, new Vector2(0.0f, 1.0f)),
                };
                uint[] indices = { 0, 1, 2, 0, 2, 3, 4, 6, 5, 4, 7, 6 };
                _runtimeMesh = Mesh.Create(vertices, indices);
                Color32[] pixels = new Color32[16];
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = ((i % 4) + (i / 4)) % 2 == 0 ? new Color32(255, 140, 20) : new Color32(30, 60, 200);
                _runtimeTexture = RuntimeTexture.Create(4, 4, pixels);
                uint shaderType = Resources.FindType(Resources.ShaderType);
                _runtimeShader = shaderType != 0 ? Resources.Acquire(shaderType, ResourceID.Parse("b247ee7c85a641b5a903f4ec306e3e14")) : default;
                Resources.Wait(_runtimeShader);
                _runtimeMaterial = RuntimeMaterial.Create(Resources.GetShader(_runtimeShader));
                _runtimeMaterial?.SetParam(0, new Vector4(1.0f, 1.0f, 1.0f, 1.0f));
                _runtimeMaterial?.SetParam(1, new Vector4(0.5f, 0.0f, 0.0f, 0.0f));
                _runtimeMaterial?.SetTexture(0, _runtimeTexture);
                Debug.Log($"[Runtime] mesh {_runtimeMesh.Id}, texture {_runtimeTexture.Id} ({_runtimeTexture.Width}x{_runtimeTexture.Height}), material {_runtimeMaterial?.Id ?? 0}; " +
                    $"bad indices give {(Mesh.Create(vertices, new uint[] { 0, 1, 99 }).IsValid ? "a mesh" : "no mesh")}");
            }
            if (frame >= 30 && _runtimeMesh.IsValid)
            {
                Matrix4x4 world = default;
                world.m00 = 4.0f;
                world.m11 = 4.0f;
                world.m22 = 4.0f;
                world.m33 = 1.0f;
                world.m31 = 2.0f;
                Graphics.DrawMesh(_runtimeMesh, world, _runtimeMaterial);
            }
            if (frame == 120)
                Debug.Log($"[Runtime] {Graphics.RuntimeObjectCount} runtime object(s), {MeshRenderer.DrawCount(out _)} scene draw(s)");
            if (frame == 150 && mode.Contains("destroy", StringComparison.Ordinal))
            {
                bool destroyed = _runtimeMesh.Destroy() & _runtimeTexture.Destroy() & (_runtimeMaterial?.Destroy() ?? false);
                _runtimeMesh = default;
                Debug.Log($"[Runtime] destroyed {(destroyed ? "all" : "not all")}; {Graphics.RuntimeObjectCount} runtime object(s) left, again {(_runtimeTexture.Destroy() ? "destroyed" : "refused")}");
            }
        }

        static Mesh _instanceCube;
        static RuntimeMaterial?[] _instanceMaterials = Array.Empty<RuntimeMaterial?>();
        static ResourceHandle _instanceShader;

        // XG_RENDER_INSTANCE_TEST=<n>[,move]: from frame 30, draws n runtime cubes (a grid 0.25 units apart, in front of
        // the origin) with three runtime materials on the built-in lit shader every frame; move bobs them, so every
        // instance uploads each frame. Logs the draws, draw calls, instances, uploads and frame times at 180 and 240.
        private static void InstanceTest(int frame, string spec)
        {
            string[] parts = spec.Split(',');
            if (!int.TryParse(parts[0], out int count) || count <= 0)
                return;
            bool move = parts.Contains("move");
            if (frame == 30)
            {
                MeshVertex[] vertices = new MeshVertex[24];
                uint[] indices = new uint[36];
                Vector3[] normals = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
                for (int face = 0; face < 6; ++face)
                {
                    Vector3 n = normals[face];
                    Vector3 u = MathF.Abs(n.y) > 0.5f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0);
                    Vector3 v = new(n.y * u.z - n.z * u.y, n.z * u.x - n.x * u.z, n.x * u.y - n.y * u.x);
                    for (int corner = 0; corner < 4; ++corner)
                    {
                        float su = (corner & 1) != 0 ? 0.5f : -0.5f;
                        float sv = (corner & 2) != 0 ? 0.5f : -0.5f;
                        Vector3 p = new(n.x * 0.5f + u.x * su + v.x * sv, n.y * 0.5f + u.y * su + v.y * sv, n.z * 0.5f + u.z * su + v.z * sv);
                        vertices[face * 4 + corner] = new MeshVertex(p, n, new Vector2(su + 0.5f, sv + 0.5f));
                    }
                    uint b0 = (uint)(face * 4);
                    uint[] quad = { b0, b0 + 1, b0 + 3, b0, b0 + 3, b0 + 2 };
                    Array.Copy(quad, 0, indices, face * 6, 6);
                }
                _instanceCube = Mesh.Create(vertices, indices);
                uint shaderType = Resources.FindType(Resources.ShaderType);
                _instanceShader = shaderType != 0 ? Resources.Acquire(shaderType, ResourceID.Parse("b247ee7c85a641b5a903f4ec306e3e14")) : default;
                Resources.Wait(_instanceShader);
                Vector4[] colors = { new(0.9f, 0.3f, 0.2f, 1.0f), new(0.2f, 0.7f, 0.3f, 1.0f), new(0.25f, 0.4f, 0.9f, 1.0f) };
                _instanceMaterials = new RuntimeMaterial?[colors.Length];
                for (int i = 0; i < colors.Length; ++i)
                {
                    _instanceMaterials[i] = RuntimeMaterial.Create(Resources.GetShader(_instanceShader));
                    _instanceMaterials[i]?.SetParam(0, colors[i]);
                    _instanceMaterials[i]?.SetParam(1, new Vector4(0.5f, 0.0f, 0.0f, 0.0f));
                }
                Debug.Log($"[Instancing] {count} cube(s), mesh {_instanceCube.Id}, {_instanceMaterials.Count(m => m is not null)} material(s)");
            }
            if (frame >= 30 && _instanceCube.IsValid)
            {
                int side = (int)MathF.Ceiling(MathF.Sqrt(count));
                float time = frame / 60.0f;
                Matrix4x4 world = default;
                world.m00 = 0.18f;
                world.m11 = 0.18f;
                world.m22 = 0.18f;
                world.m33 = 1.0f;
                for (int i = 0; i < count; ++i)
                {
                    int x = i % side;
                    int z = i / side;
                    world.m30 = (x - side * 0.5f) * 0.25f;
                    world.m31 = 0.1f + (move ? 0.1f * MathF.Sin(time * 2.0f + x * 0.3f + z * 0.2f) : 0.0f);
                    world.m32 = 1.0f + z * 0.25f;
                    Graphics.DrawMesh(_instanceCube, world, _instanceMaterials[(x / 4 + z / 4) % _instanceMaterials.Length]);
                }
            }
            if ((frame == 180 || frame == 240) && RenderStats.TryGet(out RenderStats stats))
                Debug.Log($"[Instancing] frame {stats.Frame}: {stats.Draws} drawn, {stats.Culled} culled, {stats.DrawCalls} draw call(s) for {stats.DrawInstances} mesh(es), "
                    + $"{stats.Instances} instances, {stats.InstanceUploads} uploaded, CPU {stats.CpuMs:F2} ms, GPU {stats.GpuMs:F2} ms, record {stats.RecordMs:F2} ms");
        }

        private static void EngineAssetsTest(int frame)
        {
            if (frame == 60)
            {
                IReadOnlyList<xg.editor.EngineAsset> all = xg.editor.EngineAssets.All;
                Debug.Log($"[EngineAssets] {all.Count} built-in asset(s): {string.Join(", ", all.Select(a => a.Path))}");
                Debug.Log($"[EngineAssets] default material {xg.editor.EngineAssets.DefaultMaterial}, error material {xg.editor.EngineAssets.ErrorMaterial}, sphere {xg.editor.EngineAssets.Sphere}");
                Spawn("Built-in Sphere", xg.editor.EngineAssets.Sphere, string.Empty, new Vector3(-1.5f, 0.5f, 0.0f));
                Spawn("Built-in Cube", xg.editor.EngineAssets.Cube, xg.editor.EngineAssets.UnlitMaterial, new Vector3(1.5f, 0.5f, 0.0f));
                Spawn("Broken Material", xg.editor.EngineAssets.Quad, "0123456789abcdef0123456789abcdef", new Vector3(0.0f, 1.5f, 1.5f));
            }
            else if (frame == 180)
            {
                int draws = MeshRenderer.DrawCount(out int materialDraws);
                Debug.Log($"[EngineAssets] mesh draws {draws}, with a material {materialDraws}");
            }

            static void Spawn(string name, string model, string material, Vector3 position)
            {
                Actor? actor = SceneManager.CreateActor(name);
                if (actor is null)
                    return;
                actor.AddTransform().LocalPosition = position;
                MeshRenderer renderer = actor.AddComponent<MeshRenderer>();
                renderer.Model = AssetReference.FromText(model);
                if (material.Length > 0)
                    renderer.Material = AssetReference.FromText(material);
            }
        }

        // XG_RENDER_TEST=1: creates "Render Test Sun" (directional, pitched 50 degrees down), "Render Test Ambient", a red
        // "Render Test Point" light and a blue "Render Test Spot" at frame 60, plus a built-in sphere under them, and logs
        // the light and draw counts at 180 (the renderer's drawn vs culled counts come with XG_RENDER_STATS=1). From frame 60
        // it draws debug lines every frame: a yellow box around the sphere, a red wire sphere at the point light's range, a
        // ray along the spot and a white overlay cross at the origin; RenderStats is logged at 180. The sun casts the
        // shadow of "Render Test Environment", and "Render Test Grid" adds 300 small cubes (most outside the Scene view);
        // at 180 and 240 it logs drawn and culled draws, GPU scene instances and how many were uploaded that frame (0 on a
        // static frame).
        private static void RenderTest(int frame)
        {
            if (frame >= 60)
            {
                DebugDraw.Box(new Vector3(0.0f, 0.5f, -1.0f), new Vector3(1.1f, 1.1f, 1.1f), new Color(1.0f, 0.85f, 0.1f));
                DebugDraw.WireSphere(new Vector3(-1.0f, 1.5f, -1.5f), 0.5f, new Color(1.0f, 0.2f, 0.1f));
                DebugDraw.Ray(new Vector3(2.0f, 3.0f, -1.0f), new Vector3(0.0f, -1.0f, 0.0f), 3.0f, new Color(0.2f, 0.4f, 1.0f));
                DebugDraw.Cross(new Vector3(0.0f, 0.0f, 0.0f), 1.0f, new Color(1.0f, 1.0f, 1.0f), overlay: true);
            }
            if ((frame == 180 || frame == 240) && RenderStats.TryGet(out RenderStats stats))
                Debug.Log($"[Render] frame {stats.Frame}: {stats.Draws} drawn, {stats.Culled} culled, {stats.Instances} instances, {stats.InstanceUploads} uploaded, {stats.Lights} lights, {stats.DrawCalls} draw call(s) for {stats.DrawInstances} mesh(es)");
            else if (frame == 180)
                Debug.Log("[Render] stats unavailable");
            if (frame == 60)
            {
                Light? sun = AddLight("Render Test Sun", LightType.Directional, new Color(1.0f, 0.95f, 0.85f), 1.0f, 0.0f, new Vector3(0.0f, 4.0f, 0.0f), new Vector3(50.0f, -30.0f, 0.0f));
                if (sun is not null)
                    sun.CastShadows = true;
                if (SceneManager.CreateActor("Render Test Environment") is { } environmentActor)
                {
                    SceneEnvironment environment = environmentActor.AddComponent<SceneEnvironment>();
                    environment.Sun = sun;
                    environment.AmbientIntensity = 0.0f;
                }
                if (SceneManager.CreateActor("Render Test Grid") is { } grid)
                {
                    grid.AddTransform();
                    AssetReference cube = AssetReference.FromText(xg.editor.EngineAssets.Cube);
                    for (int i = 0; i < 300; ++i)
                    {
                        if (SceneManager.CreateActor($"Grid Cube {i}") is not { } cell)
                            continue;
                        Transform cellTransform = cell.AddTransform();
                        cellTransform.SetParent(Transform.Of(grid.ID), keepWorld: false);
                        cellTransform.LocalPosition = new Vector3((i % 20 - 10) * 1.5f, 0.2f, 3.0f + (i / 20) * 1.5f);
                        cellTransform.LocalScale = new Vector3(0.4f, 0.4f, 0.4f);
                        cell.AddComponent<MeshRenderer>().Model = cube;
                    }
                }
                AddLight("Render Test Ambient", LightType.Ambient, new Color(0.55f, 0.65f, 0.8f), 0.25f, 0.0f, default, default);
                AddLight("Render Test Point", LightType.Point, new Color(1.0f, 0.2f, 0.1f), 12.0f, 6.0f, new Vector3(-1.0f, 1.5f, -1.5f), default);
                AddLight("Render Test Spot", LightType.Spot, new Color(0.2f, 0.4f, 1.0f), 30.0f, 10.0f, new Vector3(2.0f, 3.0f, -1.0f), new Vector3(90.0f, 0.0f, 0.0f));
                if (SceneManager.CreateActor("Render Test Sphere") is { } sphere)
                {
                    sphere.AddTransform().LocalPosition = new Vector3(0.0f, 0.5f, -1.0f);
                    sphere.AddComponent<MeshRenderer>().Model = AssetReference.FromText(xg.editor.EngineAssets.Sphere);
                }
            }
            else if (frame == 180)
            {
                int draws = MeshRenderer.DrawCount(out int materialDraws);
                Debug.Log($"[Render] lights {Light.Count}, mesh draws {draws} ({materialDraws} with a material)");
            }

            static Light? AddLight(string name, LightType type, Color color, float intensity, float range, Vector3 position, Vector3 euler)
            {
                if (SceneManager.CreateActor(name) is not { } actor)
                    return null;
                Transform transform = actor.AddTransform();
                transform.LocalPosition = position;
                transform.LocalRotation = Transform.FromEuler(euler);
                Light light = actor.AddComponent<Light>();
                light.Type = type;
                light.Color = color;
                light.Intensity = intensity;
                if (range > 0.0f)
                    light.Range = range;
                return light;
            }
        }

        // XG_UI_TEST_MESH_RENDERER=<model path>[:material=<path>][:hide=<submesh index>][:autoapply=<param>=x,y,z,w]:
        // creates "Mesh Test" (Transform + MeshRenderer on the model, with the model's starting submesh materials, as the
        // Model picker does) at frame 60, gives submesh 0 the material, hides a
        // submesh and selects it; with autoapply, mounts the material at 120 with Auto Apply on and edits the param at
        // 160 (unsaved); logs the draws, entries and the draft override at 220.
        private static readonly MeshRendererDataEditor _meshRendererEditor = new();
        private static ActorID _meshTestActor;

        private static void MeshRendererTest(int frame, string spec)
        {
            string[] parts = spec.Split(':');
            string? Option(string name) => parts.Skip(1).FirstOrDefault(o => o.StartsWith(name + "="))?[(name.Length + 1)..];
            AssetDatabase? assets = ProjectService.Assets;
            string? materialGuid = Option("material") is string materialPath ? assets?.GuidOf(materialPath) : null;
            if (frame == 60)
            {
                if (assets?.GuidOf(parts[0]) is not string model || SceneManager.CreateActor("Mesh Test") is not { } actor)
                {
                    Debug.LogWarning($"[MeshRenderer] Can't create the test renderer for {parts[0]}");
                    return;
                }
                actor.AddTransform().LocalPosition = new Vector3(0.0f, 0.0f, 0.0f);
                MeshRenderer renderer = actor.AddComponent<MeshRenderer>();
                renderer.Model = AssetReference.FromText(model);
                IReadOnlyList<xg.editor.AssetItem> submeshes = ModelSubmeshes.Of(model);
                foreach (xg.editor.AssetItem item in submeshes)
                    if (ModelSubmeshes.MappedMaterial(model, item) is { Length: > 0 } mapped && ResourceID.TryParse(item.Guid, out ResourceID mappedItem))
                        renderer.SetSubmeshMaterial(mappedItem.File, AssetReference.FromText(mapped));
                if (materialGuid is not null && submeshes.Count > 0 && ResourceID.TryParse(submeshes[0].Guid, out ResourceID first))
                    renderer.SetSubmeshMaterial(first.File, AssetReference.FromText(materialGuid));
                if (int.TryParse(Option("hide"), out int hide) && hide < submeshes.Count && ResourceID.TryParse(submeshes[hide].Guid, out ResourceID hidden))
                    renderer.SetSubmeshVisible(hidden.File, false);
                _meshTestActor = actor.ID;
                xg.editor.Selection.Set(actor.ID);
                Debug.Log($"[MeshRenderer] Created Mesh Test with {submeshes.Count} submesh(es)");
            }
            else if (frame == 90 && int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_TAB"), out int meshTab))
            {
                foreach (InspectorPanel inspector in xg.imui.ImUI.RegisteredPanels.OfType<InspectorPanel>())
                    inspector.SelectedTab = meshTab;
            }
            else if (frame == 100 && _meshTestActor.Value != 0 && assets?.GuidOf(parts[0]) is string fitModel && ResourceID.TryParse(fitModel, out ResourceID fitId))
            {
                using ResourceHandle handle = Resources.Acquire(Resources.FindType(Resources.ModelType), fitId);
                Resources.Wait(handle);
                if (Resources.GetModel(handle, out ModelInfo info))
                {
                    float extent = Math.Max(info.BoundsMax[1] - info.BoundsMin[1], Math.Max(info.BoundsMax[0] - info.BoundsMin[0], info.BoundsMax[2] - info.BoundsMin[2]));
                    float scale = extent > 0.0f ? 2.0f / extent : 1.0f;
                    Transform transform = Transform.Of(_meshTestActor);
                    transform.LocalScale = new Vector3(scale, scale, scale);
                    transform.LocalPosition = new Vector3(-2.0f - (info.BoundsMin[0] + info.BoundsMax[0]) * 0.5f * scale, -info.BoundsMin[1] * scale, -(info.BoundsMin[2] + info.BoundsMax[2]) * 0.5f * scale);
                }
            }
            else if (frame == 120 && Option("autoapply") is not null && materialGuid is not null && _meshRendererEditor.TableFor(_meshTestActor) is { } table)
            {
                table.EditMaterial = materialGuid;
                table.MaterialView.AutoApply = true;
            }
            else if (frame == 160 && Option("autoapply") is string edit && edit.Split('=') is { Length: 2 } pair
                && _meshRendererEditor.TableFor(_meshTestActor)?.MaterialView.Driver is { } driver)
            {
                driver.SetParam(pair[0], pair[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).Concat(new float[4]).Take(4).ToArray());
            }
            else if (frame == 220 && _meshTestActor.Value != 0 && ComponentData.TryGet(_meshTestActor, out MeshRendererData data))
            {
                int draws = MeshRenderer.DrawCount(out int materialDraws);
                SubmeshMaterialTable? shown = _meshRendererEditor.TableFor(_meshTestActor);
                string entries = string.Join(", ", Enumerable.Range(0, (int)data.SubmeshCount).Select(i => data.GetSubmesh(i)).Select(e => $"{e.Submesh.ToString()[..8]}:{(e.Hidden ? "hidden" : xg.editor.AssetBrowser.NameOf(e.Material.ToString()))}"));
                Debug.Log($"[MeshRenderer] draws {draws} ({materialDraws} with a material), entries [{entries}], card {(shown is null ? "not drawn" : "drawn")}, " +
                    $"draft {(shown?.MaterialView.Driver is { } d ? $"{d.Path} unsaved {d.HasPendingChanges}, material {shown.MaterialView.DraftMaterial}" : "none")}");
            }
        }

        private static void LogMainCamera(string when)
        {
            ActorID main = Camera.Main;
            if (main.Value == 0 || !ComponentData.TryGet(main, out CameraData data))
            {
                Debug.Log($"[Camera] {when}: no main camera");
                return;
            }
            Transform transform = Transform.Of(main);
            Vector3 position = transform.World.Position;
            Debug.Log($"[Camera] {when}: {ActorTree.GetName(main)} at {position.x},{position.y},{position.z}, {data.Projection}, fov {data.FieldOfView}, " +
                $"ortho {data.OrthographicSize}, far {data.Far}, viewport {data.Viewport.x},{data.Viewport.y},{data.Viewport.z},{data.Viewport.w}");
        }

        // XG_RENDER_TARGET_TEST=<.xrt>:<.xcm>[:keep]: at frame 60 creates "Mirror Camera" (Target Render Texture into the .xrt, at
        // (0, 1.5, 4) looking back at the origin), "Mirror" (a quad with the .xcm, which samples the .xrt, at (0, 1.5, 1.5))
        // and "Mirror Subject" (a built-in sphere at the origin); logs the render stats at 180, hides the Mirror's draw at 200
        // (nothing reads the render texture any more, so its camera is skipped; not with keep) and logs them again at 320.
        private static MeshRenderer? _mirrorRenderer;
        private static Action? _controlsHookLater;

        private static void RenderTargetTest(int frame, string options)
        {
            string[] parts = options.Split(':');
            AssetDatabase? assets = ProjectService.Assets;
            if (frame == 60)
            {
                string? target = parts.Length > 0 ? assets?.GuidOf(parts[0]) : null;
                string? material = parts.Length > 1 ? assets?.GuidOf(parts[1]) : null;
                if (target is null || material is null)
                {
                    Debug.LogWarning($"[RenderTarget] Needs <.xrt>:<.xcm> of the open project ({options})");
                    return;
                }
                Actor? camera = SceneManager.CreateCamera();
                if (camera is null)
                    return;
                SceneManager.Rename(camera.ID, "Mirror Camera");
                camera.Transform!.LocalPosition = new Vector3(0.0f, 1.5f, 4.0f);
                camera.Transform.LocalEulerAngles = new Vector3(10.0f, 180.0f, 0.0f);
                ref CameraData data = ref ComponentData.Get<CameraData>(camera.ID);
                data.Flags &= ~CameraFlags.Main;
                data.Target = CameraTarget.RenderTexture;
                data.TargetTexture = AssetReference.FromText(target);
                Actor? mirror = SceneManager.CreateActor("Mirror");
                if (mirror is not null)
                {
                    mirror.AddTransform().LocalPosition = new Vector3(0.0f, 1.5f, 1.5f);
                    mirror.Transform!.LocalScale = new Vector3(2.0f, 2.0f, 2.0f);
                    MeshRenderer renderer = mirror.AddComponent<MeshRenderer>();
                    renderer.Model = AssetReference.FromText(xg.editor.EngineAssets.Quad);
                    renderer.Material = AssetReference.FromText(material);
                    _mirrorRenderer = renderer;
                }
                Actor? subject = SceneManager.CreateActor("Mirror Subject");
                if (subject is not null)
                {
                    subject.AddTransform().LocalPosition = new Vector3(0.0f, 0.5f, 0.0f);
                    subject.AddComponent<MeshRenderer>().Model = AssetReference.FromText(xg.editor.EngineAssets.Sphere);
                }
                Debug.Log($"[RenderTarget] created the mirror: camera into {parts[0]}, quad with {parts[1]}");
            }
            else if (frame == 180 || frame == 320)
            {
                if (RenderStats.TryGet(out RenderStats stats))
                    Debug.Log($"[RenderTarget] frame {frame} ({(frame == 180 || options.EndsWith(":keep", StringComparison.Ordinal) ? "mirror drawn" : "mirror hidden")}): {stats.RenderTargets} rendered, {stats.RenderTargetsSkipped} skipped, {stats.RenderTargetBytes} bytes, {stats.Views} view(s)");
            }
            else if (frame == 200 && _mirrorRenderer is not null && !options.EndsWith(":keep", StringComparison.Ordinal))
            {
                _mirrorRenderer.Model = default;
                Debug.Log("[RenderTarget] hid the mirror's draw");
            }
        }

        // XG_RENDER_POST_TEST=<global .xpp>:<zone .xpp>: at frame 60 creates "Post Test Global" (a Global volume with the first
        // profile at Weight 0.5), "Post Test Zone" (a 4 m Box volume at (30, 1.5, 0) with the second profile, Blend Distance 2,
        // Priority 1) and "Post Test Camera" (the Main camera, Priority 100, looking back at the stage). The camera starts outside the zone (x = 24),
        // moves to its blend edge (x = 27, half way) at 150 and inside it (x = 30) at 240; 30 frames after each stop it
        // logs every setting both profiles override, blended at the camera, for each instance of that type.
        private static ActorID _postTestCamera;

        private static void PostTest(int frame, string options)
        {
            string[] parts = options.Split(':');
            AssetDatabase? assets = ProjectService.Assets;
            if (frame == 60)
            {
                string? global = parts.Length > 0 ? assets?.GuidOf(parts[0]) : null;
                string? zone = parts.Length > 1 ? assets?.GuidOf(parts[1]) : null;
                if (global is null || zone is null)
                {
                    Debug.LogWarning($"[Post] Needs <global .xpp>:<zone .xpp> of the open project ({options})");
                    return;
                }
                Actor? globalActor = SceneManager.CreateActor("Post Test Global");
                if (globalActor is not null)
                {
                    globalActor.AddTransform();
                    Volume volume = globalActor.AddComponent<Volume>();
                    volume.Profile = AssetReference.FromText(global);
                    volume.Weight = 0.5f;
                }
                Actor? zoneActor = SceneManager.CreateActor("Post Test Zone");
                if (zoneActor is not null)
                {
                    zoneActor.AddTransform().LocalPosition = new Vector3(30.0f, 1.5f, 0.0f);
                    Volume volume = zoneActor.AddComponent<Volume>();
                    volume.Profile = AssetReference.FromText(zone);
                    volume.Shape = VolumeShape.Box;
                    volume.Size = new Vector3(4.0f, 4.0f, 4.0f);
                    volume.BlendDistance = 2.0f;
                    volume.Priority = 1;
                }
                Actor? camera = SceneManager.CreateCamera();
                if (camera is null)
                    return;
                SceneManager.Rename(camera.ID, "Post Test Camera");
                ComponentData.Get<CameraData>(camera.ID).Priority = 100;
                camera.Transform!.LocalPosition = new Vector3(24.0f, 1.5f, 0.0f);
                camera.Transform.LocalEulerAngles = new Vector3(8.0f, 270.0f, 0.0f);
                _postTestCamera = camera.ID;
                Debug.Log($"[Post] created the volumes: global {parts[0]} at weight 0.5, zone {parts[1]} at (30, 1.5, 0)");
            }
            else if ((frame == 150 || frame == 240) && _postTestCamera.Value != 0)
            {
                Transform.Of(_postTestCamera).LocalPosition = new Vector3(frame == 150 ? 27.0f : 30.0f, 1.5f, 0.0f);
            }
            else if ((frame == 120 || frame == 210 || frame == 300) && _postTestCamera.Value != 0 && assets is not null)
            {
                Vector3 position = Transform.Of(_postTestCamera).World.Position;
                string where = frame switch { 120 => "outside the zone", 210 => "at the zone's blend edge", _ => "inside the zone" };
                Debug.Log($"[Post] camera at x = {position.x:0.##} ({where})");
                HashSet<string> logged = new();
                foreach (string part in parts.Take(2))
                {
                    if (assets.FullPath(part) is not { } full || !File.Exists(full))
                        continue;
                    xg.editor.ProfileAsset profile = xg.editor.ProfileAsset.Read(full);
                    foreach (xg.editor.ProfileFeature feature in profile.Features)
                        foreach (ulong handle in RenderFeatures.GetInstances().Where(i => i.Type == RenderFeatures.FindType(feature.Type)).Select(i => i.Handle))
                            foreach (xg.editor.ProfileOverride entry in feature.Overrides)
                            {
                                if (!logged.Add($"{handle}/{entry.Setting}"))
                                    continue;
                                float[]? own = RenderFeatures.GetSetting(handle, entry.Setting);
                                float[]? blended = RenderFeatures.GetSettingAt(handle, entry.Setting, position);
                                Debug.Log($"[Post]   {feature.Type}.{entry.Setting}: {Format(own)} -> {Format(blended)}");
                            }
                }
            }

            static string Format(float[]? value) => value is null ? "(none)" : string.Join(", ", value.Select(v => v.ToString("0.###")));
        }

        private static void CameraTest(int frame, string options)
        {
            if (options == "check")
            {
                if (frame == 90)
                {
                    LogMainCamera($"before edit ({PlayMode.State})");
                    ActorID edited = Camera.Main;
                    if (edited.Value != 0 && ComponentData.Has<CameraData>(edited))
                        ComponentData.Get<CameraData>(edited).FieldOfView = 30.0f;
                    LogMainCamera("edited");
                }
                else if (frame == 240)
                {
                    LogMainCamera($"after ({PlayMode.State})");
                }
                return;
            }
            if (frame == 60)
            {
                Actor? actor = SceneManager.CreateCamera();
                if (actor is null)
                {
                    Debug.LogWarning("[Camera] Could not create the test camera");
                    return;
                }
                SceneManager.Rename(actor.ID, "Main Camera");
                actor.Transform!.LocalPosition = new Vector3(0.0f, 1.5f, -5.0f);
                actor.Transform.LocalEulerAngles = new Vector3(10.0f, 0.0f, 0.0f);
                _cameraTestActor = actor.ID;
                xg.editor.Selection.Set(actor.ID);
            }
            else if (frame == 150 && int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_TAB"), out int tab))
            {
                foreach (InspectorPanel inspector in xg.imui.ImUI.RegisteredPanels.OfType<InspectorPanel>())
                    inspector.SelectedTab = tab;
            }
            else if (frame == 90)
            {
                ActorID main = Camera.Main;
                Debug.Log($"[Camera] main {(main.Value == 0 ? "none" : ActorTree.GetName(main))} (test camera {(main.Value == _cameraTestActor.Value ? "is" : "isn't")} main)");
            }
            else if (frame == 180 && _cameraTestActor.Value != 0 && ComponentData.TryGet(_cameraTestActor, out CameraData data))
            {
                if (options.Contains("ortho"))
                {
                    data.Projection = CameraProjection.Orthographic;
                    data.OrthographicSize = 2.0f;
                }
                if (options.Contains("viewport"))
                    data.Viewport = new Vector4(0.1f, 0.1f, 0.6f, 0.8f);
                if (options.Contains("clearnone"))
                    data.Clear = CameraClear.None;
                ComponentData.Get<CameraData>(_cameraTestActor) = data;
                Debug.Log($"[Camera] settings {data.Projection}, fov {data.FieldOfView}, ortho {data.OrthographicSize}, near {data.Near}, far {data.Far}, clear {data.Clear}, " +
                    $"viewport {data.Viewport.x},{data.Viewport.y},{data.Viewport.z},{data.Viewport.w}");
            }
            else if (frame == 200 && options.Split(',').FirstOrDefault(o => o.StartsWith("save=")) is string save && SceneManager.Active is { } scene)
            {
                Debug.Log($"[Camera] saved {save[5..]}: {SceneManager.SaveAs(scene, save[5..])}");
            }
        }

        [UnmanagedCallersOnly]
        public static int Init(nint enginePtr, uint moduleID)
        {
            ScriptRuntime.Initialize(enginePtr, moduleID);
            EditorLog.Attach();
            Subsystem.Register<xg.editor.Tools>();
            SceneUndo.Initialize();
            xg.editor.ComponentEditors.Register(new CameraDataEditor());
            xg.editor.ComponentEditors.Register(new CameraPreview());
            xg.editor.ComponentEditors.Register(new AudioSourcePreview());
            xg.editor.ComponentEditors.Register(new AudioPortalPreview());
            xg.editor.ComponentEditors.Register(new AudioListenerPreview());
            xg.editor.ComponentEditors.Register(_meshRendererEditor);
            xg.editor.ComponentEditors.Register(new ArchetypeDriverDataEditor());
            PlayMode.Initialize();
            ProjectService.Open();
            if (!ModulesPanel.Standalone)
                EditorLayout.Load();
            InterfaceSettingsPage.Load();
            ShortcutsSettingsPage.Load();
            SceneCommands.RegisterMenus();
            SceneManager.Initialize();

            // Example: register a managed log callback
            ScriptRuntime.AddLogCallback(OnLog);
            TestVector3();
            TestVector2();
            TestQuaternion();
            TestMatrix4x4();
            
            Subsystem.Register<SampleSubsystem>("managed.system").Name = "managed.system";
            Subsystem.Register(new SampleSubsystem { Name = "managed.temp" }, "managed.temp");
            Debug.Log($"[Debug] Subsystem managed.temp unregistered: {Subsystem.Unregister("managed.temp")}, registered: [{string.Join(", ", Subsystem.Names)}]");
            Subsystem.Register<SampleSubsystem>("managed.system");

            if (ModulesPanel.Standalone)
            {
                xg.imui.Panel.Open<ModulesPanel>();
                Debug.Log("[Modules] Standalone Modules window");
                return 1;
            }
            EditorShell.Install();
            ScenePanel scene = xg.imui.Panel.Open<ScenePanel>();
            GamePanel game = xg.imui.Panel.Open<GamePanel>();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "scenepanel")
                scene.Focus();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "game")
                game.Focus();

            HierarchyPanel hierarchy = xg.imui.Panel.Open<HierarchyPanel>();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "hierarchy")
            {
                hierarchy.Focus();
                hierarchy.ExpandAll();
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT")))
                    hierarchy.SelectByName(Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT")!);
            }

            InspectorPanel inspector = xg.imui.Panel.Open<InspectorPanel>();
            string? inspectTarget = Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT");
            if (int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_TAB"), out int inspectTab))
                inspector.SelectedTab = inspectTab;
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_ADD") == "1")
                inspector.OpenAddComponent(30);
            string? inspectAddType = Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_ADDTYPE");
            if (!string.IsNullOrEmpty(inspectAddType))
                inspector.AddComponentWhenSelected(inspectAddType);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "inspector")
            {
                inspector.Focus();
                hierarchy.ExpandAll();
                if (!string.IsNullOrEmpty(inspectTarget))
                    hierarchy.SelectByName(inspectTarget);
            }

            ConsolePanel console = xg.imui.Panel.Open<ConsolePanel>();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "console")
            {
                console.Focus();
                console.SelectLatestError();
            }
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CONSOLE_COLLAPSE") == "1")
                console.SetCollapse(true);
            foreach (string level in (Environment.GetEnvironmentVariable("XG_UI_TEST_CONSOLE_HIDE") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries))
                if (Enum.TryParse(level, true, out MessageType hidden))
                    console.SetLevelVisible(hidden, false);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CONSOLE_SOURCE") == "open")
                console.OpenSourceFilter();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CONSOLE_MODULE") == "open")
                console.OpenModuleFilter();

            NavigatorPanel navigator = xg.imui.Panel.Open<NavigatorPanel>();
            string? navFolder = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_FOLDER");
            if (!string.IsNullOrEmpty(navFolder))
                navigator.SetFolder(navFolder);
            string? navMode = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_MODE");
            if (!string.IsNullOrEmpty(navMode))
                navigator.SetMode(navMode);
            string? navTags = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_TAGS");
            if (!string.IsNullOrEmpty(navTags))
                navigator.SetTags(navTags);
            string? navType = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_TYPE");
            if (!string.IsNullOrEmpty(navType))
                navigator.TypeTags(navType, 30);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_BOOKMARKS") == "1")
                navigator.OpenBookmarks(30);
            string? navSort = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_SORT");
            if (!string.IsNullOrEmpty(navSort))
                navigator.SetSort(navSort);
            string? navOptions = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_OPTIONS");
            if (!string.IsNullOrEmpty(navOptions))
                navigator.SetOptions(navOptions);
            string? navKinds = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_KINDS");
            if (!string.IsNullOrEmpty(navKinds))
                navigator.SetKinds(navKinds);
            string? navView = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_VIEW");
            if (!string.IsNullOrEmpty(navView))
                navigator.SetView(navView);
            string? navDetailSort = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_DETAILSORT");
            if (!string.IsNullOrEmpty(navDetailSort))
                navigator.SetDetailSort(navDetailSort);
            string? navRename = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_RENAME");
            int renameColon = navRename?.LastIndexOf(':') ?? -1;
            if (navRename is not null && renameColon > 0)
            {
                string renameFrom = navRename[..renameColon];
                string renameTo = navRename[(renameColon + 1)..];
                if (xg.editor.AssetNames.Extension(renameTo).Length == 0)
                    renameTo += xg.editor.AssetNames.Extension(renameFrom);
                string? error = ProjectService.Assets?.Rename(renameFrom, renameTo);
                Debug.Log($"[Debug] Navigator rename {navRename}: {error ?? "ok"}");
            }
            string? testItems = Environment.GetEnvironmentVariable("XG_ASSET_TEST_ITEMS");
            if (!string.IsNullOrEmpty(testItems) && ProjectService.Assets is { } testAssets)
            {
                xg.editor.ImportedAssetItem[] imported = { new("mesh", "Root/Body"), new("mesh", "Root/Body"), new("hierarchy", "Root") };
                var first = testAssets.UpdateItems(testItems, imported);
                var second = testAssets.UpdateItems(testItems, imported);
                var renamed = testAssets.UpdateItems(testItems, new xg.editor.ImportedAssetItem[] { new("mesh", "Root/Torso"), new("hierarchy", "Root") });
                var restored = testAssets.UpdateItems(testItems, imported);
                Debug.Log($"[Assets] items of {testItems}: {first?.Assigned.Count} assigned, reimport keeps GUIDs {first?.Assigned.SequenceEqual(second!.Assigned)}, " +
                    $"rename adds {renamed?.Items.Count - second?.Items.Count}, restore keeps GUIDs {first?.Assigned.SequenceEqual(restored!.Assigned)}");
            }
            if (Environment.GetEnvironmentVariable("XG_ASSET_TEST_IMPORT") == "1" && ProjectService.Assets is { } importAssets)
            {
                importAssets.BuildAll();
                int built = 0, valid = 0;
                foreach (AssetEntry entry in importAssets.Index.Entries.Where(e => !e.IsFolder && importAssets.Pipeline.CanImport(e.RelPath)))
                {
                    string guid = importAssets.GuidOf(entry.RelPath)!;
                    if (importAssets.Pipeline.FindFile(guid, xg.editor.TextureAssets.ProcessedExtension) is not string file)
                        continue;
                    built++;
                    byte[] bytes = File.ReadAllBytes(file);
                    xg.editor.AssetMeta meta = xg.editor.AssetMeta.Read(importAssets.FullPath(xg.editor.AssetMeta.PathFor(entry.RelPath)));
                    ResourceID id = ResourceID.Parse($"{guid}/{meta.Items[0].Guid}");
                    if (Resources.ValidateChunkFile(bytes) == ChunkFileStatus.Valid && Resources.FindChunk(bytes, id.Chunk, xg.editor.TextureAssets.PixelsChunk, out _, out ulong size) && size > 0)
                        valid++;
                }
                Debug.Log($"[Assets] import test: {built} texture(s) built, {valid} readable by the native chunk reader");
            }
            string? navRenameOpen = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_RENAME_OPEN");
            if (!string.IsNullOrEmpty(navRenameOpen))
                RenameDialog.Open(navRenameOpen, new RenameOptions { DelayFrames = 30 });
            string? navContext = Environment.GetEnvironmentVariable("XG_UI_TEST_NAV_CONTEXT");
            if (!string.IsNullOrEmpty(navContext))
                navigator.OpenContextMenu(navContext, 30);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "navigator")
                navigator.Focus();
            if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XG_UI_TEST_KITS")))
            {
                KitsPanel kits = xg.imui.Panel.Open<KitsPanel>();
                kits.Focus();
            }

            ToolsPanel ribbon = xg.imui.Panel.Open<ToolsPanel>();
            if (Enum.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_RIBBON_SIDE"), true, out xg.imui.RibbonSide ribbonSide))
                ribbon.Ribbon.Side = ribbonSide;
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "ribbon")
            {
                ribbon.Focus();
                if (!string.IsNullOrEmpty(inspectTarget))
                {
                    hierarchy.ExpandAll();
                    hierarchy.SelectByName(inspectTarget);
                }
            }
            if (int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_RIBBON_TAB"), out int ribbonTab))
                ribbon.Ribbon.SelectedIndex = ribbonTab;
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_LOCK") == "1")
                inspector.LockWhenShowing();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_EXTRA") == "1")
                Subsystem.Get<xg.editor.Tools>()?.OpenPanel<InspectorPanel>();
            string? selectAfter = Environment.GetEnvironmentVariable("XG_UI_TEST_SELECT_AFTER");
            if (!string.IsNullOrEmpty(selectAfter))
                hierarchy.SelectByNameLater(selectAfter, 60);
            string? ribbonMore = Environment.GetEnvironmentVariable("XG_UI_TEST_RIBBON_MORE");
            if (!string.IsNullOrEmpty(ribbonMore))
                ribbon.Ribbon.RequestOverflow(ribbonMore, 30);

            _testWindow = xg.imui.Panel.Open<ManagedTestWindow>();
            xg.imui.Panel.Open<ManagedFloatingWindow>();
            xg.imui.Panel.Open<ManagedSceneViewWindow>();
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOCUS") == "managed")
                _testWindow.Focus();
            Debug.Log($"[Debug] Managed Test registered: {_testWindow.IsRegistered}, xgImUIKit API {xg.imui.ImUI.NativeApiVersion}");
            string? inspectAsset = Environment.GetEnvironmentVariable("XG_UI_TEST_INSPECT_ASSET");
            if (!string.IsNullOrEmpty(inspectAsset))
            {
                xg.editor.Selection.Set(new xg.editor.AssetRef(inspectAsset));
                inspector.Focus();
            }
            string? textureTests = Environment.GetEnvironmentVariable("XG_ASSET_TEST_TEXTURE");
            if (!string.IsNullOrEmpty(textureTests) && ProjectService.Assets is { } textureAssets)
            {
                foreach (string test in textureTests.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    int colon = test.IndexOf(':');
                    string path = test[..colon];
                    string guid = textureAssets.GuidOf(path) ?? string.Empty;
                    xg.editor.AssetMeta meta = xg.editor.AssetMeta.Read(textureAssets.FullPath(xg.editor.AssetMeta.PathFor(path)));
                    var process = meta.ProcessSettings;
                    xg.editor.TextureSettings.From(process).WithText(test[(colon + 1)..]).WriteTo(process);
                    textureAssets.SetProcessSettings(path, process);
                    textureAssets.BuildAll();
                    string file = textureAssets.Pipeline.FindFile(guid, xg.editor.TextureAssets.ProcessedExtension) ?? string.Empty;
                    byte[] bytes = file.Length > 0 ? File.ReadAllBytes(file) : Array.Empty<byte>();
                    meta = xg.editor.AssetMeta.Read(textureAssets.FullPath(xg.editor.AssetMeta.PathFor(path)));
                    ResourceGUID item = ResourceID.Parse($"{guid}/{meta.Items[0].Guid}").Chunk;
                    Resources.FindChunk(bytes, item, xg.editor.TextureAssets.PixelsChunk, out _, out ulong size);
                    var chunk = xg.editor.ChunkFile.Parse(bytes).Items[0].Chunks.First(c => c.Type == xg.editor.TextureAssets.PixelsChunk);
                    Debug.Log($"[Assets] texture test {test}: {(xg.editor.TextureHardwareFormat)chunk.Extra}, {size} byte(s), native {Resources.ValidateChunkFile(bytes)}");
                }
            }
            ResourceSmoke.Init();
            if (Environment.GetEnvironmentVariable("XG_JOB_TEST") == "1")
                ManagedJobTest();
            TextureSmoke.Init();
            RenderFeatureSmoke.Init();
            ModelSmoke.Init();
            MaterialSmoke.Init();
            ArchetypeSmoke.Init();
            TransformSmoke.Init();
            DataSmoke.Init();
            PhysicsSmoke.Init();
            EditorLayout.ApplyPanels(false);
            ModulesPanel.ApplyStartupFocus();
            return 1;
        }

        static ManagedTestWindow _testWindow = null!;


        static int _selectionFrames;
        static long _updateFrames;

        // XG_UI_TEST_SELECT_ADD=<asset path> adds that asset to the selection after 60 frames, and
        // XG_UI_TEST_SELECT_SET=<asset path> replaces the selection with it after 120 frames.
        // XG_JOB_TEST=1: 16 managed worker jobs (one throws on purpose), joined by a main-thread continuation.
        private static void PipelineEditTest(string spec)
        {
            string[] parts = spec.Split(':');
            PipelineEditorPanel panel = PipelineEditorPanel.Open(parts[0]);
            if (panel.Driver is not { } driver)
                return;
            foreach (string option in parts.Skip(1))
            {
                string[] pair = option.Split('=', 2);
                string value = pair.Length > 1 ? pair[1] : string.Empty;
                switch (pair[0])
                {
                    case "select":
                        Debug.Log($"[Debug] Pipeline editor select {value}: {panel.View.SelectByType(value)}");
                        break;
                    case "tab" when int.TryParse(value, out int tab):
                        panel.View.Tab = tab;
                        break;
                    case "preview":
                        panel.View.PreviewOpen = value != "0";
                        break;
                    case "selectcode":
                        Debug.Log($"[Debug] Pipeline editor select code {value}: {panel.View.SelectCode(value)}");
                        break;
                    case "stage":
                        PipelineEditorView.LogStage = true;
                        panel.View.StagePreview = value is "before" or "after";
                        panel.View.StageAfter = value == "after";
                        Debug.Log($"[Debug] Pipeline editor stage {value}");
                        break;
                    case "base":
                        driver.SetBase(value);
                        Debug.Log($"[Debug] Pipeline editor base {value}");
                        break;
                    case "view":
                        if (value == "frame")
                            panel.View.FrameSelection();
                        else if (value == "reset")
                            panel.View.ResetView();
                        break;
                    case "widths" when value.Split(',') is { Length: 2 } widths:
                        panel.View.LeftWidth = float.Parse(widths[0], System.Globalization.CultureInfo.InvariantCulture);
                        panel.View.RightWidth = float.Parse(widths[1], System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "autoapply":
                        driver.AutoApply = value != "0";
                        break;
                    case "tier" when xg.editor.PipelineAsset.ParseTier(value) is RenderQualityTier tier:
                        PipelineRuntime.EditorTier = tier;
                        break;
                    case "add":
                    {
                        xg.editor.PipelineFeatureAsset added = driver.Add(value, panel.View.SelectedFeature?.Id);
                        panel.View.Select(added);
                        Debug.Log($"[Debug] Pipeline added {added.Key} at {added.Gap} (pending: {driver.HasPendingChanges})");
                        break;
                    }
                    case "set" when value.Split('=', 2) is { Length: 2 } assignment && assignment[0].LastIndexOf('.') is int dot and > 0:
                    {
                        string type = assignment[0][..dot];
                        string setting = assignment[0][(dot + 1)..];
                        float[] values = assignment[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                        if (driver.Draft.Features.FirstOrDefault(f => f.Type == type || f.Key == type) is { } feature)
                        {
                            driver.SetSetting(feature.Id, setting, values, panel.View.EditTier);
                            Debug.Log($"[Debug] Pipeline set {feature.Key}.{setting} = {assignment[1]} (pending: {driver.HasPendingChanges})");
                        }
                        else if (RenderFeatures.GetInstances().Any(i => i.Key == type && !PipelineRuntime.IsApplied(i.Handle)))
                        {
                            driver.SetCodeSetting(type, setting, values);
                            Debug.Log($"[Debug] Pipeline stored {type}.{setting} = {assignment[1]} for the instance added from code (pending: {driver.HasPendingChanges})");
                        }
                        else
                            Debug.LogWarning($"[Debug] Pipeline has no {type} feature");
                        break;
                    }
                    case "active" when ProjectService.Assets is { } assets && driver.Guid is string guid:
                    {
                        xg.editor.SettingsFile file = new(PipelineRuntime.SettingsPath(assets.ProjectRoot));
                        file.Set(PipelineRuntime.DefaultKey, guid);
                        file.Apply();
                        PipelineRuntime.ReloadSettings();
                        Debug.Log($"[Debug] Pipeline {driver.Path} is now the default pipeline (wrote {file.Path})");
                        break;
                    }
                    case "hold" when value.Split('=') is { Length: 2 } hold:
                        driver.SetCodeEnabled(hold[0], hold[1] switch { "on" => true, "off" => false, _ => null });
                        Debug.Log($"[Debug] Pipeline holds {hold[0]} {hold[1]} (pending: {driver.HasPendingChanges})");
                        break;
                    case "save":
                        driver.Apply();
                        Debug.Log($"[Debug] Pipeline saved {driver.Path} (pending: {driver.HasPendingChanges})");
                        break;
                }
            }
        }

        // XG_UI_TEST_PIPELINE_EDIT options run later: codeset=<key>=on|off at frame 120 turns a code instance on or off as
        // its code would (a held one goes back to the held state on the next update), release=<key> at 240 gives it back
        // to its code, and the code instances' states are logged at 180 and 300.
        private static void PipelineCodeHoldTest(string spec, int frame, PipelineToolDriver driver)
        {
            foreach (string option in spec.Split(':').Skip(1))
            {
                string[] pair = option.Split('=', 2);
                string value = pair.Length > 1 ? pair[1] : string.Empty;
                if (frame == 120 && pair[0] == "codeset" && value.Split('=') is { Length: 2 } set
                    && RenderFeatures.GetInstances().FirstOrDefault(i => i.Key == set[0]) is { } instance)
                {
                    RenderFeatures.SetEnabled(instance.Handle, set[1] == "on");
                    Debug.Log($"[Debug] Pipeline code test: {set[0]} set {set[1]} from code");
                }
                else if (frame == 240 && pair[0] == "release")
                {
                    driver.SetCodeEnabled(value, null);
                    Debug.Log($"[Debug] Pipeline gives {value} back to its code (pending: {driver.HasPendingChanges})");
                }
            }
            if (frame is 180 or 300)
                foreach (RenderFeatureInstanceInfo code in RenderFeatures.GetInstances().Where(i => !PipelineRuntime.IsApplied(i.Handle)))
                    Debug.Log($"[Debug] Pipeline code instance {code.Key} at frame {frame}: {code.State}, held {driver.Draft.CodeEnabledState(code.Key)?.ToString() ?? "no"}");
        }

        private static void ManagedJobTest()
        {
            int mainThread = Environment.CurrentManagedThreadId;
            int ran = 0;
            HashSet<int> threads = new();
            List<JobHandle> work = new();
            for (int i = 0; i < 16; i++)
            {
                int index = i;
                work.Add(Jobs.Schedule(() =>
                {
                    Thread.Sleep(4);
                    lock (threads)
                        threads.Add(Environment.CurrentManagedThreadId);
                    Interlocked.Increment(ref ran);
                    if (index == 7)
                        throw new InvalidOperationException("expected test exception from a managed job");
                }));
            }
            Jobs.Schedule(() => Debug.Log($"[Jobs] managed: {Volatile.Read(ref ran)}/16 ran on {threads.Count} worker thread(s) (main thread among them: {threads.Contains(mainThread)}), " +
                $"continuation on the main thread: {(Environment.CurrentManagedThreadId == mainThread ? "yes" : "no")}, {Jobs.WorkerCount} worker(s)"), JobQueue.Main, work.ToArray());
        }

        private static void UpdateSelectionHooks()
        {
            int frame = ++_selectionFrames;
            if (frame == 20 && Environment.GetEnvironmentVariable("XG_UI_TEST_SCRIPT_BUILD") == "1")
                _ = ProjectService.BuildScripts();
            if (frame == 20 && Environment.GetEnvironmentVariable("XG_UI_TEST_MATERIAL_EDIT") is { Length: > 0 } materialEdit)
            {
                string[] parts = materialEdit.Split(':', 2);
                MaterialEditorPanel? panel = MaterialEditorPanel.Open(parts[0]);
                if (parts.Length > 1 && panel?.Driver is { } driver && parts[1].Split('=') is { Length: 2 } pair)
                {
                    float[] value = pair[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).Concat(new float[4]).Take(4).ToArray();
                    driver.SetParam(pair[0], value);
                    Debug.Log($"[Debug] Material draft {parts[0]}: {pair[0]} = {pair[1]} (pending: {driver.HasPendingChanges})");
                }
                if (Environment.GetEnvironmentVariable("XG_UI_TEST_MATERIAL_PREVIEW_MENU") == "1")
                    panel?.View.Preview.OpenMenu(30);
            }
            if (frame == 120 && _controlsHookLater is { } controlsLater)
            {
                _controlsHookLater = null;
                controlsLater();
            }
            if (frame == 20 && Environment.GetEnvironmentVariable("XG_UI_TEST_CONTROLS_EDIT") is { Length: > 0 } controlsEdit)
            {
                string[] parts = controlsEdit.Split(':');
                ControlProfileEditorPanel panel = ControlProfileEditorPanel.Open(parts[0]);
                foreach (string option in parts.Skip(1))
                {
                    string[] pair = option.Split('=', 2);
                    if (pair[0] == "select" && pair.Length > 1)
                        Debug.Log($"[Debug] Control profile editor select {pair[1]}: {panel.View.SelectControl(pair[1])}");
                    else if (pair[0] == "binding" && pair.Length > 1 && int.TryParse(pair[1].Split('/')[0], out int binding))
                        panel.View.SelectBinding(binding, pair[1].Contains('/') && int.TryParse(pair[1].Split('/')[1], out int part) ? part : -1);
                    else if (pair[0] == "tab" && pair.Length > 1 && int.TryParse(pair[1], out int tab))
                        panel.View.Tab = tab;
                    else if (pair[0] == "listen" && panel.View.SelectedControl is string control)
                        panel.View.StartListen(control, 0, -1);
                    else if (pair[0] == "controlid")
                        _controlsHookLater = () => panel.View.OpenControlIdList();
                    else if (pair[0] == "menu" && pair.Length > 1)
                    {
                        string[] at = pair[1].Split('/');
                        _controlsHookLater = () => panel.View.OpenBindingsMenu(at[0] == "list" ? -1 : int.Parse(at[0]), at.Length > 1 ? int.Parse(at[1]) : -1, new Vector2(300.0f, 120.0f));
                    }
                    else if (pair[0] == "save")
                        panel.Driver?.Apply();
                }
                if (panel.Driver is { } controls)
                    Debug.Log($"[Debug] Control profile editor: {controls.Path}, enum {controls.Enum?.FullName ?? "missing"}, {controls.ControlNames().Count} control(s), "
                        + $"{controls.Problems().Count} problem(s), unsaved {controls.HasPendingChanges}");
            }
            if (frame == 20 && Environment.GetEnvironmentVariable("XG_UI_TEST_ARCHETYPE_EDIT") is { Length: > 0 } objectEdit)
            {
                string[] parts = objectEdit.Split(':');
                ArchetypeEditorPanel panel = ArchetypeEditorPanel.Open(parts[0]);
                foreach (string option in parts.Skip(1))
                {
                    string[] pair = option.Split('=', 2);
                    if (pair[0] == "select" && pair.Length > 1)
                        Debug.Log($"[Debug] Archetype editor select {pair[1]}: {panel.View.SelectByName(pair[1])}");
                    else if (pair[0] == "tab" && pair.Length > 1 && int.TryParse(pair[1], out int tab))
                        panel.View.Tab = tab;
                    else if (pair[0] == "menu")
                        panel.View.Preview.OpenMenu(30);
                    else if (pair[0] == "autoapply")
                        panel.View.MaterialView.AutoApply = true;
                    else if (pair[0] == "editmaterial" && panel.Driver is { } owner && panel.View.Selected is string selectedId
                        && owner.Find(selectedId)?.Parts.FirstOrDefault(p => p.Material.Length > 0) is { } part)
                        panel.View.EditMaterial = part.Material;
                    else if (pair[0] == "addcomponent" && pair.Length > 1 && panel.Driver is { } author && panel.View.Selected is string authorId
                        && author.Find(authorId) is { } authorNode && xg.editor.ComponentCatalog.Types.FirstOrDefault(t => t.Type.Name == pair[1]) is { } componentType)
                    {
                        authorNode.Expose = xg.editor.ArchetypeNodeExpose.Actor;
                        panel.View.AddAuthored(author, authorNode, componentType);
                        Debug.Log($"[Debug] Object authored {componentType.Key} on {authorNode.Name}");
                    }
                    else if (pair[0] == "save" && panel.Driver is { } saved)
                    {
                        saved.Apply();
                        Debug.Log($"[Debug] Object saved {parts[0]} (pending: {saved.HasPendingChanges})");
                    }
                    else if (pair[0] == "edit" && pair.Length > 1 && panel.Driver is { } driver && panel.View.Selected is string id && driver.Find(id) is { } node)
                    {
                        node.Position = pair[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).Concat(new float[3]).Take(3).ToArray();
                        driver.Changed();
                        Debug.Log($"[Debug] Object draft {parts[0]}: {node.Name} position = {pair[1]} (pending: {driver.HasPendingChanges})");
                    }
                }
            }
            if (frame == 20 && Environment.GetEnvironmentVariable("XG_UI_TEST_PIPELINE_EDIT") is { Length: > 0 } pipelineEdit)
                PipelineEditTest(pipelineEdit);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_FRAME") is { Length: > 0 } frameTest)
                FramePanel.Test(frameTest, frame);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_VIEW_DEBUG") is { Length: > 0 } viewDebugTest)
                RenderViewPanel.Test(viewDebugTest, frame);
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_PIPELINE_EDIT") is { Length: > 0 } pipelineMenu && pipelineMenu.Split(':').Contains("menu")
                && xg.imui.ImUI.RegisteredPanels.OfType<PipelineEditorPanel>().FirstOrDefault() is { Driver: { } menuDriver } menuPanel)
            {
                if (pipelineMenu.Split(':').FirstOrDefault(o => o.StartsWith("hold=", StringComparison.Ordinal)) is string held
                    && RenderFeatures.GetInstances().FirstOrDefault(i => i.Key == held[5..].Split('=')[0]) is { } heldCode)
                    menuPanel.View.OpenCodeMenu(menuDriver, heldCode, new xg.math.Vector2(300.0f, 200.0f));
                else if (menuPanel.View.SelectedFeature is { } menuFeature)
                    menuPanel.View.OpenFeatureMenu(menuDriver, menuFeature, new xg.math.Vector2(300.0f, 200.0f));
                else
                    menuPanel.View.OpenAddMenu(menuDriver, new xg.math.Vector2(300.0f, 200.0f));
            }
            if (frame is 120 or 180 or 240 or 300 && Environment.GetEnvironmentVariable("XG_UI_TEST_PIPELINE_EDIT") is { Length: > 0 } pipelineHold
                && xg.imui.ImUI.RegisteredPanels.OfType<PipelineEditorPanel>().FirstOrDefault()?.Driver is { } holdDriver)
                PipelineCodeHoldTest(pipelineHold, frame, holdDriver);
            if (frame == 180 && Environment.GetEnvironmentVariable("XG_UI_TEST_PIPELINE_EDIT") is { Length: > 0 }
                && xg.imui.ImUI.RegisteredPanels.OfType<PipelineEditorPanel>().FirstOrDefault()?.Driver is { } pipelineCheck)
            {
                Debug.Log($"[Debug] Pipeline {pipelineCheck.Path}: {pipelineCheck.Draft.Features.Count} feature(s), pending {pipelineCheck.HasPendingChanges}, "
                    + $"active {pipelineCheck.IsActive}, tier {PipelineRuntime.Tier}, problems {pipelineCheck.Problems().Count}");
                foreach (xg.editor.PipelineFeatureAsset feature in pipelineCheck.Draft.Features)
                    Debug.Log($"[Debug] Pipeline feature {feature.Key} at {feature.Gap}: {PipelineEditorView.StatusOf(pipelineCheck, feature, PipelineRuntime.Tier).Text}");
            }
            if (frame == 120 && Environment.GetEnvironmentVariable("XG_UI_TEST_ARCHETYPE_EDIT") is { Length: > 0 } objectParam
                && objectParam.Split(':').FirstOrDefault(o => o.StartsWith("materialparam=")) is string paramOption
                && paramOption["materialparam=".Length..].Split('=') is { Length: 2 } param
                && xg.imui.ImUI.RegisteredPanels.OfType<ArchetypeEditorPanel>().FirstOrDefault()?.View.MaterialView is { Driver: { } edited } materialView)
            {
                float[] value = param[1].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).Concat(new float[4]).Take(4).ToArray();
                edited.SetParam(param[0], value);
                Debug.Log($"[Debug] Object material draft {edited.Path}: {param[0]} = {param[1]} (auto apply {materialView.AutoApply}, pending {edited.HasPendingChanges})");
            }
            if (frame == 200 && Environment.GetEnvironmentVariable("XG_UI_TEST_ARCHETYPE_EDIT") is { Length: > 0 } objectCheck && objectCheck.Contains("materialparam=")
                && xg.imui.ImUI.RegisteredPanels.OfType<ArchetypeEditorPanel>().FirstOrDefault()?.View.MaterialView.Driver is { } applied)
                Debug.Log($"[Debug] Object material {applied.Path} still unsaved: {applied.HasPendingChanges}, draft material {xg.imui.ImUI.RegisteredPanels.OfType<ArchetypeEditorPanel>().First().View.MaterialView.DraftMaterial}");
            if (frame == 40 && Environment.GetEnvironmentVariable("XG_UI_TEST_SAVE_AS") is { Length: > 0 } saveAsKind)
            {
                if (saveAsKind == "scene" && SceneManager.Active is { } activeScene)
                    SceneDialogs.OpenSaveAs(activeScene);
                else if (saveAsKind == "material")
                    MaterialEditorPanel.Open("Assets/Materials/Bear.xcm");
                else if (saveAsKind == "archetype")
                    ArchetypeEditorPanel.Open("Assets/Models/bear.xco");
                if (Environment.GetEnvironmentVariable("XG_UI_TEST_FOLDER_FIELD") is { Length: > 0 } folderHook)
                    SaveAsDialog.Folder.OpenLater(30, folderHook is "newfolder" or "create", folderHook == "create");
                Debug.Log($"[Debug] Save as test: {saveAsKind}");
            }
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_SAVE_INTO") is { Length: > 0 } saveInto && ProjectService.Assets is { } saveAssets
                && SceneManager.Active is { } saveScene)
            {
                string folder = saveInto[..saveInto.LastIndexOf('/')];
                string parent = folder[..folder.LastIndexOf('/')];
                string? folderError = saveAssets.CreateFolder(parent, folder[(folder.LastIndexOf('/') + 1)..], out string created);
                SceneManager.CreateActor("Saved Actor");
                bool saved = SceneManager.SaveAs(saveScene, saveInto);
                Debug.Log($"[Debug] Save into {saveInto}: folder {(folderError ?? "created " + created)}, saved {saved}, exists {File.Exists(saveAssets.FullPath(saveInto))}, " +
                    $"listed {saveAssets.Index.IsDirectory(folder)}");
            }
            if (frame == 80 && Environment.GetEnvironmentVariable("XG_UI_TEST_SAVE_AS") is { Length: > 0 } saveAsLater)
            {
                if (saveAsLater == "material")
                    xg.imui.ImUI.RegisteredPanels.OfType<MaterialEditorPanel>().FirstOrDefault()?.View.SaveAs();
                else if (saveAsLater == "archetype")
                    xg.imui.ImUI.RegisteredPanels.OfType<ArchetypeEditorPanel>().FirstOrDefault()?.View.SaveAs();
            }
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_CREATE") is { Length: > 0 } createTest)
                AssetCreate.Hook(createTest, frame);
            if (Environment.GetEnvironmentVariable("XG_CAMERA_TEST") is { Length: > 0 } cameraTest)
                CameraTest(frame, cameraTest);
            if (Environment.GetEnvironmentVariable("XG_ENGINE_ASSETS_TEST") == "1")
                EngineAssetsTest(frame);
            if (Environment.GetEnvironmentVariable("XG_RUNTIME_MESH_TEST") is { Length: > 0 } runtimeMeshTest)
                RuntimeMeshTest(frame, runtimeMeshTest);
            if (Environment.GetEnvironmentVariable("XG_RENDER_TARGET_TEST") is { Length: > 0 } targetTest)
                RenderTargetTest(frame, targetTest);
            if (Environment.GetEnvironmentVariable("XG_RENDER_POST_TEST") is { Length: > 0 } postTest)
                PostTest(frame, postTest);
            if (Environment.GetEnvironmentVariable("XG_RENDER_TEST") == "1")
                RenderTest(frame);
            if (Environment.GetEnvironmentVariable("XG_RENDER_INSTANCE_TEST") is { Length: > 0 } instanceTest)
                InstanceTest(frame, instanceTest);
            if (Environment.GetEnvironmentVariable("XG_UI_TEST_MESH_RENDERER") is { Length: > 0 } meshTest)
                MeshRendererTest(frame, meshTest);
            if (frame == 30 && Environment.GetEnvironmentVariable("XG_UI_TEST_TASKS_CANCEL") is { Length: > 0 } cancelName)
            {
                BackgroundTask? task = BackgroundTasks.Find(cancelName);
                Debug.Log($"[Debug] Cancel task {cancelName}: {(task is null ? "not found" : task.Title + ", " + task.State)}");
                task?.Cancel();
            }
            if (frame == 60 && Environment.GetEnvironmentVariable("XG_UI_TEST_SELECT_ADD") is { Length: > 0 } add)
            {
                xg.editor.Selection.Add(new xg.editor.AssetRef(add));
                Debug.Log($"[Debug] Selection add {add}: {xg.editor.Selection.Count} item(s)");
            }
            if (frame == 120 && Environment.GetEnvironmentVariable("XG_UI_TEST_SELECT_SET") is { Length: > 0 } set)
            {
                xg.editor.Selection.Set(new xg.editor.AssetRef(set));
                Debug.Log($"[Debug] Selection set {set}");
            }
        }

        [UnmanagedCallersOnly]
        public static void Update(float dt)
        {
            ProjectService.Assets?.Update();
            ProjectService.Update();
            PipelineRuntime.Update();
            PhysicsRuntime.Update();
            AudioMixerDriver.Shared.Update();
            AudioMixerPanel.UpdateHook();
            AssetThumbnails.NewFrame();
            xg.editor.DragPayload.Tick();
            AssetDropTest.Update();
            PlayMode.Update(dt);
            UpdateSelectionHooks();
            long frames = ++_updateFrames;
            ResourceSmoke.Update(frames);
            TextureSmoke.Update();
            RenderFeatureSmoke.Update();
            ModelSmoke.Update();
            MaterialSmoke.Update();
            ArchetypeSmoke.Update();
            ThumbnailSmoke.Update();
            CompositionThumbnails.Update();
            CompositionComponents.Update();
            SceneManager.Update();
            SceneUndo.Update();
            PrefabInstances.Update();
            PrefabSmoke.Update();
            PrefabRuntimeSmoke.Update();
            PrefabBenchmark.Update();
            ComponentGizmos.Update();
            SelectionOutlines.Update();
            SceneSmoke.Update();
            TransformSmoke.Update();
            DataSmoke.Update();
            PhysicsSmoke.Update();
            PhysicsMaterialSmoke.Update();
            xg.editor.AudioSmoke.Update();
            AudioEventLibrary.Update();
            PhysicsZoneSmoke.Update();
            PhysicsHullSmoke.Update();
            PhysicsHullEditSmoke.Update();
            ModulesPanel.UpdateHooks();
            if (!ModulesPanel.Standalone)
                EditorLayout.Tick();
        }

        [UnmanagedCallersOnly]
        public static void Shutdown()
        {
            ResourceSmoke.Shutdown();
            if (!ModulesPanel.Standalone)
                EditorLayout.Save();
            xg.imui.ImUI.ShutdownAll();
            ProjectService.Assets?.Flush();
            ProjectService.Shutdown();
            EditorLog.Detach();
            ScriptRuntime.Shutdown();
        }

        private static void OnLog(MessageType type, IntPtr msgPtr)
        {
            string msg = Marshal.PtrToStringAnsi(msgPtr) ?? string.Empty;
           // Console.WriteLine($"[{type}] {msg} waasdadsds");
        }

        public class TestType
        {
            public int Health { get; set; }
            public string Name { get; set; } = string.Empty;
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        public static void OnMessage(nint typeName, nint payload, int payloadSize)
        {
            try
            {
                string typeNameStr = Marshal.PtrToStringUTF8(typeName) ?? string.Empty;

                if (payload == 0 || payloadSize == 0)
                    return;

                if (ScriptRuntime.PayloadMode == PayloadMode.BINARY)
                {
                    // Build interop struct
                    var msg = new ScriptMessageInterop
                    {
                        Payload = (byte*)payload,
                        PayloadSize = payloadSize,
                        TypeName = typeNameStr,
                        SourceID = 0 // managed
                    };

                    var parser = new ScriptMessageParser(msg);

                    // Example decode for TestType
                    if (typeNameStr == "TestType")
                    {
                        int health = parser.ReadPrimitive<int>();
                        string name = parser.ReadString();

                        var obj = new TestType { Health = health, Name = name };

                        ScriptRuntime.DispatchMessage(typeNameStr, obj);
                        return;
                    }

                    Console.WriteLine($"[Managed] Unknown binary type: {typeNameStr}");
                    return;
                }
                else
                {
                    // JSON path (your existing logic)
                    byte[] data = new byte[payloadSize];
                    Marshal.Copy(payload, data, 0, payloadSize);

                    string json = Encoding.UTF8.GetString(data);
                    Console.WriteLine($"[Managed] Raw JSON: {json}");

                    if (typeNameStr == "TestType")
                    {
                        var obj2 = JsonSerializer.Deserialize<TestType>(json);
                        if (obj2 is not null)
                            ScriptRuntime.DispatchMessage(typeNameStr, obj2);
                    }
                    else
                    {
                        Console.WriteLine($"Unknown type {typeNameStr}: {json}");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        public static void TestVector3()
        {
            Console.WriteLine("=== XGE Vec3 Interop Test ===");

            Vector3 a = new Vector3(1, 2, 3);
            Vector3 b = new Vector3(4, 5, 6);
            Vector3 min = new Vector3(0, 0, 0);
            Vector3 max = new Vector3(10, 10, 10);

            Matrix4x4 identity = new Matrix4x4
            {
                m00 = 1,
                m01 = 0,
                m02 = 0,
                m03 = 0,
                m10 = 0,
                m11 = 1,
                m12 = 0,
                m13 = 0,
                m20 = 0,
                m21 = 0,
                m22 = 1,
                m23 = 0,
                m30 = 0,
                m31 = 0,
                m32 = 0,
                m33 = 1
            };

            // Arithmetic
            Console.WriteLine($"Add: {a.Add(b).x}, {a.Add(b).y}, {a.Add(b).z}");
            Console.WriteLine($"Sub: {a.Sub(b).x}, {a.Sub(b).y}, {a.Sub(b).z}");
            Console.WriteLine($"Mul: {a.Mul(2).x}, {a.Mul(2).y}, {a.Mul(2).z}");
            Console.WriteLine($"Div: {a.Div(2).x}, {a.Div(2).y}, {a.Div(2).z}");

            // Vector math
            Console.WriteLine($"Length(a): {a.Length()}");
            Console.WriteLine($"LengthSquared(a): {a.LengthSquared()}");
            Vector3 norm = a.Normalized();
            Console.WriteLine($"Normalize(a): {norm.x}, {norm.y}, {norm.z}");

            Console.WriteLine($"Dot(a,b): {a.Dot(b)}");
            Vector3 cross = a.Cross(b);
            Console.WriteLine($"Cross(a,b): {cross.x}, {cross.y}, {cross.z}");

            // Distance
            Console.WriteLine($"Distance(a,b): {a.Distance(b)}");
            Console.WriteLine($"DistanceSquared(a,b): {a.DistanceSquared(b)}");

            // Lerp / Min / Max / Clamp
            Vector3 lerp = a.Lerp(b, 0.5f);
            Console.WriteLine($"Lerp(a,b,0.5): {lerp.x}, {lerp.y}, {lerp.z}");

            Vector3 minv = a.Min(b);
            Console.WriteLine($"Min(a,b): {minv.x}, {minv.y}, {minv.z}");

            Vector3 maxv = a.Max(b);
            Console.WriteLine($"Max(a,b): {maxv.x}, {maxv.y}, {maxv.z}");

            Vector3 clamped = a.Clamp(min, max);
            Console.WriteLine($"Clamp(a,0..10): {clamped.x}, {clamped.y}, {clamped.z}");

            // Transform
            Vector3 transformed = a.Transform(identity);
            Console.WriteLine($"Transform(a, identity): {transformed.x}, {transformed.y}, {transformed.z}");

            Vector3 dirTransformed = a.TransformDirection(identity);
            Console.WriteLine($"TransformDirection(a, identity): {dirTransformed.x}, {dirTransformed.y}, {dirTransformed.z}");

            // Utility
            Console.WriteLine($"IsZero(a): {a.IsZero()}");
            Console.WriteLine($"IsEqual(a,b): {a.IsEqual(b)}");
            Console.WriteLine($"IsEqual(a,a): {a.IsEqual(a)}");

            Console.WriteLine("=== XGE Vec3 Interop Test Complete ===");
        }

        public static void TestVector2()
        {
            Console.WriteLine("=== XGE Vec2 Interop Test ===");

            Vector2 a = new Vector2(3f, 4f);
            Vector2 b = new Vector2(1f, 2f);
            Vector2 min = new Vector2(0f, 0f);
            Vector2 max = new Vector2(10f, 10f);

            // Arithmetic
            Vector2 add = a.Add(b);
            Console.WriteLine($"Add(a,b): {add.x}, {add.y}");

            Vector2 sub = a.Sub(b);
            Console.WriteLine($"Sub(a,b): {sub.x}, {sub.y}");

            Vector2 mul = a.Mul(2f);
            Console.WriteLine($"Mul(a,2): {mul.x}, {mul.y}");

            Vector2 div = a.Div(2f);
            Console.WriteLine($"Div(a,2): {div.x}, {div.y}");

            // Vector math
            Console.WriteLine($"Length(a): {a.Length()}");
            Console.WriteLine($"LengthSquared(a): {a.LengthSquared()}");

            Vector2 norm = a.Normalized();
            Console.WriteLine($"Normalize(a): {norm.x}, {norm.y}");

            Console.WriteLine($"Dot(a,b): {a.Dot(b)}");

            // Distance
            Console.WriteLine($"Distance(a,b): {a.Distance(b)}");
            Console.WriteLine($"DistanceSquared(a,b): {a.DistanceSquared(b)}");

            // Lerp / Min / Max / Clamp
            Vector2 lerp = a.Lerp(b, 0.5f);
            Console.WriteLine($"Lerp(a,b,0.5): {lerp.x}, {lerp.y}");

            Vector2 minv = a.Min(b);
            Console.WriteLine($"Min(a,b): {minv.x}, {minv.y}");

            Vector2 maxv = a.Max(b);
            Console.WriteLine($"Max(a,b): {maxv.x}, {maxv.y}");

            Vector2 clamped = a.Clamp(min, max);
            Console.WriteLine($"Clamp(a,0..10): {clamped.x}, {clamped.y}");

            // Utility
            Console.WriteLine($"IsZero(a): {a.IsZero()}");
            Console.WriteLine($"IsEqual(a,b): {a.IsEqual(b)}");
            Console.WriteLine($"IsEqual(a,a): {a.IsEqual(a)}");

            Console.WriteLine("=== XGE Vec2 Interop Test Complete ===");
        }

        public static void TestQuaternion()
        {
            Console.WriteLine("=== XGE Quaternion Interop Test ===");

            Quaternion qA = new Quaternion(0, 0.7071067f, 0, 0.7071067f); // 90° around Y
            Quaternion qB = new Quaternion(0.7071067f, 0, 0, 0.7071067f); // 90° around X

            // Arithmetic
            Quaternion add = qA.Add(qB);
            Console.WriteLine($"Add: {add.x}, {add.y}, {add.z}, {add.w}");

            Quaternion sub = qA.Sub(qB);
            Console.WriteLine($"Sub: {sub.x}, {sub.y}, {sub.z}, {sub.w}");

            Quaternion mulScalar = qA.Mul(2.0f);
            Console.WriteLine($"MulScalar: {mulScalar.x}, {mulScalar.y}, {mulScalar.z}, {mulScalar.w}");

            // Quaternion math
            Console.WriteLine($"Length(qA): {qA.Length()}");
            Console.WriteLine($"LengthSquared(qA): {qA.LengthSquared()}");

            Quaternion norm = qA.Normalized();
            Console.WriteLine($"Normalize(qA): {norm.x}, {norm.y}, {norm.z}, {norm.w}");

            Console.WriteLine($"Dot(qA,qB): {qA.Dot(qB)}");

            Quaternion conj = qA.Conjugate();
            Console.WriteLine($"Conjugate(qA): {conj.x}, {conj.y}, {conj.z}, {conj.w}");

            Quaternion inv = qA.Inverse();
            Console.WriteLine($"Inverse(qA): {inv.x}, {inv.y}, {inv.z}, {inv.w}");

            Quaternion mul = qA.Mul(qB);
            Console.WriteLine($"MulQuat(qA,qB): {mul.x}, {mul.y}, {mul.z}, {mul.w}");

            // Slerp
            Quaternion slerp = qA.Slerp(qB, 0.5f);
            Console.WriteLine($"Slerp(qA,qB,0.5): {slerp.x}, {slerp.y}, {slerp.z}, {slerp.w}");

            // Rotate vector
            Vector3 v = new Vector3(1, 0, 0);
            Vector3 vRot = qA.RotateVec3(v);
            Console.WriteLine($"RotateVec3(qA, (1,0,0)): {vRot.x}, {vRot.y}, {vRot.z}");

            // Identity check
            Console.WriteLine($"IsIdentity(qA): {qA.IsIdentity()}");

            // Equality
            Console.WriteLine($"IsEqual(qA,qB): {qA.IsEqual(qB)}");
            Console.WriteLine($"IsEqual(qA,qA): {qA.IsEqual(qA)}");

            Console.WriteLine("=== XGE Quaternion Interop Test Complete ===");
        }

        public static void TestMatrix4x4()
        {
            Console.WriteLine("=== XGE Matrix4x4 Interop Test ===");

            Matrix4x4 I = Matrix4x4.Identity();
            Console.WriteLine("Identity:");
            Console.WriteLine(I);

            Matrix4x4 T = Matrix4x4.Translation(3, 4, 5);
            Console.WriteLine("Translation(3,4,5):");
            Console.WriteLine(T);

            Matrix4x4 S = Matrix4x4.Scaling(2, 2, 2);
            Console.WriteLine("Scaling(2,2,2):");
            Console.WriteLine(S);

            Matrix4x4 RY = Matrix4x4.RotationY(MathF.PI * 0.5f);
            Console.WriteLine("RotationY(90°):");
            Console.WriteLine(RY);

            Matrix4x4 M = T * RY * S;
            Console.WriteLine("M = T * RY * S:");
            Console.WriteLine(M);

            Matrix4x4 MT = M.Transposed();
            Console.WriteLine("Transpose(M):");
            Console.WriteLine(MT);

            Matrix4x4 MI = M.Inverse();
            Console.WriteLine("Inverse(M):");
            Console.WriteLine(MI);

            float det = M.Determinant();
            Console.WriteLine($"Determinant(M): {det}");

            Vector3 p = new Vector3(1, 2, 3);
            Vector3 p2 = M.TransformPoint(p);
            Console.WriteLine($"TransformPoint(M, (1,2,3)): {p2}");

            Vector3 d = new Vector3(0, 1, 0);
            Vector3 d2 = M.TransformDirection(d);
            Console.WriteLine($"TransformDirection(M, (0,1,0)): {d2}");

            M.Decompose(out Vector3 scale, out Quaternion rot, out Vector3 trans);
            Console.WriteLine("Decompose(M):");
            Console.WriteLine($"  Scale: {scale}");
            Console.WriteLine($"  Rotation: {rot}");
            Console.WriteLine($"  Translation: {trans}");

            Console.WriteLine("=== XGE Matrix4x4 Interop Test Complete ===");
        }

    }
}
