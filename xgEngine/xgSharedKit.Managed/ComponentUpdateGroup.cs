// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    internal interface IComponentUpdateGroup
    {
        int Count { get; }
        void Update(float deltaTime);
        // Only the components of these actors.
        void Update(float deltaTime, HashSet<ActorID> owners);
        void FlushRemovals();
        void Clear();
    }

    internal sealed unsafe class ComponentUpdateGroup<T> : IComponentUpdateGroup
        where T : IComponentUpdate<T>
    {
        public static readonly ComponentUpdateGroup<T> Instance = new();

        private static readonly delegate* managed<T, float, void> _update = &T.OnUpdate;

        private readonly List<T?> _components = new();
        private readonly Dictionary<object, int> _index = new(ReferenceEqualityComparer.Instance);
        private int _removed;
        private bool _registered;

        public int Count => _components.Count - _removed;

        public void Add(T component)
        {
            if (!_registered)
            {
                ActorRegistry.AddGroup(this);
                _registered = true;
            }
            _index[component] = _components.Count;
            _components.Add(component);
        }

        public void Remove(T component)
        {
            if (!_index.Remove(component, out int i))
                return;
            _components[i] = default;
            _removed++;
        }

        public void Update(float deltaTime)
        {
            int count = _components.Count;
            for (int i = 0; i < count; i++)
            {
                T? component = _components[i];
                if (component is not null)
                    _update(component, deltaTime);
            }
        }

        public void Update(float deltaTime, HashSet<ActorID> owners)
        {
            int count = _components.Count;
            for (int i = 0; i < count; i++)
            {
                T? component = _components[i];
                if (component is not null && ActorRegistry.GetOwner(component) is { } owner && owners.Contains(owner.ID))
                    _update(component, deltaTime);
            }
        }

        public void FlushRemovals()
        {
            if (_removed == 0)
                return;
            _components.RemoveAll(c => c is null);
            _removed = 0;
            _index.Clear();
            for (int i = 0; i < _components.Count; i++)
                _index[_components[i]!] = i;
        }

        public void Clear()
        {
            _components.Clear();
            _index.Clear();
            _removed = 0;
        }
    }

    internal sealed unsafe class ComponentFixedUpdateGroup<T> : IComponentUpdateGroup
        where T : IComponentFixedUpdate<T>
    {
        public static readonly ComponentFixedUpdateGroup<T> Instance = new();

        private static readonly delegate* managed<T, float, void> _update = &T.OnFixedUpdate;

        private readonly List<T?> _components = new();
        private readonly Dictionary<object, int> _index = new(ReferenceEqualityComparer.Instance);
        private int _removed;
        private bool _registered;

        public int Count => _components.Count - _removed;

        public void Add(T component)
        {
            if (!_registered)
            {
                ActorRegistry.AddFixedGroup(this);
                _registered = true;
            }
            _index[component] = _components.Count;
            _components.Add(component);
        }

        public void Remove(T component)
        {
            if (!_index.Remove(component, out int i))
                return;
            _components[i] = default;
            _removed++;
        }

        public void Update(float deltaTime)
        {
            int count = _components.Count;
            for (int i = 0; i < count; i++)
            {
                T? component = _components[i];
                if (component is not null)
                    _update(component, deltaTime);
            }
        }

        public void Update(float deltaTime, HashSet<ActorID> owners)
        {
            int count = _components.Count;
            for (int i = 0; i < count; i++)
            {
                T? component = _components[i];
                if (component is not null && ActorRegistry.GetOwner(component) is { } owner && owners.Contains(owner.ID))
                    _update(component, deltaTime);
            }
        }

        public void FlushRemovals()
        {
            if (_removed == 0)
                return;
            _components.RemoveAll(c => c is null);
            _removed = 0;
            _index.Clear();
            for (int i = 0; i < _components.Count; i++)
                _index[_components[i]!] = i;
        }

        public void Clear()
        {
            _components.Clear();
            _index.Clear();
            _removed = 0;
        }
    }
}
