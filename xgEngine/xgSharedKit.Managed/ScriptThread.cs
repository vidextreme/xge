// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;

namespace xg
{
    // What a function may use while the Dispatch Graph runs it on workers.
    internal sealed class WorkerStep
    {
        public WorkerStep(string function, string? group, bool isData, uint[] types)
        {
            Function = function;
            Group = group ?? Dispatch.DefaultGroup;
            IsData = isData;
            _types = types;
        }

        public string Function { get; }
        public string Group { get; }
        // A data update, which may also read local transforms.
        public bool IsData { get; }
        private readonly uint[] _types;

        // A data update in Default may read any data, as nothing that writes runs next to it.
        public bool Allows(uint type) => (IsData && Group == Dispatch.DefaultGroup) || Array.IndexOf(_types, type) >= 0;

        public Exception Error(string api) => new InvalidOperationException(IsData
            ? $"{api} is main-thread only, and {Function} (group {Group}) runs on workers. Record it in context.Commands instead."
            : $"{api} is main-thread only, and {Function} runs on workers, because its group {Group} is Parallel. Move the call to a function of another group and call that with Dispatch.Call, or turn Parallel off for {Group} in the Dispatch Graph.");

        public Exception DataError(string type) => new InvalidOperationException(IsData
            ? $"{Function} (group {Group}) uses {type} without declaring it. Add it to its IComponentDataUpdate types, so nothing writes it at the same time."
            : $"{Function} uses {type}, which isn't its own data, and runs on workers, because its group {Group} is Parallel. Copy the value in a function of an earlier group, or turn Parallel off for {Group} in the Dispatch Graph.");
    }

    // Main-thread checks for APIs that change actors, components or native data, and what the function on this thread may use.
    public static class ScriptThread
    {
        private static int _mainThread;
        private static int _workers;
        [ThreadStatic] private static WorkerStep? _step;
        [ThreadStatic] private static Dispatch.CallBuffer? _calls;

        public static bool IsMain => _mainThread == 0 || Environment.CurrentManagedThreadId == _mainThread;

        // True inside a data update or a function of a parallel group, also when the main thread runs a part of it.
        public static bool InWorkerStep => _workers != 0 && _step is not null;

        internal static WorkerStep? Current => _workers == 0 ? null : _step;
        internal static Dispatch.CallBuffer? Calls => _calls;

        internal static void SetMain() => _mainThread = Environment.CurrentManagedThreadId;

        public static void CheckMain(string api)
        {
            if (Current is { } step)
                throw step.Error(api);
            if (!IsMain)
                throw new InvalidOperationException($"{api} is main-thread only.");
        }

        // CheckMain for calls that change what functions on workers may read (actors, their components): waits for them.
        internal static void CheckChange(string api)
        {
            CheckMain(api);
            DispatchGraph.Sync();
        }

        // Reading or writing an actor's element of a data type.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void CheckData(uint type, Type data)
        {
            if (_workers != 0 && _step is { } step)
            {
                if (!step.Allows(type))
                    throw step.DataError(data.Name);
                return;
            }
            DispatchGraph.SyncData(type);
        }

        internal readonly ref struct Scope
        {
            private readonly WorkerStep? _stepBefore;
            private readonly Dispatch.CallBuffer? _callsBefore;

            public Scope(WorkerStep step, Dispatch.CallBuffer? calls)
            {
                Interlocked.Increment(ref _workers);
                _stepBefore = _step;
                _callsBefore = _calls;
                _step = step;
                _calls = calls;
            }

            public void Dispose()
            {
                _step = _stepBefore;
                _calls = _callsBefore;
                Interlocked.Decrement(ref _workers);
            }
        }
    }
}
