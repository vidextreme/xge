// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;

namespace xg
{
    // Optional for anything attached to an actor: Actor.AddComponent calls OnAttached, removal calls OnDetached.
    // Any object can be attached; implementing this only adds the callbacks.
    public interface IComponent
    {
        void OnAttached(Actor actor) { }
        void OnDetached() { }
        // The actor turned active or inactive in the hierarchy (its own flag or an ancestor's). Not called on attach.
        void OnActivated() { }
        void OnDeactivated() { }
    }

    // Optional convenience base for components: keeps the owning actor and reaches its transform and siblings.
    [ScriptBase("Base for scripts attached to an actor. Gives Actor, Transform and GetComponent<T>(); override OnAttached and OnDetached for setup and cleanup.",
        Order = 0)]
    public abstract class Component : IComponent
    {
        public Actor Actor { get; private set; } = null!;
        public ActorID ActorID => Actor.ID;
        public Transform? Transform => Actor?.Transform;
        public bool IsAttached => Actor is { IsValid: true };

        public T? GetComponent<T>() where T : class => Actor?.GetComponent<T>();

        void IComponent.OnAttached(Actor actor)
        {
            Actor = actor;
            AttachInternal(actor);
            OnAttached();
        }

        void IComponent.OnDetached()
        {
            OnDetached();
            if (Actor is not null)
                DetachInternal(Actor);
            Actor = null!;
        }

        void IComponent.OnActivated() => OnActivated();

        void IComponent.OnDeactivated() => OnDeactivated();

        internal virtual void AttachInternal(Actor actor) { }
        internal virtual void DetachInternal(Actor actor) { }

        [ScriptBase("Called when the component is added to its actor, in the editor and in play mode.", Kind = ScriptBaseKind.Lifecycle, Order = 0)]
        protected virtual void OnAttached() { }

        [ScriptBase("Called when the component is removed from its actor or the actor is destroyed.", Kind = ScriptBaseKind.Lifecycle, Order = 1)]
        protected virtual void OnDetached() { }

        [ScriptBase("Called when the actor becomes active in the hierarchy again (SetActive on it or an ancestor). Updates resume after it.", Kind = ScriptBaseKind.Lifecycle, Order = 2)]
        protected virtual void OnActivated() { }

        [ScriptBase("Called when the actor becomes inactive in the hierarchy. Its updates stop and its data components leave the active pools.", Kind = ScriptBaseKind.Lifecycle, Order = 3)]
        protected virtual void OnDeactivated() { }
    }

    // Actor.AddComponent adds these component types first (Transform is added through the TransformSystem).
    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = true)]
    public sealed class RequireComponentAttribute : Attribute
    {
        public Type Type { get; }
        public RequireComponentAttribute(Type type) => Type = type;
    }

    // Earlier names, so data saved before a rename still loads: a component type's earlier full names
    // ("xg.ObjectDriverComponent"; ComponentTypeKeys.Current maps old type keys), a field's earlier name ("Object") or an
    // enum or struct's earlier full name (ReloadState.ApplyFields accepts values saved under them), a [Step] or [Condition]
    // method's earlier name or full key, or a parameter's earlier name.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Enum | AttributeTargets.Field | AttributeTargets.Method | AttributeTargets.Parameter, AllowMultiple = true, Inherited = false)]
    public sealed class FormerlyNamedAttribute : Attribute
    {
        public string FullName { get; }
        public FormerlyNamedAttribute(string fullName) => FullName = fullName;
    }

    // A field its struct got after projects were saved with it. A saved value that has every field without this attribute, but not
    // this one, is from before: the field then reads as zero instead of keeping the default for new ones (KeepsDefault: it keeps it).
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class AddedLaterAttribute : Attribute
    {
        public bool KeepsDefault { get; init; }
    }

    // Component type keys ("Full.Name, Assembly") across renames.
    public static class ComponentTypeKeys
    {
        // The key itself when its type exists, else the key of a type in that assembly marked [FormerlyNamed] with its
        // full name; the key unchanged when neither is found.
        public static string Current(string key)
        {
            int comma = key.LastIndexOf(',');
            if (comma <= 0)
                return key;
            string fullName = key[..comma].Trim();
            string assemblyName = key[(comma + 1)..].Trim();
            foreach (Assembly assembly in System.Runtime.Loader.AssemblyLoadContext.All.SelectMany(c => c.Assemblies))
            {
                if (assembly.GetName().Name != assemblyName)
                    continue;
                if (assembly.GetType(fullName, false) is not null)
                    return key;
                if (Renamed(assembly, fullName) is Type renamed)
                    return $"{renamed.FullName}, {assemblyName}";
            }
            return key;
        }

        // The type of this assembly that was called fullName before, or null.
        public static Type? Renamed(Assembly assembly, string fullName)
        {
            try
            {
                return assembly.GetTypes().FirstOrDefault(t => t.GetCustomAttributes<FormerlyNamedAttribute>(false).Any(a => a.FullName == fullName));
            }
            catch (ReflectionTypeLoadException)
            {
                return null;
            }
        }
    }

    public interface IComponentUpdate : IComponent
    {
        void Setup();
        void Update(float deltaTime);

        void Attach();
        void Detach();
    }

    // A blittable struct stored natively in its own pool (see ComponentDataSet, ComponentData).
    [ScriptBase("An unmanaged, blittable data struct stored in a native pool. Used as a ComponentDataSet slot and as the write or read type of IComponentDataUpdate.",
        Label = "Struct", Order = 20)]
    public interface IComponentData { }

    [ScriptBase("Calls static OnUpdate(component, deltaTime) on every instance each frame, in play mode only. Also lists the class in Add Component.",
        Kind = ScriptBaseKind.Interface, Label = "IComponentUpdate<T>", Requires = typeof(Component), Order = 0)]
    public unsafe interface IComponentUpdate<T> : IComponentUpdate
        where T : IComponentUpdate<T>
    {
        protected static delegate* managed<T, float, void> UpdateFunc { get; set; }
        static abstract void OnUpdate(T component, float deltaTime);
        void IComponentUpdate.Setup()
        {
            UpdateFunc = &T.OnUpdate;
        }

        void IComponentUpdate.Update(float deltaTime)
        {
            UpdateFunc((T)this, deltaTime);
        }

        void IComponentUpdate.Attach()
        {
            ComponentUpdateGroup<T>.Instance.Add((T)this);
        }

        void IComponentUpdate.Detach()
        {
            ComponentUpdateGroup<T>.Instance.Remove((T)this);
        }
    }

    public interface IComponentFixedUpdate : IComponent
    {
        void AttachFixed();
        void DetachFixed();
    }

    // Like IComponentUpdate<T>, at the fixed update rate (EngineConfig.FixedUpdateHz): 0, 1 or several times a frame,
    // always with the same fixedDeltaTime, right before each physics step. Push rigid bodies (forces, velocities) here.
    public interface IComponentFixedUpdate<T> : IComponentFixedUpdate
        where T : IComponentFixedUpdate<T>
    {
        static abstract void OnFixedUpdate(T component, float fixedDeltaTime);

        void IComponentFixedUpdate.AttachFixed()
        {
            ComponentFixedUpdateGroup<T>.Instance.Add((T)this);
        }

        void IComponentFixedUpdate.DetachFixed()
        {
            ComponentFixedUpdateGroup<T>.Instance.Remove((T)this);
        }
    }
}
