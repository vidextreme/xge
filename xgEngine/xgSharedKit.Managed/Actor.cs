// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    public partial class Actor : IContextObject
    {
        public ActorID ID;

        private readonly List<object> _components = new();

        public bool IsValid { get; private set; } = true;

        private bool _adopted;

        private bool _inactive;

        private Transform? _transform;

        // True for a proxy of an actor another module created (see Adopt).
        public bool IsAdopted => _adopted;

        internal Actor()
        {
        }

        public static Actor Create()
        {
            Actor actor = new() { ID = ActorUtils.XG_CreateActor(ScriptRuntime.EnginePtr, ScriptRuntime.ModuleID) };
            ActorRegistry.Register(actor);
            ActorRegistry.NotifyCreated(actor);
            return actor;
        }

        public static Actor Create(string actorName)
        {
            Actor actor = new() { ID = ActorUtils.XG_CreateActorWithName(ScriptRuntime.EnginePtr, actorName, ScriptRuntime.ModuleID) };
            ActorRegistry.Register(actor);
            ActorRegistry.NotifyCreated(actor);
            return actor;
        }

        // Spawning in one native call: name, parent (local pose kept), own active flag and an optional transform.
        internal static unsafe Actor Create(string actorName, ActorID? parent, TransformData? local, bool active)
        {
            TransformData pose = local ?? default;
            ulong id = ActorUtils.XG_ActorCreateEx(ScriptRuntime.EnginePtr, actorName, parent?.Value ?? 0, local is null ? null : &pose, active ? (byte)1 : (byte)0, ScriptRuntime.ModuleID);
            if (id == 0)
                throw new InvalidOperationException($"Cannot create actor {actorName}.");
            Actor actor = new() { ID = new ActorID(id) };
            if (!active)
                actor._inactive = true;
            else if (parent is ActorID p && p.Value != 0)
                actor.SyncActive();
            if (local is not null)
                actor._transform = new Transform(actor.ID);
            ActorRegistry.Register(actor);
            ActorRegistry.NotifyCreated(actor);
            return actor;
        }

        public IReadOnlyList<object> Components => _components;

        public T AddComponent<T>() where T : class, new() => (T)AddComponent(new T());

        // Adds a new component of type (a class with a public parameterless constructor, or Transform).
        public object AddComponent(Type type)
        {
            ArgumentNullException.ThrowIfNull(type);
            if (type == typeof(Transform))
                return AddTransform();
            return AddComponent(Activator.CreateInstance(type) ?? throw new ArgumentException($"Cannot create {type}.", nameof(type)));
        }

        // Attaches an existing object (runtime attachment). An object has one owner at a time: remove it from its current
        // actor first. IComponent objects get OnAttached.
        public object AddComponent(object component)
        {
            ArgumentNullException.ThrowIfNull(component);
            ScriptThread.CheckChange("Actor.AddComponent");
            ThrowIfDestroyed();
            if (component is Transform)
                return AddTransform();
            Actor? owner = ActorRegistry.GetOwner(component);
            if (owner is not null)
                throw new InvalidOperationException(ReferenceEquals(owner, this)
                    ? $"{component.GetType().Name} is already attached to actor {(ulong)ID}."
                    : $"{component.GetType().Name} is attached to actor {(ulong)owner.ID}; remove it there first.");
            AddRequired(component.GetType());
            _components.Add(component);
            ActorRegistry.SetOwner(component, this);
            ActorRef.BindSelf(component, ID);
            if (component is IComponent attachable)
                attachable.OnAttached(this);
            if (!_inactive)
                AttachUpdates(component);
            return component;
        }

        // The actor's own active flag. Turning it off deactivates its whole subtree.
        public bool ActiveSelf
        {
            get { ThrowIfDestroyed(); return ActorTree.IsActiveSelf(ID); }
        }

        // True when this actor and every ancestor are active.
        public bool ActiveInHierarchy => IsValid && !_inactive;

        public void SetActive(bool active)
        {
            ThrowIfDestroyed();
            if (!ActorTree.SetActive(ID, active))
                throw new InvalidOperationException($"Cannot change the active state of actor {(ulong)ID}.");
        }

        // The actor's own traits; children don't inherit them. The project names bits 8 to 31 (Project Settings > Traits).
        public NodeTraits Traits
        {
            get { ThrowIfDestroyed(); return ActorTree.GetTraits(ID); }
        }

        // True when the actor has any of the traits.
        public bool HasTrait(NodeTraits traits) => (Traits & traits) != 0;

        // True when the actor has every trait of with and none of without.
        public bool MatchesTraits(NodeTraits with, NodeTraits without = NodeTraits.None) => (Traits & (with | without)) == with;

        // Turns traits on or off. The ones the engine keeps (Active's, HasTransform) and Prefab can't be set.
        public void SetTrait(NodeTraits traits, bool on)
        {
            ThrowIfDestroyed();
            if ((traits & ~ActorTree.Settable) != 0)
                throw new ArgumentException((traits & NodeTraits.Prefab) != 0 ? "The editor keeps the Prefab trait." : "The engine keeps this trait: use SetActive, AddTransform or RemoveComponent.", nameof(traits));
            if (!ActorTree.SetTraits(ID, traits, on ? traits : NodeTraits.None))
                throw new InvalidOperationException($"Cannot change the traits of actor {(ulong)ID}.");
        }

        // The one layer the actor is on, 0 to 31; its colliders collide by it. The project names them (Project Settings >
        // Layers).
        public uint Layer
        {
            get { ThrowIfDestroyed(); return ActorTree.GetLayer(ID); }
            set
            {
                ThrowIfDestroyed();
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, ActorTree.LayerCount);
                if (!ActorTree.SetLayer(ID, value))
                    throw new InvalidOperationException($"Cannot change the layer of actor {(ulong)ID}.");
            }
        }

        internal void SyncActive() => _inactive = !ActorTree.IsActiveInHierarchy(ID);

        internal void OnActiveChanged(bool active)
        {
            if (!IsValid || _inactive == !active)
                return;
            _inactive = !active;
            object[] components = _components.ToArray();
            if (active)
            {
                foreach (object component in components)
                    AttachUpdates(component);
                foreach (object component in components)
                    if (component is IComponent attachable)
                        attachable.OnActivated();
                return;
            }
            foreach (object component in components)
                if (component is IComponent attachable)
                    attachable.OnDeactivated();
            foreach (object component in components)
                DetachUpdates(component);
        }

        private static void AttachUpdates(object component)
        {
            if (component is IComponentUpdate updatable)
                updatable.Attach();
            if (component is IComponentFixedUpdate fixedUpdatable)
                fixedUpdatable.AttachFixed();
            UpdateFunctions.Attach(component);
        }

        private static void DetachUpdates(object component)
        {
            if (component is IComponentUpdate updatable)
                updatable.Detach();
            if (component is IComponentFixedUpdate fixedUpdatable)
                fixedUpdatable.DetachFixed();
            UpdateFunctions.Detach(component);
        }

        // The actor's native transform, or null when it has none.
        public Transform? Transform
        {
            get
            {
                if (!IsValid)
                    return null;
                if (_transform is not null && _transform.IsValid)
                    return _transform;
                _transform = Transform.Exists(ID) ? new Transform(ID) : null;
                return _transform;
            }
        }

        // Adds an identity transform, or returns the existing one.
        public Transform AddTransform()
        {
            ScriptThread.CheckMain("Actor.AddTransform");
            ThrowIfDestroyed();
            if (!Transform.Exists(ID) && !Transform.Add(ID))
                throw new InvalidOperationException($"Cannot add a Transform to actor {(ulong)ID}.");
            return _transform ??= new Transform(ID);
        }

        public bool RemoveTransform()
        {
            ScriptThread.CheckMain("Actor.RemoveTransform");
            ThrowIfDestroyed();
            _transform = null;
            return Transform.Remove(ID);
        }

        private void AddRequired(Type type)
        {
            foreach (object attribute in type.GetCustomAttributes(typeof(RequireComponentAttribute), true))
            {
                Type required = ((RequireComponentAttribute)attribute).Type;
                if (required == typeof(Transform))
                    AddTransform();
                else if (!HasComponent(required))
                    TakeOver(OtherModuleComponent(required), AddComponent(required));
            }
        }

        // A component of the type that another CoreCLR module holds on this actor (types compared by full name, since
        // that module's copy of the type comes from its own load context), or null.
        private object? OtherModuleComponent(Type type)
        {
            List<object> components = new();
            ActorTree.GetComponents(ID, components);
            string? name = type.FullName;
            foreach (object component in components)
                if (!_components.Contains(component) && component.GetType().FullName == name)
                    return component;
            return null;
        }

        // A [RequireComponent] type that another module added first (a scene loaded in the editor, an edit made there)
        // moves to the module of the component that requires it, so its GetComponent finds it and the actor keeps one:
        // the values are copied (data components share their pool element anyway), then the other module removes its own.
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Other modules' components exist only with dynamic code (CoreCLR).")]
        [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Other modules' components exist only with dynamic code (CoreCLR).")]
        private static void TakeOver(object? other, object own)
        {
            if (other is null)
                return;
            CopyValues(other, own);
            if (other.GetType().Assembly.GetType("xg.ActorRegistry")?.GetMethod(nameof(ActorRegistry.RemoveComponent), [typeof(object)]) is { } remove)
                remove.Invoke(null, [other]);
        }

        internal bool Holds(object? component) => component is not null && _components.Contains(component);

        // The first component of type, also one that only another module holds: a component of the shared kit then moves to
        // this module (TakeOver). An actor type gives the actor itself.
        internal object? ComponentAnywhere(Type type)
        {
            if (!IsValid)
                return null;
            if (type == typeof(Actor))
                return this;
            if (type == typeof(Transform))
                return Transform;
            foreach (object component in _components)
                if (type.IsInstanceOfType(component))
                    return component;
            if (type.Assembly != typeof(Actor).Assembly || type.IsAbstract || OtherModuleComponent(type) is not { } other)
                return null;
            object own = AddComponent(type);
            TakeOver(other, own);
            return own;
        }

        // The actor by id, as this module's proxy when another module made it; null when it doesn't exist.
        internal static Actor? Known(ActorID id)
        {
            if (id.Value == 0)
                return null;
            if (ActorRegistry.TryGet(id, out Actor? actor))
                return actor;
            return ScriptRuntime.EnginePtr != 0 && ActorTree.GetName(id).Length > 0 ? Adopt(id) : null;
        }

        public bool HasComponent(Type type)
        {
            foreach (object component in _components)
                if (type.IsInstanceOfType(component))
                    return true;
            return false;
        }

        // A proxy for an actor another module created, so this module can hold components on it. Destroying the proxy
        // only drops this module's view of the actor.
        internal static Actor Adopt(ActorID id)
        {
            Actor actor = new() { ID = id, _adopted = true };
            actor.SyncActive();
            ActorRegistry.Register(actor);
            return actor;
        }

        // An actor this module owned before a script reload (adopted: it was a proxy of another module's actor then).
        internal static Actor Reattach(ActorID id, bool adopted)
        {
            Actor actor = new() { ID = id, _adopted = adopted };
            actor.SyncActive();
            ActorRegistry.Register(actor);
            return actor;
        }

        public T? GetComponent<T>() where T : class
        {
            if (typeof(T) == typeof(Transform))
                return Transform as T;
            foreach (object component in _components)
                if (component is T match)
                    return match;
            return null;
        }

        // Removes a component this actor holds (OnDetached runs). The Transform goes through RemoveTransform.
        public bool RemoveComponent(object component)
        {
            if (component is Transform)
                return RemoveTransform();
            ScriptThread.CheckChange("Actor.RemoveComponent");
            int index = _components.IndexOf(component);
            if (index < 0)
                return false;
            DetachComponent(component);
            _components.RemoveAt(index);
            return true;
        }

        public bool RemoveComponent<T>() where T : class
        {
            ScriptThread.CheckChange("Actor.RemoveComponent");
            if (typeof(T) == typeof(Transform))
                return RemoveTransform();
            for (int i = 0; i < _components.Count; i++)
            {
                if (_components[i] is T)
                {
                    DetachComponent(_components[i]);
                    _components.RemoveAt(i);
                    return true;
                }
            }
            return false;
        }

        public void Destroy()
        {
            if (!IsValid)
                return;
            ScriptThread.CheckChange("Actor.Destroy");
            Release();
            ActorRegistry.Unregister(this);
            if (!_adopted)
                ActorUtils.XG_DestroyActor(ScriptRuntime.EnginePtr, ID, ScriptRuntime.ModuleID);
        }

        public string Name
        {
            get { ThrowIfDestroyed(); return ActorUtils.GetActorName(ID); }
            set { ThrowIfDestroyed(); ActorUtils.SetActorName(ID, value); }
        }

        // Parent in the actor hierarchy. The getter is null when there is no parent or the parent belongs to another
        // module (use ActorTree.GetParent for ids across modules). Setting null makes the actor a root.
        public Actor? Parent
        {
            get
            {
                ThrowIfDestroyed();
                ActorID? parent = ActorTree.GetParent(ID);
                return parent is ActorID id && ActorRegistry.TryGet(id, out Actor? actor) ? actor : null;
            }
            set
            {
                ThrowIfDestroyed();
                if (!SetParent(value?.ID))
                    throw new InvalidOperationException($"Actor {(ulong)ID} cannot be parented to {(value is null ? "null" : ((ulong)value.ID).ToString())}.");
            }
        }

        public bool SetParent(ActorID? parent)
        {
            ThrowIfDestroyed();
            return ActorTree.SetParent(ID, parent);
        }

        internal void Release()
        {
            foreach (object component in _components)
                DetachComponent(component);
            _components.Clear();
            _transform = null;
            IsValid = false;
        }

        private void DetachComponent(object component)
        {
            if (!_inactive)
                DetachUpdates(component);
            if (component is IComponent attachable)
                attachable.OnDetached();
            ActorRegistry.ClearOwner(component);
        }

        private void ThrowIfDestroyed()
        {
            if (!IsValid)
                throw new ObjectDisposedException(nameof(Actor), $"Actor {(ulong)ID} has been destroyed");
        }

        internal partial class ActorUtils
        {
            [LibraryImport("xgGameKernel", EntryPoint = "XG_CreateActor")]
            internal static partial ulong XG_CreateActor(nint engine, uint moduleId);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_CreateActorWithName", StringMarshalling = StringMarshalling.Utf8)]
            internal static partial ulong XG_CreateActorWithName(nint engine, string actorName, uint moduleId);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_ActorCreateEx", StringMarshalling = StringMarshalling.Utf8)]
            internal static unsafe partial ulong XG_ActorCreateEx(nint engine, string actorName, ulong parent, TransformData* local, byte active, uint moduleId);

            internal static string GetActorName(ActorID id)
            {
                if (ScriptRuntime.EnginePtr == 0)
                    return string.Empty;
                nint ptr = XG_GetActorName(ScriptRuntime.EnginePtr, id, ScriptRuntime.ModuleID);
                return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
            }

            internal static void SetActorName(ActorID id, string newName)
            {
                XG_SetActorName(ScriptRuntime.EnginePtr, id, newName, ScriptRuntime.ModuleID);
            }

            [LibraryImport("xgGameKernel", EntryPoint = "XG_GetActorName")]
            internal static partial nint XG_GetActorName(nint engine, ulong actorID, uint moduleId);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_SetActorName", StringMarshalling = StringMarshalling.Utf8)]
            internal static partial nint XG_SetActorName(nint engine, ulong actorID, string newName, uint moduleId);

            [LibraryImport("xgGameKernel", EntryPoint = "XG_DestroyActor")]
            internal static partial void XG_DestroyActor(nint engine, ulong actorID, uint moduleId);
        }
    }
}
