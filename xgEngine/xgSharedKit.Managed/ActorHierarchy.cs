// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.math;

namespace xg
{
    public partial class Actor
    {
        // A new actor under parent (null = a root actor), without a Transform.
        public static Actor Create(string actorName, Actor? parent)
        {
            Actor actor = Create(actorName);
            if (parent is not null)
                actor.SetParent(parent, false);
            return actor;
        }

        // A new actor with a Transform at a world position and rotation, under parent (null = a root actor).
        public static Actor Create(string actorName, Vector3 position, Quaternion rotation, Actor? parent = null)
        {
            Actor actor = Create(actorName, parent);
            Transform transform = actor.AddTransform();
            TransformData world = transform.World;
            world.Position = position;
            world.Rotation = rotation;
            transform.World = world;
            return actor;
        }

        // Spawns a prefab asset (see Prefab.Spawn); null when it isn't built or can't be read (logged).
        public static Actor? Spawn(PrefabRef prefab, Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            Prefab.Load(prefab)?.Spawn(position, rotation, parent, configure);

        public static Actor? Spawn(PrefabRef prefab, Actor? parent = null, Action<Actor>? configure = null) =>
            Prefab.Load(prefab)?.Spawn(parent, configure);

        public static Actor Spawn(Prefab prefab, Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            prefab.Spawn(position, rotation, parent, configure);

        // Loads and spawns a prefab asset over several frames (see Prefab.SpawnAsync).
        public static Operation<Actor> SpawnAsync(PrefabRef prefab, Vector3 position, Quaternion rotation, Actor? parent = null, Action<Actor>? configure = null) =>
            Prefab.SpawnAsync(prefab, position, rotation, parent, configure);

        public static Operation<Actor> SpawnAsync(PrefabRef prefab, Actor? parent = null, Action<Actor>? configure = null) =>
            Prefab.SpawnAsync(prefab, parent, configure);

        // A snapshot of this actor (and, with children, everything under it) to spawn later (Prefab.Capture).
        public Prefab Capture(bool children = true)
        {
            ThrowIfDestroyed();
            return Prefab.Capture(ID, children);
        }

        // A copy of this actor and everything under it, next to it (same parent, same pose). References between the
        // copied actors point at the copies; IComponentCopy.OnCopied runs on each copied component.
        public Actor Clone()
        {
            ThrowIfDestroyed();
            ScriptThread.CheckMain("Actor.Clone");
            return Prefab.Clone(this, ActorTree.GetParent(ID), keepWorld: false);
        }

        // A copy under parent (null = a root actor): with keepWorld it keeps this actor's world pose, else its local one.
        public Actor Clone(Actor? parent, bool keepWorld = true)
        {
            ThrowIfDestroyed();
            ScriptThread.CheckMain("Actor.Clone");
            return Prefab.Clone(this, parent?.ID, keepWorld);
        }

        // The actor at a path of child names under this one ("Turret/Barrel"); null when there's none or this module
        // doesn't know it (FindID finds any actor).
        public Actor? Find(string path) => FindID(path) is ActorID id && ActorRegistry.TryGet(id, out Actor? actor) ? actor : null;

        public ActorID? FindID(string path)
        {
            ThrowIfDestroyed();
            ActorID current = ID;
            List<ActorID> children = new();
            foreach (string name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                children.Clear();
                ActorTree.GetChildren(current, children);
                ActorID? next = null;
                foreach (ActorID child in children)
                {
                    if (ActorTree.GetName(child) == name)
                    {
                        next = child;
                        break;
                    }
                }
                if (next is not ActorID found)
                    return null;
                current = found;
            }
            return current;
        }

        // The topmost ancestor this module knows (this actor when it has no known parent).
        public Actor Root
        {
            get
            {
                ThrowIfDestroyed();
                Actor root = this;
                for (ActorID? id = ActorTree.GetParent(ID); id is ActorID current && (ulong)current != 0; id = ActorTree.GetParent(current))
                    if (ActorRegistry.TryGet(current, out Actor? actor))
                        root = actor;
                return root;
            }
        }

        // The direct children this module knows, in order.
        public IEnumerable<Actor> Children
        {
            get
            {
                List<Actor> children = new();
                GetChildren(children);
                return children;
            }
        }

        public int ChildCount => IsValid ? ActorTree.ChildCount(ID) : 0;

        // The direct children this module knows; results is cleared first.
        public void GetChildren(List<Actor> results)
        {
            ThrowIfDestroyed();
            results.Clear();
            List<ActorID> ids = new();
            ActorTree.GetChildren(ID, ids);
            foreach (ActorID id in ids)
                if (ActorRegistry.TryGet(id, out Actor? child))
                    results.Add(child);
        }

        // True when this actor is somewhere under ancestor.
        public bool IsChildOf(Actor ancestor)
        {
            for (ActorID? id = ActorTree.GetParent(ID); id is ActorID current && (ulong)current != 0; id = ActorTree.GetParent(current))
                if ((ulong)current == (ulong)ancestor.ID)
                    return true;
            return false;
        }

        // Sets the parent (null = a root actor); keepWorld keeps the world pose, else the local one.
        public bool SetParent(Actor? parent, bool keepWorld)
        {
            ThrowIfDestroyed();
            return ActorTree.SetParent(ID, parent?.ID, keepWorld);
        }

        // Destroys every actor under this one (any module's).
        public void DestroyChildren()
        {
            ThrowIfDestroyed();
            ScriptThread.CheckMain("Actor.DestroyChildren");
            List<ActorID> ids = new();
            ActorTree.GetChildren(ID, ids);
            foreach (ActorID id in ids)
            {
                if (ActorRegistry.TryGet(id, out Actor? child))
                    child.Destroy();
                else
                    ActorUtils.XG_DestroyActor(ScriptRuntime._enginePtr, id, ScriptRuntime.ModuleID);
            }
        }

        // Destroys the actor after the given game time (0 = once this frame's updates are done). The countdown runs with
        // the component updates, so it waits while they're paused.
        public void Destroy(float seconds)
        {
            ThrowIfDestroyed();
            ActorRegistry.DestroyLater(this, seconds);
        }
    }
}
