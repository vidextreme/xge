// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Nodes;

namespace xg
{
    // What CopyComponent does when the target already has a component of the same type.
    public enum CopyMode
    {
        // Adds another component of that type.
        Add,
        // Pastes the values into the existing one (adds one when there's none).
        Overwrite,
        // Leaves the existing one as it is and returns it.
        SkipIfPresent,
    }

    // Keeps a field out of copies (CopyComponent, CopyValues, Prefab.Capture, Clone): runtime caches, handles, counters.
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class DontCopyAttribute : Attribute
    {
    }

    // Optional for components: called on a copy after its values were pasted, with the component it was copied from, to
    // copy state the Inspector doesn't show (lists of plain classes, caches worth keeping). Not called for prefabs
    // spawned from an asset or a capture made earlier (the source may be gone).
    public interface IComponentCopy
    {
        void OnCopied(object source);
    }

    public partial class Actor
    {
        public bool HasComponent<T>() where T : class => GetComponent<T>() is not null;

        public bool TryGetComponent<T>([NotNullWhen(true)] out T? component) where T : class => (component = GetComponent<T>()) is not null;

        public T GetOrAddComponent<T>() where T : class, new() => GetComponent<T>() ?? AddComponent<T>();

        // Every component that is a T, in order (the Transform first when T matches it); results is cleared first.
        public void GetComponents<T>(List<T> results) where T : class
        {
            results.Clear();
            if (Transform is T transform)
                results.Add(transform);
            foreach (object component in _components)
                if (component is T match)
                    results.Add(match);
        }

        // The first T on this actor (with includeSelf) or the actors under it, depth first. Only actors this module knows.
        public T? GetComponentInChildren<T>(bool includeSelf = true, bool includeInactive = false) where T : class
        {
            if (!includeInactive && !ActiveInHierarchy)
                return null;
            if (includeSelf && GetComponent<T>() is T own)
                return own;
            foreach (Actor child in Children)
                if (child.GetComponentInChildren<T>(true, includeInactive) is T found)
                    return found;
            return null;
        }

        // The first T on this actor (with includeSelf) or its ancestors. Only actors this module knows.
        public T? GetComponentInParent<T>(bool includeSelf = true, bool includeInactive = false) where T : class
        {
            for (ActorID? id = includeSelf ? ID : ActorTree.GetParent(ID); id is ActorID current && current.Value != 0; id = ActorTree.GetParent(current))
                if (ActorRegistry.TryGet(current, out Actor? actor) && (includeInactive || actor.ActiveInHierarchy) && actor.GetComponent<T>() is T found)
                    return found;
            return null;
        }

        // Transfers a component of this actor to target: the same object, detached here (OnDetached) and attached there
        // (OnAttached, target's [RequireComponent] types, self references rebound). Data components carry their data
        // elements over. The Transform can't move: target gets this pose and this actor loses its Transform. References
        // elsewhere that found it through this actor (ComponentRef) don't follow it. Returns the moved component.
        public T MoveComponent<T>(T component, Actor target) where T : class
        {
            ArgumentNullException.ThrowIfNull(component);
            ArgumentNullException.ThrowIfNull(target);
            ScriptThread.CheckChange("Actor.MoveComponent");
            ThrowIfDestroyed();
            target.ThrowIfDestroyed();
            if (ReferenceEquals(target, this))
                return component;
            if (component is Transform)
            {
                if (Transform is not Transform own)
                    throw new InvalidOperationException($"Actor {(ulong)ID} has no Transform.");
                TransformData pose = own.Local;
                Transform moved = target.AddTransform();
                moved.Local = pose;
                RemoveTransform();
                return (T)(object)moved;
            }
            if (!ReferenceEquals(ActorRegistry.GetOwner(component), this))
                throw new InvalidOperationException($"{component.GetType().Name} isn't on actor {(ulong)ID} in this module.");
            object?[] data = new object?[Prefab.DataCount(component)];
            for (int i = 0; i < data.Length; i++)
                data[i] = Prefab.GetData(component, i);
            RemoveComponent(component);
            target.AddComponent(component);
            for (int i = 0; i < data.Length && i < Prefab.DataCount(component); i++)
                if (data[i] is object element)
                    Prefab.SetData(component, i, element);
            return component;
        }

        // Copies this actor's first T to target (see CopyComponent(component, target, mode)); null when this actor has none.
        public T? CopyComponent<T>(Actor target, CopyMode mode = CopyMode.Add) where T : class =>
            GetComponent<T>() is T component ? CopyComponent(component, target, mode) : null;

        // Copies a component (on any actor) to target: a new one of the same type with the same field and data values,
        // or, by mode, the values pasted into target's existing one. The Transform copies the local pose. Returns the
        // target's component.
        public static T CopyComponent<T>(T component, Actor target, CopyMode mode = CopyMode.Add) where T : class
        {
            ArgumentNullException.ThrowIfNull(component);
            ArgumentNullException.ThrowIfNull(target);
            ScriptThread.CheckMain("Actor.CopyComponent");
            target.ThrowIfDestroyed();
            if (component is Transform transform)
            {
                Transform copy = target.AddTransform();
                if ((ulong)copy.ActorID != (ulong)transform.ActorID)
                    copy.Local = transform.Local;
                return (T)(object)copy;
            }
            string key = $"{component.GetType().FullName}, {component.GetType().Assembly.GetName().Name}";
            Type? own = ActorRegistry.FindOwnType(key, false);
            List<object> present = new();
            ActorTree.GetComponents(target.ID, present);
            object? existing = mode == CopyMode.Add ? null : present.FirstOrDefault(c => c.GetType().FullName == component.GetType().FullName);
            if (existing is not null && mode == CopyMode.SkipIfPresent)
                return (T)existing;
            if (ReferenceEquals(existing, component))
                return component;
            int nth = present.Count(c => c.GetType().FullName == component.GetType().FullName);
            object result = existing ?? Prefab.AddComponent(target, key, own, own is null ? nth : int.MaxValue)
                ?? throw new InvalidOperationException($"No module could add a {component.GetType().Name} to actor {(ulong)target.ID}.");
            CopyValues(component, result);
            return (T)result;
        }

        // Copies every component of this actor (the Transform's pose too) to target.
        public void CopyComponents(Actor target, CopyMode mode = CopyMode.Add)
        {
            ThrowIfDestroyed();
            if (Transform is Transform transform)
                CopyComponent(transform, target);
            foreach (object component in _components.ToArray())
                CopyComponent(component, target, mode);
        }

        // Pastes one component's values into another of the same type: the Inspector-visible fields (not [DontCopy]) and
        // the data elements, then IComponentCopy.OnCopied. Self references point at to's actor.
        public static void CopyValues(object from, object to)
        {
            ArgumentNullException.ThrowIfNull(from);
            ArgumentNullException.ThrowIfNull(to);
            if (from.GetType().FullName != to.GetType().FullName)
                throw new ArgumentException($"Can't copy a {from.GetType().Name} into a {to.GetType().Name}.");
            List<string> skipped = ReloadState.ApplyFields(to, Prefab.CopyFields(from));
            int count = Math.Min(Prefab.DataCount(from), Prefab.DataCount(to));
            for (int i = 0; i < count; i++)
            {
                if (Prefab.GetData(from, i) is not object source || Prefab.GetData(to, i) is not object element)
                    continue;
                JsonObject fields = Prefab.CopyFields(source);
                skipped.AddRange(ReloadState.ApplyFields(element, fields));
                Prefab.SetData(to, i, element);
            }
            foreach (string field in skipped)
                Debug.LogWarning($"[Actors] CopyValues: not copied: {field}");
            if (to is IComponentCopy copy)
                copy.OnCopied(from);
        }
    }
}
