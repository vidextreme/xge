// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg
{
    // What an OnDataUpdate call gets besides its data: the frame's delta time, the element's actor and the job's command
    // buffer for anything that isn't the element itself (other actors, other pools, structural changes).
    public readonly struct DataUpdateContext
    {
        internal DataUpdateContext(float deltaTime, ActorID actor, CommandBuffer commands)
        {
            DeltaTime = deltaTime;
            Actor = actor;
            Commands = commands;
        }

        public float DeltaTime { get; }
        public ActorID Actor { get; }
        public CommandBuffer Commands { get; }
    }

    // Implemented through the IComponentDataUpdate interfaces; ComponentDataSet registers the update when it attaches.
    public interface IDataUpdateRegistrar<TData> where TData : unmanaged, IComponentData
    {
        void RegisterDataUpdate();
    }

    // ECS-style update of every element of TWrite (the whole pool, whichever component added it), possibly on several job
    // workers at once. The update may change only its own element; reads come in as `in` parameters (elements of the same
    // actor; elements whose actor lacks a read type are skipped). One module updates a data type: the first to claim it.
    [ScriptBase("Calls static OnDataUpdate on every element of the write struct with up to 3 read-only inputs, each play frame, possibly on job workers. Other changes go through context.Commands.",
        Kind = ScriptBaseKind.Interface, Label = "IComponentDataUpdate<…>", Requires = typeof(ComponentDataSet), Order = 10)]
    public interface IComponentDataUpdate<TSelf, TWrite> : IDataUpdateRegistrar<TWrite>
        where TSelf : IComponentDataUpdate<TSelf, TWrite>
        where TWrite : unmanaged, IComponentData
    {
        static abstract void OnDataUpdate(ref TWrite data, in DataUpdateContext context);
        void IDataUpdateRegistrar<TWrite>.RegisterDataUpdate() => DataUpdateGroup<TSelf, TWrite>.Instance.Register();
    }

    public interface IComponentDataUpdate<TSelf, TWrite, TRead1> : IDataUpdateRegistrar<TWrite>
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
    {
        static abstract void OnDataUpdate(ref TWrite data, in TRead1 read1, in DataUpdateContext context);
        void IDataUpdateRegistrar<TWrite>.RegisterDataUpdate() => DataUpdateGroup<TSelf, TWrite, TRead1>.Instance.Register();
    }

    public interface IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2> : IDataUpdateRegistrar<TWrite>
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
        where TRead2 : unmanaged, IComponentData
    {
        static abstract void OnDataUpdate(ref TWrite data, in TRead1 read1, in TRead2 read2, in DataUpdateContext context);
        void IDataUpdateRegistrar<TWrite>.RegisterDataUpdate() => DataUpdateGroup<TSelf, TWrite, TRead1, TRead2>.Instance.Register();
    }

    public interface IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2, TRead3> : IDataUpdateRegistrar<TWrite>
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2, TRead3>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
        where TRead2 : unmanaged, IComponentData
        where TRead3 : unmanaged, IComponentData
    {
        static abstract void OnDataUpdate(ref TWrite data, in TRead1 read1, in TRead2 read2, in TRead3 read3, in DataUpdateContext context);
        void IDataUpdateRegistrar<TWrite>.RegisterDataUpdate() => DataUpdateGroup<TSelf, TWrite, TRead1, TRead2, TRead3>.Instance.Register();
    }

    // Deferred work recorded during a data update and played back on the main thread after the pass, in job order.
    public sealed unsafe class CommandBuffer
    {
        private enum Op : byte
        {
            SetData,
            AddData,
            RemoveData,
            SetLocalTransform,
            SetWorldTransform,
            Destroy,
            Invoke,
        }

        private struct Entry
        {
            public Op Op;
            public uint Type;
            public ulong Actor;
            public int Offset;
            public int Size;
            public Action? Action;
            public string? Name;
        }

        private readonly List<Entry> _entries = new();
        private byte[] _bytes = new byte[256];
        private int _used;

        public int Count => _entries.Count;

        // Writes the actor's element of T, if it has one.
        public void SetData<T>(ActorID actor, in T value) where T : unmanaged, IComponentData => Record(Op.SetData, ComponentDataType<T>.Id, actor, value, typeof(T).Name);

        // Adds a reference to the actor's element of T (creating it) and writes it.
        public void AddData<T>(ActorID actor, in T value) where T : unmanaged, IComponentData => Record(Op.AddData, ComponentDataType<T>.Id, actor, value, typeof(T).Name);

        public void RemoveData<T>(ActorID actor) where T : unmanaged, IComponentData =>
            _entries.Add(new Entry { Op = Op.RemoveData, Type = ComponentDataType<T>.Id, Actor = actor, Name = typeof(T).Name });

        public void SetLocalTransform(ActorID actor, in TransformData value) => Record(Op.SetLocalTransform, 0, actor, value, null);
        public void SetWorldTransform(ActorID actor, in TransformData value) => Record(Op.SetWorldTransform, 0, actor, value, null);

        public void Destroy(ActorID actor) => _entries.Add(new Entry { Op = Op.Destroy, Actor = actor });

        // Runs on the main thread at playback.
        public void Invoke(Action action) => _entries.Add(new Entry { Op = Op.Invoke, Action = action });

        // Spawns a prefab at playback (main thread), at a world position and rotation; configure gets the root.
        public void Spawn(Prefab prefab, xg.math.Vector3 position, xg.math.Quaternion rotation, ActorID? parent = null, Action<Actor>? configure = null) =>
            Invoke(() => prefab.Spawn(parent, (position, rotation), configure));

        // Loads (once) and spawns a prefab asset at playback.
        public void Spawn(PrefabRef prefab, xg.math.Vector3 position, xg.math.Quaternion rotation, ActorID? parent = null, Action<Actor>? configure = null) =>
            Invoke(() => Prefab.Load(prefab)?.Spawn(parent, (position, rotation), configure));

        // Clones an actor of this module at playback, next to it; configure gets the copy.
        public void Clone(ActorID actor, Action<Actor>? configure = null) =>
            Invoke(() =>
            {
                if (ActorRegistry.TryGet(actor, out Actor? source) && source.IsValid)
                    configure?.Invoke(source.Clone());
            });

        private void Record<T>(Op op, uint type, ActorID actor, in T value, string? name) where T : unmanaged
        {
            int size = sizeof(T);
            if (_used + size > _bytes.Length)
                Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, _used + size));
            fixed (byte* p = &_bytes[_used])
                *(T*)p = value;
            _entries.Add(new Entry { Op = op, Type = type, Actor = actor, Offset = _used, Size = size, Name = name });
            _used += size;
        }

        internal void Playback()
        {
            nint engine = ScriptRuntime.EnginePtr;
            foreach (Entry e in _entries)
            {
                try
                {
                    Apply(engine, e);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }
            Clear();
        }

        private void Apply(nint engine, Entry e)
        {
            switch (e.Op)
            {
                case Op.SetData:
                case Op.AddData:
                {
                    if (e.Type == 0)
                        return;
                    if (e.Op == Op.AddData)
                    {
                        ComponentData.Native.GetTypeInfo(engine, ScriptRuntime.ModuleID, e.Type, out _, out _, out _, out uint flags);
                        if ((flags & (uint)ComponentDataFlags.EngineOwned) != 0)
                        {
                            Debug.LogError($"[ComponentData] CommandBuffer.AddData: {e.Name} is owned by the engine.");
                            return;
                        }
                    }
                    if (e.Op == Op.SetData)
                        DispatchGraph.SyncData(e.Type);
                    void* element = e.Op == Op.AddData ? ComponentData.Native.Add(engine, ScriptRuntime.ModuleID, e.Type, e.Actor) : ComponentData.Native.Get(engine, ScriptRuntime.ModuleID, e.Type, e.Actor);
                    if (element != null)
                        _bytes.AsSpan(e.Offset, e.Size).CopyTo(new Span<byte>(element, e.Size));
                    return;
                }
                case Op.RemoveData:
                    if (e.Type != 0)
                        ComponentData.Native.Remove(engine, ScriptRuntime.ModuleID, e.Type, e.Actor);
                    return;
                case Op.SetLocalTransform:
                case Op.SetWorldTransform:
                {
                    TransformData value;
                    fixed (byte* p = &_bytes[e.Offset])
                        value = *(TransformData*)p;
                    Transform t = Transform.Of(e.Actor);
                    if (!t.IsValid)
                        return;
                    if (e.Op == Op.SetLocalTransform)
                        t.Local = value;
                    else
                        t.World = value;
                    return;
                }
                case Op.Destroy:
                    if (ActorRegistry.TryGet(e.Actor, out Actor? actor))
                        actor.Destroy();
                    else
                        Actor.ActorUtils.XG_DestroyActor(engine, e.Actor, ScriptRuntime.ModuleID);
                    return;
                case Op.Invoke:
                    e.Action?.Invoke();
                    return;
            }
        }

        internal void Clear()
        {
            _entries.Clear();
            _used = 0;
        }
    }

    // One data update as a step of the Dispatch Graph: runs over the write pool, at once or split into ranges on workers, then
    // plays back the command buffers in range order and stamps the pool as changed.
    internal abstract unsafe class DataUpdateGroup : DispatchStep
    {
        internal const int ParallelThreshold = 2048;
        internal const int RangeSize = 512;

        private bool _claimed;
        private bool _blocked;
        private nint _dense;
        private nint _elementOwners;
        private int _elements;
        private int _rangeCount;
        private uint WriteType => Writes[0];
        private readonly List<CommandBuffer> _commands = new();
        protected readonly int[][] ReadSlots;
        protected readonly nint[] ReadDense;

        protected DataUpdateGroup(Type self, Type write, params Type[] reads)
            : base($"{self.Name}.OnDataUpdate({write.Name})", GroupOf(self, write, reads), DispatchStepKind.DataUpdate, DataPhase)
        {
            ReadSlots = new int[reads.Length][];
            ReadDense = new nint[reads.Length];
            for (int i = 0; i < reads.Length; i++)
                ReadSlots[i] = Array.Empty<int>();
        }

        public override bool OnWorkers => true;

        protected abstract uint WriteTypeId { get; }
        protected abstract bool WriteEngineOwned { get; }
        protected abstract void ReadTypeIds(uint[] ids);
        protected abstract void RunRange(void* write, ulong* owners, int start, int end, float dt, CommandBuffer commands);

        private static string? GroupOf(Type self, Type write, Type[] reads) =>
            UpdateFunctions.GroupOf(self, "OnDataUpdate", [write.MakeByRefType(), .. reads.Select(r => r.MakeByRefType()), typeof(DataUpdateContext).MakeByRefType()]);

        public void Register()
        {
            if (Index >= 0 || _blocked)
                return;
            uint write = WriteTypeId;
            if (write == 0 || WriteEngineOwned)
            {
                _blocked = true;
                Debug.LogError($"[ComponentData] {Name}: the written type is {(write == 0 ? "not registered" : "owned by the engine")}.");
                return;
            }
            uint[] reads = new uint[ReadDense.Length];
            ReadTypeIds(reads);
            Reads = reads;
            Writes = [write];
            DispatchGraph.Add(this);
        }

        public override void Reset()
        {
            nint engine = ScriptRuntime._enginePtr;
            if (_claimed && engine != 0)
                ComponentData.Native.ReleaseUpdater(engine, WriteType, ScriptRuntime.ModuleID);
            _claimed = false;
            _blocked = false;
            base.Reset();
        }

        public override void RunMain(float deltaTime) { }

        public override int PrepareBatches(float deltaTime, out int instances)
        {
            _rangeCount = 0;
            Fetch(false);
            instances = _elements;
            if (_elements > 0)
                _rangeCount = _elements < ParallelThreshold ? 1 : (_elements + RangeSize - 1) / RangeSize;
            while (_commands.Count < _rangeCount)
                _commands.Add(new CommandBuffer());
            _ = Worker;
            return _rangeCount;
        }

        public override void RunWorker(int batch, float deltaTime)
        {
            int start = batch * RangeSize;
            RunElements(start, _rangeCount == 1 ? _elements : Math.Min(start + RangeSize, _elements), deltaTime, _commands[batch]);
        }

        public override void FinishBatches()
        {
            for (int i = 0; i < _rangeCount; i++)
                _commands[i].Playback();
            if (_rangeCount > 0)
                ComponentData.Native.MarkAllChanged(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, WriteType);
        }

        // The elements of these actors, active or not.
        public override void RunFor(float deltaTime, HashSet<ActorID> owners)
        {
            Fetch(true);
            if (_elements == 0)
                return;
            if (_commands.Count == 0)
                _commands.Add(new CommandBuffer());
            for (int i = 0; i < _elements; i++)
                if (owners.Contains(new ActorID(((ulong*)_elementOwners)[i])))
                    RunElements(i, i + 1, deltaTime, _commands[0]);
            _commands[0].Playback();
            ComponentData.Native.MarkAllChanged(ScriptRuntime._enginePtr, ScriptRuntime.ModuleID, WriteType);
        }

        private void RunElements(int start, int end, float deltaTime, CommandBuffer commands)
        {
            using ScriptThread.Scope scope = new(Worker, null);
            try
            {
                RunRange((void*)_dense, (ulong*)_elementOwners, start, end, deltaTime, commands);
            }
            catch (Exception e)
            {
                Report(e);
            }
        }

        // The pools as they are now. No elements when another module updates this data.
        private void Fetch(bool all)
        {
            _elements = 0;
            nint engine = ScriptRuntime._enginePtr;
            if (_blocked || engine == 0)
                return;
            if (!_claimed)
            {
                if (!ComponentData.Native.ClaimUpdater(engine, WriteType, ScriptRuntime.ModuleID))
                {
                    _blocked = true;
                    Debug.LogWarning($"[ComponentData] {Name} ignored: another module already updates this data type.");
                    return;
                }
                _claimed = true;
            }

            ulong* owners = null;
            uint count = 0;
            void* dense = all
                ? ComponentData.Native.GetDense(engine, ScriptRuntime.ModuleID, WriteType, &owners, &count)
                : ComponentData.Native.GetDenseActive(engine, ScriptRuntime.ModuleID, WriteType, &owners, &count);
            if (count == 0 || dense == null)
                return;
            int n = (int)count;
            _dense = (nint)dense;
            _elementOwners = (nint)owners;
            _elements = n;
            for (int r = 0; r < Reads.Length; r++)
            {
                if (ReadSlots[r].Length < n)
                    ReadSlots[r] = new int[Math.Max(n, ReadSlots[r].Length * 2)];
                ulong* readOwners = null;
                uint readCount = 0;
                ReadDense[r] = (nint)ComponentData.Native.PeekDense(engine, ScriptRuntime.ModuleID, Reads[r], &readOwners, &readCount);
                fixed (int* slots = ReadSlots[r])
                    ComponentData.Native.Join(engine, ScriptRuntime.ModuleID, WriteType, Reads[r], slots, n);
                if (Reads[r] == 0 || ReadDense[r] == 0)
                    ReadSlots[r].AsSpan(0, n).Fill(-1);
            }
        }
    }

    internal sealed unsafe class DataUpdateGroup<TSelf, TWrite> : DataUpdateGroup
        where TSelf : IComponentDataUpdate<TSelf, TWrite>
        where TWrite : unmanaged, IComponentData
    {
        public static readonly DataUpdateGroup<TSelf, TWrite> Instance = new();

        private DataUpdateGroup() : base(typeof(TSelf), typeof(TWrite)) { }

        protected override uint WriteTypeId => ComponentDataType<TWrite>.Id;
        protected override bool WriteEngineOwned => ComponentDataType<TWrite>.IsEngineOwned;
        protected override void ReadTypeIds(uint[] ids) { }

        protected override void RunRange(void* write, ulong* owners, int start, int end, float dt, CommandBuffer commands)
        {
            TWrite* w = (TWrite*)write;
            for (int i = start; i < end; i++)
                TSelf.OnDataUpdate(ref w[i], new DataUpdateContext(dt, owners[i], commands));
        }
    }

    internal sealed unsafe class DataUpdateGroup<TSelf, TWrite, TRead1> : DataUpdateGroup
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
    {
        public static readonly DataUpdateGroup<TSelf, TWrite, TRead1> Instance = new();

        private DataUpdateGroup() : base(typeof(TSelf), typeof(TWrite), typeof(TRead1)) { }

        protected override uint WriteTypeId => ComponentDataType<TWrite>.Id;
        protected override bool WriteEngineOwned => ComponentDataType<TWrite>.IsEngineOwned;
        protected override void ReadTypeIds(uint[] ids) => ids[0] = ComponentDataType<TRead1>.Id;

        protected override void RunRange(void* write, ulong* owners, int start, int end, float dt, CommandBuffer commands)
        {
            TWrite* w = (TWrite*)write;
            TRead1* r1 = (TRead1*)ReadDense[0];
            int[] s1 = ReadSlots[0];
            for (int i = start; i < end; i++)
            {
                int a = s1[i];
                if (a < 0)
                    continue;
                TSelf.OnDataUpdate(ref w[i], in r1[a], new DataUpdateContext(dt, owners[i], commands));
            }
        }
    }

    internal sealed unsafe class DataUpdateGroup<TSelf, TWrite, TRead1, TRead2> : DataUpdateGroup
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
        where TRead2 : unmanaged, IComponentData
    {
        public static readonly DataUpdateGroup<TSelf, TWrite, TRead1, TRead2> Instance = new();

        private DataUpdateGroup() : base(typeof(TSelf), typeof(TWrite), typeof(TRead1), typeof(TRead2)) { }

        protected override uint WriteTypeId => ComponentDataType<TWrite>.Id;
        protected override bool WriteEngineOwned => ComponentDataType<TWrite>.IsEngineOwned;

        protected override void ReadTypeIds(uint[] ids)
        {
            ids[0] = ComponentDataType<TRead1>.Id;
            ids[1] = ComponentDataType<TRead2>.Id;
        }

        protected override void RunRange(void* write, ulong* owners, int start, int end, float dt, CommandBuffer commands)
        {
            TWrite* w = (TWrite*)write;
            TRead1* r1 = (TRead1*)ReadDense[0];
            TRead2* r2 = (TRead2*)ReadDense[1];
            int[] s1 = ReadSlots[0];
            int[] s2 = ReadSlots[1];
            for (int i = start; i < end; i++)
            {
                int a = s1[i];
                int b = s2[i];
                if (a < 0 || b < 0)
                    continue;
                TSelf.OnDataUpdate(ref w[i], in r1[a], in r2[b], new DataUpdateContext(dt, owners[i], commands));
            }
        }
    }

    internal sealed unsafe class DataUpdateGroup<TSelf, TWrite, TRead1, TRead2, TRead3> : DataUpdateGroup
        where TSelf : IComponentDataUpdate<TSelf, TWrite, TRead1, TRead2, TRead3>
        where TWrite : unmanaged, IComponentData
        where TRead1 : unmanaged, IComponentData
        where TRead2 : unmanaged, IComponentData
        where TRead3 : unmanaged, IComponentData
    {
        public static readonly DataUpdateGroup<TSelf, TWrite, TRead1, TRead2, TRead3> Instance = new();

        private DataUpdateGroup() : base(typeof(TSelf), typeof(TWrite), typeof(TRead1), typeof(TRead2), typeof(TRead3)) { }

        protected override uint WriteTypeId => ComponentDataType<TWrite>.Id;
        protected override bool WriteEngineOwned => ComponentDataType<TWrite>.IsEngineOwned;

        protected override void ReadTypeIds(uint[] ids)
        {
            ids[0] = ComponentDataType<TRead1>.Id;
            ids[1] = ComponentDataType<TRead2>.Id;
            ids[2] = ComponentDataType<TRead3>.Id;
        }

        protected override void RunRange(void* write, ulong* owners, int start, int end, float dt, CommandBuffer commands)
        {
            TWrite* w = (TWrite*)write;
            TRead1* r1 = (TRead1*)ReadDense[0];
            TRead2* r2 = (TRead2*)ReadDense[1];
            TRead3* r3 = (TRead3*)ReadDense[2];
            int[] s1 = ReadSlots[0];
            int[] s2 = ReadSlots[1];
            int[] s3 = ReadSlots[2];
            for (int i = start; i < end; i++)
            {
                int a = s1[i];
                int b = s2[i];
                int c = s3[i];
                if (a < 0 || b < 0 || c < 0)
                    continue;
                TSelf.OnDataUpdate(ref w[i], in r1[a], in r2[b], in r3[c], new DataUpdateContext(dt, owners[i], commands));
            }
        }
    }
}
