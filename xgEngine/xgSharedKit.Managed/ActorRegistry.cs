// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace xg
{
    public static unsafe partial class ActorRegistry
    {
        private static readonly Dictionary<ActorID, Actor> _actors = new();
        private static readonly ConditionalWeakTable<object, Actor> _owners = new();
        private static readonly List<(Actor Actor, float Seconds)> _pendingDestroys = new();
        private static FrameTimings.Step _controlsStep;
        private static FrameTimings.Step _contactsStep;
        private static FrameTimings.Step _spawnsStep;
        private static FrameTimings.Step _uiBeginStep;
        private static FrameTimings.Step _uiEndStep;
        private static FrameTimings.Step _choreoLateStep;
        private static bool _attached;
        private static uint _moduleId;

        public static int Count => _actors.Count;
        public static IReadOnlyCollection<Actor> Actors => _actors.Values;

        public static long FrameCount { get; private set; }

        public static bool TryGet(ActorID id, [NotNullWhen(true)] out Actor? actor)
        {
            return _actors.TryGetValue(id, out actor);
        }

        public static Actor? GetOwner(object component)
        {
            return _owners.TryGetValue(component, out Actor? owner) ? owner : null;
        }

        // Removes a component from its owner actor in this module (load context). False when this module doesn't own it.
        public static bool RemoveComponent(object component)
        {
            if (component is Transform transform)
                return TryGet(transform.ActorID, out Actor? actor) ? actor.RemoveTransform() : Transform.Remove(transform.ActorID);
            return GetOwner(component) is Actor owner && owner.RemoveComponent(component);
        }

        internal static void Register(Actor actor)
        {
            DispatchGraph.Sync();
            _actors[actor.ID] = actor;
        }

        internal static void Unregister(Actor actor)
        {
            DispatchGraph.Sync();
            _actors.Remove(actor.ID);
        }

        internal static void SetOwner(object component, Actor owner)
        {
            _owners.AddOrUpdate(component, owner);
            if (component is IDrawGizmos drawer)
                Gizmos.Add(drawer, owner);
        }

        internal static void ClearOwner(object component)
        {
            _owners.Remove(component);
            if (component is IDrawGizmos drawer)
                Gizmos.Remove(drawer);
        }

        // Before this module's first function of the frame.
        internal static void BeginFrame()
        {
            FrameTimings.Begin();
            long time = FrameTimings.Start();
            ControlSystem.Tick();
            _controlsStep.Add(FrameTimeKind.System, "Controls", time);
            time = FrameTimings.Start();
            Physics.DispatchContacts();
            _contactsStep.Add(FrameTimeKind.System, "Physics Contacts", time);
            time = FrameTimings.Start();
            Prefab.PumpSpawns();
            Navigation.PumpPaths();
            _spawnsStep.Add(FrameTimeKind.System, "Spawns and Paths", time);
            time = FrameTimings.Start();
            ui.UIRuntime.Begin();
            _uiBeginStep.Add(FrameTimeKind.System, "Game UI Begin", time);
        }

        // After its last function of the Update flow.
        internal static void EndFrame(float deltaTime)
        {
            long time = FrameTimings.Start();
            ChoreoSystem.LateUpdate(deltaTime, unscaled: Time.UnscaledDeltaTime);
            _choreoLateStep.Add(FrameTimeKind.System, "Choreo Late", time);
            time = FrameTimings.Start();
            ui.UIRuntime.End();
            _uiEndStep.Add(FrameTimeKind.System, "Game UI End", time);
            DestroyPending(deltaTime);
            FrameCount++;
        }

        internal static void DestroyLater(Actor actor, float seconds)
        {
            for (int i = 0; i < _pendingDestroys.Count; i++)
            {
                if (ReferenceEquals(_pendingDestroys[i].Actor, actor))
                {
                    _pendingDestroys[i] = (actor, Math.Min(_pendingDestroys[i].Seconds, seconds));
                    return;
                }
            }
            _pendingDestroys.Add((actor, seconds));
        }

        private static void DestroyPending(float deltaTime, HashSet<ActorID>? only = null)
        {
            if (_pendingDestroys.Count == 0)
                return;
            List<Actor> due = new();
            for (int i = _pendingDestroys.Count - 1; i >= 0; i--)
            {
                (Actor actor, float seconds) = _pendingDestroys[i];
                if (only is not null && !only.Contains(actor.ID))
                    continue;
                if (!actor.IsValid || seconds <= 0.0f)
                {
                    _pendingDestroys.RemoveAt(i);
                    if (actor.IsValid)
                        due.Add(actor);
                }
                else
                    _pendingDestroys[i] = (actor, seconds - deltaTime);
            }
            foreach (Actor actor in due)
            {
                try
                {
                    actor.Destroy();
                }
                catch (Exception e)
                {
                    Debug.LogException(e);
                }
            }
        }

        private static readonly List<GCHandle> _componentHandles = new();

        private static void FreeComponentHandles()
        {
            foreach (GCHandle handle in _componentHandles)
                handle.Free();
            _componentHandles.Clear();
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int NativeComponentSource(ulong id, nint* output, int capacity)
        {
            try
            {
                FreeComponentHandles();
                if (!_actors.TryGetValue(new ActorID(id), out Actor? actor))
                    return 0;
                IReadOnlyList<object> components = actor.Components;
                int count = Math.Min(components.Count, output == null ? 0 : capacity);
                for (int i = 0; i < count; i++)
                {
                    GCHandle handle = GCHandle.Alloc(components[i]);
                    _componentHandles.Add(handle);
                    output[i] = GCHandle.ToIntPtr(handle);
                }
                return components.Count;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return 0;
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void NativeActorDestroyed(nint user, ulong id)
        {
            try
            {
                if (!_actors.TryGetValue(new ActorID(id), out Actor? actor))
                    return;
                DispatchGraph.Sync();
                actor.Release();
                _actors.Remove(actor.ID);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static void NativeActorActive(nint user, ulong id, byte active)
        {
            try
            {
                if (_actors.TryGetValue(new ActorID(id), out Actor? actor))
                    actor.OnActiveChanged(active != 0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
        private static int NativeComponentFactory(ulong id, byte* typeKey, int adopt)
        {
            try
            {
                string? key = Marshal.PtrToStringUTF8((nint)typeKey);
                Type? type = key is null ? null : FindOwnType(key, adopt != 0);
                if (type is null)
                    return 0;
                ActorID actorId = new(id);
                if (!_actors.TryGetValue(actorId, out Actor? actor))
                {
                    if (adopt == 0)
                        return 0;
                    actor = Actor.Adopt(actorId);
                }
                actor.AddComponent(type);
                return 1;
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                return -1;
            }
        }

        private static readonly Dictionary<(string Key, bool Own), Type?> _ownTypes = new();
        private static bool _watchingAssemblies;

        private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args) => _ownTypes.Clear();

        // The type named by key ("Full.Name, AssemblyName") in this module's load context (cached until an assembly loads). With
        // ownAssemblyOnly, types of the shared kit (loaded by every module) don't count, so only the module that defines
        // the type adopts actors.
        internal static Type? FindOwnType(string key, bool ownAssemblyOnly)
        {
            if (_ownTypes.TryGetValue((key, ownAssemblyOnly), out Type? known))
                return known;
            if (!_watchingAssemblies)
            {
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
                _watchingAssemblies = true;
            }
            Type? type = FindOwnTypeUncached(key, ownAssemblyOnly);
            if (type is not null && !ownAssemblyOnly && ScriptsHostTypes && IsScriptHosted(type))
                type = null;
            _ownTypes[(key, ownAssemblyOnly)] = type;
            return type;
        }

        // Set by the editor while a project's scripts are loaded: [ScriptHosted] components then belong to the scripts'
        // module, so this one doesn't create them.
        public static bool ScriptsHostTypes
        {
            get => _scriptsHostTypes;
            set
            {
                if (_scriptsHostTypes == value)
                    return;
                _scriptsHostTypes = value;
                _ownTypes.Clear();
            }
        }
        private static bool _scriptsHostTypes;

        // Takes the [ScriptHosted] components off this module's actors, for the editor to add them again in the scripts' module.
        public static List<(ActorID Actor, object Component)> TakeScriptHosted()
        {
            List<(ActorID, object)> taken = new();
            foreach (Actor actor in _actors.Values.ToArray())
                foreach (object component in actor.Components.ToArray())
                    if (IsScriptHosted(component.GetType()) && actor.RemoveComponent(component))
                        taken.Add((actor.ID, component));
            return taken;
        }

        internal static bool IsScriptHosted(Type type) => type.IsDefined(typeof(ScriptHostedAttribute), false);

        private static Type? FindOwnTypeUncached(string key, bool ownAssemblyOnly)
        {
            int comma = key.LastIndexOf(',');
            if (comma <= 0)
                return null;
            string fullName = key[..comma].Trim();
            string assemblyName = key[(comma + 1)..].Trim();
            Assembly shared = typeof(ActorRegistry).Assembly;
            if (ownAssemblyOnly && assemblyName == shared.GetName().Name)
                return GameScriptHost.ScriptAssembly is not null && shared.GetType(fullName, false) is { } hosted && IsScriptHosted(hosted) ? hosted : null;
            AssemblyLoadContext context = AssemblyLoadContext.GetLoadContext(shared) ?? AssemblyLoadContext.Default;
            foreach (Assembly assembly in context.Assemblies)
                if (assembly.GetName().Name == assemblyName)
                    return assembly.GetType(fullName, false) ?? ComponentTypeKeys.Renamed(assembly, fullName);
            return null;
        }

        // Which modules can exchange component handles: those in the same .NET runtime. CoreCLR modules all share one; a
        // NativeAOT module has its own, so it only ever sees its own components.
        internal static int RuntimeKind(uint moduleId) => RuntimeFeature.IsDynamicCodeSupported ? 1 : 0x10000 + (int)moduleId;

        internal static void Attach(nint enginePtr, uint moduleId)
        {
            if (_attached || enginePtr == 0)
                return;
            ScriptThread.SetMain();
            DispatchGraph.Add(new StaticStep("Choreo", null, DispatchStepKind.System, DispatchStep.ChoreoPhase,
                static dt => ChoreoSystem.Update(dt, unscaled: Time.UnscaledDeltaTime),
                static (dt, owners) => ChoreoSystem.Update(dt, false, owners)));
            DispatchGraph.Attach(enginePtr, moduleId);
            XG_ActorRegisterComponentSource(enginePtr, moduleId, RuntimeKind(moduleId), &NativeComponentSource);
            XG_ActorRegisterComponentFactory(enginePtr, moduleId, RuntimeKind(moduleId), &NativeComponentFactory);
            XG_ActorRegisterDestroyListener(enginePtr, moduleId, &NativeActorDestroyed, 0);
            XG_ActorRegisterActiveListener(enginePtr, moduleId, &NativeActorActive, 0);
            _moduleId = moduleId;
            _attached = true;
        }

        internal static void Detach(nint enginePtr)
        {
            if (_attached)
            {
                XG_ActorUnregisterComponentSource(enginePtr, _moduleId);
                XG_ActorUnregisterComponentFactory(enginePtr, _moduleId);
                XG_ActorUnregisterDestroyListener(enginePtr, _moduleId, &NativeActorDestroyed, 0);
                XG_ActorUnregisterActiveListener(enginePtr, _moduleId, &NativeActorActive, 0);
                _attached = false;
            }
            ChoreoSystem.Clear();
            ui.UIRuntime.Clear();
            FreeComponentHandles();
            if (_watchingAssemblies)
            {
                AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
                _watchingAssemblies = false;
            }
            _ownTypes.Clear();
            foreach (Actor actor in _actors.Values.ToArray())
                actor.Release();
            DispatchGraph.Detach(enginePtr, _moduleId);
            UpdateFunctions.Clear();
            _actors.Clear();
        }

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorRegisterComponentSource")]
        private static partial void XG_ActorRegisterComponentSource(nint engine, uint moduleId, int runtimeKind, delegate* unmanaged[Cdecl]<ulong, nint*, int, int> source);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorUnregisterComponentSource")]
        private static partial void XG_ActorUnregisterComponentSource(nint engine, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorRegisterComponentFactory")]
        private static partial void XG_ActorRegisterComponentFactory(nint engine, uint moduleId, int runtimeKind, delegate* unmanaged[Cdecl]<ulong, byte*, int, int> factory);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorUnregisterComponentFactory")]
        private static partial void XG_ActorUnregisterComponentFactory(nint engine, uint moduleId);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorRegisterDestroyListener")]
        private static partial void XG_ActorRegisterDestroyListener(nint engine, uint moduleId, delegate* unmanaged[Cdecl]<nint, ulong, void> listener, nint user);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorRegisterActiveListener")]
        private static partial void XG_ActorRegisterActiveListener(nint engine, uint moduleId, delegate* unmanaged[Cdecl]<nint, ulong, byte, void> listener, nint user);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorUnregisterActiveListener")]
        private static partial void XG_ActorUnregisterActiveListener(nint engine, uint moduleId, delegate* unmanaged[Cdecl]<nint, ulong, byte, void> listener, nint user);

        [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorUnregisterDestroyListener")]
        private static partial void XG_ActorUnregisterDestroyListener(nint engine, uint moduleId, delegate* unmanaged[Cdecl]<nint, ulong, void> listener, nint user);
    }
}
