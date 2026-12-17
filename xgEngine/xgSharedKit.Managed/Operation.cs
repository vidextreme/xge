// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;

namespace xg
{
    public enum OperationStatus
    {
        Running,
        Succeeded,
        Failed,
        Canceled,
    }

    // Work that finishes later: a load on a job worker, a spawn spread over frames. Await it from main-thread code (the
    // code after the await resumes on the main thread, in a later frame when it had to wait), poll IsDone and Progress,
    // or handle Completed. Cancel stops it; awaiting a canceled operation throws OperationCanceledException, a failed one
    // InvalidOperationException with Error. Operations belong to their module: when it shuts down (hot reload, unload)
    // the running ones end as canceled without resuming anything that awaits them.
    public class Operation
    {
        private static readonly object _registry = new();
        private static readonly HashSet<Operation> _running = new();

        private readonly object _gate = new();
        private readonly CancellationTokenSource _cancel = new();
        private List<Action>? _continuations;
        private Action<Operation>? _completed;
        private float _progress;

        internal Operation()
        {
            lock (_registry)
                _running.Add(this);
        }

        public OperationStatus Status { get; private set; }

        public bool IsDone => Status != OperationStatus.Running;

        // 0..1; 1 once it succeeded.
        public float Progress => Volatile.Read(ref _progress);

        // Why it failed, or null.
        public string? Error { get; private set; }

        // Signalled by Cancel, for work that checks it between steps.
        public CancellationToken CancellationToken => _cancel.Token;

        // Raised on the main thread when it finishes (a handler added afterwards runs in the next frame).
        public event Action<Operation>? Completed
        {
            add
            {
                if (value is null)
                    return;
                lock (_gate)
                {
                    if (!IsDone)
                    {
                        _completed += value;
                        return;
                    }
                }
                Post(() => value(this));
            }
            remove
            {
                lock (_gate)
                    _completed -= value;
            }
        }

        // Ends it as canceled; anything already computed is dropped.
        public void Cancel()
        {
            if (IsDone)
                return;
            _cancel.Cancel();
            Finish(OperationStatus.Canceled, null);
        }

        public OperationAwaiter GetAwaiter() => new(this);

        public static Operation<T> FromResult<T>(T result)
        {
            Operation<T> operation = new();
            operation.Succeed(result);
            return operation;
        }

        public static Operation<T> FromError<T>(string error)
        {
            Operation<T> operation = new();
            operation.Fail(error);
            return operation;
        }

        internal void ReportProgress(float progress) => Volatile.Write(ref _progress, Math.Clamp(progress, 0.0f, 1.0f));

        internal void Fail(string error) => Finish(OperationStatus.Failed, error);

        internal bool Finish(OperationStatus status, string? error)
        {
            List<Action>? continuations;
            Action<Operation>? completed;
            lock (_gate)
            {
                if (IsDone)
                    return false;
                Error = error;
                if (status == OperationStatus.Succeeded)
                    Volatile.Write(ref _progress, 1.0f);
                Status = status;
                continuations = _continuations;
                completed = _completed;
                _continuations = null;
                _completed = null;
            }
            lock (_registry)
                _running.Remove(this);
            if (continuations is not null)
                foreach (Action continuation in continuations)
                    Post(continuation);
            if (completed is not null)
                Post(() => completed(this));
            return true;
        }

        internal void OnCompleted(Action continuation)
        {
            lock (_gate)
            {
                if (!IsDone)
                {
                    (_continuations ??= new List<Action>()).Add(continuation);
                    return;
                }
            }
            Post(continuation);
        }

        internal void ThrowIfUnsuccessful()
        {
            if (Status == OperationStatus.Canceled)
                throw new OperationCanceledException(CancellationToken.IsCancellationRequested ? CancellationToken : default);
            if (Status == OperationStatus.Failed)
                throw new InvalidOperationException(Error);
            if (Status == OperationStatus.Running)
                throw new InvalidOperationException("The operation hasn't finished");
        }

        // Every running operation of this module ends as canceled; their awaiters and Completed handlers are dropped
        // (they would run in a module that is going away).
        internal static void DropAll()
        {
            List<Operation> running;
            lock (_registry)
            {
                running = _running.ToList();
                _running.Clear();
            }
            foreach (Operation operation in running)
            {
                lock (operation._gate)
                {
                    operation._continuations = null;
                    operation._completed = null;
                }
                operation._cancel.Cancel();
                operation.Finish(OperationStatus.Canceled, null);
            }
        }

        private static void Post(Action action) => Jobs.Schedule(action, JobQueue.Main);
    }

    public sealed class Operation<T> : Operation
    {
        internal Operation()
        {
        }

        public T? Result { get; private set; }

        public new OperationAwaiter<T> GetAwaiter() => new(this);

        // A Task view, for Task.WhenAll and other Task code. Its continuations don't resume on the main thread.
        public Task<T> AsTask()
        {
            TaskCompletionSource<T> source = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Completed += _ =>
            {
                if (Status == OperationStatus.Succeeded)
                    source.TrySetResult(Result!);
                else if (Status == OperationStatus.Canceled)
                    source.TrySetCanceled();
                else
                    source.TrySetException(new InvalidOperationException(Error));
            };
            return source.Task;
        }

        internal void Succeed(T result)
        {
            Result = result;
            if (!Finish(OperationStatus.Succeeded, null))
                Result = default;
        }
    }

    public readonly struct OperationAwaiter : ICriticalNotifyCompletion
    {
        private readonly Operation _operation;

        internal OperationAwaiter(Operation operation) => _operation = operation;

        public bool IsCompleted => _operation.IsDone;

        public void GetResult() => _operation.ThrowIfUnsuccessful();

        public void OnCompleted(Action continuation) => _operation.OnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation) => _operation.OnCompleted(continuation);
    }

    public readonly struct OperationAwaiter<T> : ICriticalNotifyCompletion
    {
        private readonly Operation<T> _operation;

        internal OperationAwaiter(Operation<T> operation) => _operation = operation;

        public bool IsCompleted => _operation.IsDone;

        public T GetResult()
        {
            _operation.ThrowIfUnsuccessful();
            return _operation.Result!;
        }

        public void OnCompleted(Action continuation) => _operation.OnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation) => _operation.OnCompleted(continuation);
    }
}
