// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text.Json.Nodes;

namespace xg.mcp
{
    public enum CallState
    {
        Queued,
        WaitingForApproval,
        Running,
        Done,
        Failed,
        Canceled,
    }

    // Why a call never ran.
    public enum CallRefusal
    {
        None,
        Policy,
        User,
        Timeout,
        // Plan First was on in the prompt panel: edits wait until the user runs the plan.
        Plan,
    }

    // Image is a PNG shown next to the text.
    public sealed record CallResult(bool IsError, string Text, byte[]? Image = null);

    // A command that takes several updates. Poll runs once per update on the Update thread until it returns a result (or
    // throws, which fails the call); Dispose follows, also when the call is canceled.
    public abstract class MCPWork : IDisposable
    {
        public abstract CallResult? Poll();

        public virtual void Dispose()
        {
        }
    }

    // One submitted command. Result completes exactly once.
    public sealed class MCPCall
    {
        internal readonly TaskCompletionSource<CallResult> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Approved;
        internal CallResult? Outcome;

        internal MCPCall(long id, MCPCaller caller, MCPTool tool, JsonObject? arguments, string? turn)
        {
            Id = id;
            Caller = caller;
            Tool = tool;
            Arguments = arguments;
            Turn = turn;
        }

        public long Id { get; }
        public MCPCaller Caller { get; }
        public MCPTool Tool { get; }
        public JsonObject? Arguments { get; }
        // Groups the calls of one prompt; null when the caller doesn't say.
        public string? Turn { get; }
        public CallState State { get; internal set; }
        public CallRefusal Refusal { get; internal set; }
        // When the user was asked; the call is denied ApprovalTimeout later.
        public DateTime AskedAt { get; internal set; }
        public string Stage { get; internal set; } = string.Empty;
        // What the user is asked to approve.
        public string Summary { get; internal set; } = string.Empty;
        public Task<CallResult> Result => Completion.Task;
    }

    public interface ICommandPolicy
    {
        Permission Check(MCPCall call);
    }

    public sealed class ConnectionPolicy : ICommandPolicy
    {
        public Permission Check(MCPCall call)
        {
            int kind = (int)call.Tool.Kind;
            return kind < call.Caller.Permissions.Length ? call.Caller.Permissions[kind] : Permission.Deny;
        }
    }

    // Queues commands from any thread and runs them on the thread that calls Update, one caller after the other. It
    // knows nothing about HTTP or the editor.
    public sealed class CommandHost
    {
        public const int MaxQueued = 64;
        public const int MaxQueuedPerCaller = 16;
        public const int MaxResult = 40000;
        public const int MaxJobs = 64;

        private readonly object _lock = new();
        private readonly Dictionary<MCPCaller, Queue<MCPCall>> _queues = new();
        private readonly List<MCPCaller> _turns = new();
        private readonly Dictionary<long, MCPCall> _asked = new();
        private readonly Dictionary<long, MCPCall> _jobs = new();
        private readonly List<(MCPCall Call, MCPWork Work)> _working = new();
        private readonly Dictionary<string, MCPTool> _tools = new(StringComparer.Ordinal);
        private int _queued;
        private int _next;
        private long _lastId;
        private bool _stopped;

        public ICommandPolicy Policy { get; set; } = new ConnectionPolicy();
        // Set by whatever can show an approval to the user. Without one, Ask means Deny.
        public Action<MCPCall>? Approver { get; set; }
        public TimeSpan ApprovalTimeout { get; set; } = TimeSpan.FromMinutes(5);
        public Action<string>? Log { get; set; }

        // Activity, raised on the Update thread.
        public event Action<MCPCall>? Asked;
        public event Action<MCPCall>? Started;
        public event Action<MCPCall>? Progress;
        public event Action<MCPCall, CallResult>? Finished;

        public IReadOnlyCollection<MCPTool> Tools => _tools.Values;

        // A number no call has, for jobs that aren't calls.
        public long NewId()
        {
            lock (_lock)
                return ++_lastId;
        }

        public void Add(MCPTool tool) => _tools.Add(tool.Name, tool);

        public MCPTool? Find(string name) => _tools.GetValueOrDefault(name);

        // Throws MCPException when the queue is full or the host stopped.
        public MCPCall Submit(MCPCaller caller, MCPTool tool, JsonObject? arguments, string? turn = null)
        {
            lock (_lock)
            {
                if (_stopped)
                    throw new MCPException("The editor is closing.");
                if (!caller.Accepted)
                    throw new MCPException("This connection was disconnected.");
                Queue<MCPCall>? queue = _queues.GetValueOrDefault(caller);
                if (_queued >= MaxQueued || queue?.Count >= MaxQueuedPerCaller)
                    throw new MCPException("Too many calls are waiting. Try again when some have finished.");
                MCPCall call = new(++_lastId, caller, tool, arguments, turn);
                Enqueue(call);
                return call;
            }
        }

        // Drops a call that hasn't started (the client stopped waiting). One that waits for the user's approval stays and
        // becomes a job the client can ask about; returns true for that.
        public bool Abandon(MCPCall call)
        {
            lock (_lock)
            {
                if (call.State == CallState.WaitingForApproval || (call.State == CallState.Queued && call.Approved))
                    return true;
                if (call.State != CallState.Queued)
                    return false;
                call.State = CallState.Canceled;
            }
            call.Completion.TrySetResult(new CallResult(true, "The call was canceled before it started."));
            return false;
        }

        // A call of this caller that waited for approval, also after it ended (the last MaxJobs are kept).
        public MCPCall? Job(MCPCaller caller, long id)
        {
            lock (_lock)
                return _jobs.TryGetValue(id, out MCPCall? call) && call.Caller == caller ? call : null;
        }

        public static CallResult? OutcomeOf(MCPCall call) => call.Outcome;

        // The caller withdraws a call that still waits for approval.
        public bool Withdraw(MCPCall call)
        {
            lock (_lock)
                if (!_asked.Remove(call.Id))
                    return false;
            Finish(call, CallState.Canceled, new CallResult(true, "The call was canceled."));
            return true;
        }

        public void Update(double budgetMilliseconds)
        {
            Expire();
            foreach ((MCPCall call, MCPWork work) in _working.ToArray())
                Advance(call, work);
            long start = Stopwatch.GetTimestamp();
            while (Take() is { } call)
            {
                Run(call);
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= budgetMilliseconds)
                    break;
            }
        }

        // The user's answer to an approval. False when the call is no longer waiting.
        public bool Answer(long id, bool allow) => Answer(id, allow, CallRefusal.User);

        // Denies a waiting call for another reason than the user's answer; message is what the caller is told.
        public bool Refuse(long id, CallRefusal refusal, string message) => Answer(id, false, refusal, message);

        private bool Answer(long id, bool allow, CallRefusal refusal, string? message = null)
        {
            MCPCall? call;
            lock (_lock)
            {
                if (!_asked.Remove(id, out call))
                    return false;
                if (allow)
                {
                    call.Approved = true;
                    call.State = CallState.Queued;
                    Enqueue(call);
                    return true;
                }
            }
            call.Refusal = refusal;
            Finish(call, CallState.Failed, new CallResult(true, message ?? (refusal == CallRefusal.Timeout
                ? $"{call.Tool.Name} wasn't approved in time, so it was denied."
                : $"{call.Tool.Name} was denied by the user.")));
            return true;
        }

        // Cancels everything one caller has waiting. Edits already made stay.
        public int Cancel(MCPCaller caller, string reason)
        {
            List<MCPCall> dropped;
            lock (_lock)
            {
                dropped = _queues.Remove(caller, out Queue<MCPCall>? queue) ? queue.Where(c => c.State == CallState.Queued).ToList() : new();
                _queued -= queue?.Count ?? 0;
                _turns.Remove(caller);
                foreach (MCPCall call in _asked.Values.Where(c => c.Caller == caller).ToArray())
                {
                    _asked.Remove(call.Id);
                    dropped.Add(call);
                }
            }
            foreach ((MCPCall call, MCPWork work) in _working.Where(w => w.Call.Caller == caller).ToArray())
            {
                End(call, work);
                dropped.Add(call);
            }
            foreach (MCPCall call in dropped)
                Finish(call, CallState.Canceled, new CallResult(true, reason));
            return dropped.Count;
        }

        public void Stop()
        {
            List<MCPCaller> callers;
            lock (_lock)
            {
                _stopped = true;
                callers = _queues.Keys.Concat(_asked.Values.Select(c => c.Caller)).Concat(_working.Select(w => w.Call.Caller)).Distinct().ToList();
            }
            foreach (MCPCaller caller in callers)
                Cancel(caller, "The editor is closing.");
        }

        public void Report(MCPCall call, string stage)
        {
            call.Stage = stage;
            Raise(() => Progress?.Invoke(call));
        }

        private void Enqueue(MCPCall call)
        {
            if (!_queues.TryGetValue(call.Caller, out Queue<MCPCall>? queue))
            {
                queue = new Queue<MCPCall>();
                _queues[call.Caller] = queue;
                _turns.Add(call.Caller);
            }
            queue.Enqueue(call);
            _queued++;
        }

        private MCPCall? Take()
        {
            lock (_lock)
            {
                while (_turns.Count > 0)
                {
                    if (_next >= _turns.Count)
                        _next = 0;
                    MCPCaller caller = _turns[_next];
                    Queue<MCPCall> queue = _queues[caller];
                    MCPCall call = queue.Dequeue();
                    _queued--;
                    if (queue.Count == 0)
                    {
                        _queues.Remove(caller);
                        _turns.RemoveAt(_next);
                    }
                    else
                    {
                        _next++;
                    }
                    if (call.State != CallState.Queued)
                        continue;
                    call.State = CallState.Running;
                    return call;
                }
                return null;
            }
        }

        private void Run(MCPCall call)
        {
            Permission permission;
            try
            {
                permission = Policy.Check(call);
            }
            catch (Exception e)
            {
                Log?.Invoke($"The policy failed: {e}");
                permission = Permission.Deny;
            }
            if (permission == Permission.Ask && !call.Approved)
            {
                try
                {
                    call.Summary = call.Tool.Preview?.Invoke(ArgumentsOf(call)) ?? call.Tool.Name;
                }
                catch (MCPException e)
                {
                    Finish(call, CallState.Failed, new CallResult(true, e.Message));
                    return;
                }
                catch (Exception e)
                {
                    Log?.Invoke($"{call.Tool.Name} failed: {e}");
                    Finish(call, CallState.Failed, new CallResult(true, $"{call.Tool.Name} failed: {e.Message}"));
                    return;
                }
                Ask(call);
                return;
            }
            if (permission == Permission.Deny)
            {
                call.Refusal = CallRefusal.Policy;
                Finish(call, CallState.Failed, new CallResult(true, $"This connection isn't allowed to use {call.Tool.Name}."));
                return;
            }

            Raise(() => Started?.Invoke(call));
            CallResult? result = Try(call, () =>
            {
                MCPArguments arguments = ArgumentsOf(call);
                if (call.Tool.Begin is not { } begin)
                    return new CallResult(false, call.Tool.Run(arguments).ToJsonString(JSONRPC.Compact));
                _working.Add((call, begin(arguments)));
                return null;
            });
            if (result is not null)
                Finish(call, result.IsError ? CallState.Failed : CallState.Done, result);
        }

        private void Advance(MCPCall call, MCPWork work)
        {
            if (call.State != CallState.Running || Try(call, work.Poll) is not { } result)
                return;
            End(call, work);
            Finish(call, result.IsError ? CallState.Failed : CallState.Done, result);
        }

        private void End(MCPCall call, MCPWork work)
        {
            _working.RemoveAll(w => w.Work == work);
            try
            {
                work.Dispose();
            }
            catch (Exception e)
            {
                Log?.Invoke($"{call.Tool.Name} could not clean up: {e}");
            }
        }

        private CallResult? Try(MCPCall call, Func<CallResult?> step)
        {
            try
            {
                CallResult? result = step();
                return result?.Text.Length > MaxResult
                    ? new CallResult(true, $"The result has {result.Text.Length} characters, more than the limit of {MaxResult}. Ask for less, for example with limit or a filter.")
                    : result;
            }
            catch (MCPException e)
            {
                return new CallResult(true, e.Message);
            }
            catch (Exception e)
            {
                Log?.Invoke($"{call.Tool.Name} failed: {e}");
                return new CallResult(true, $"{call.Tool.Name} failed: {e.Message}");
            }
        }

        private static MCPArguments ArgumentsOf(MCPCall call) => new(call.Arguments, call.Tool.Schema) { Caller = call.Caller, Approved = call.Approved ? call.Summary : null };

        private void Ask(MCPCall call)
        {
            if (Approver is not { } approver)
            {
                call.Refusal = CallRefusal.Policy;
                Finish(call, CallState.Failed, new CallResult(true, $"{call.Tool.Name} needs the user's approval, and nothing can ask for it yet."));
                return;
            }
            lock (_lock)
            {
                call.State = CallState.WaitingForApproval;
                call.AskedAt = DateTime.UtcNow;
                _asked[call.Id] = call;
                _jobs[call.Id] = call;
                if (_jobs.Count > MaxJobs)
                    _jobs.Remove(_jobs.Where(j => j.Value.Outcome is not null).Select(j => j.Key).DefaultIfEmpty(_jobs.Keys.Min()).Min());
            }
            Raise(() => Asked?.Invoke(call));
            Raise(() => approver(call));
        }

        private void Expire()
        {
            MCPCall[] expired;
            lock (_lock)
            {
                if (_asked.Count == 0)
                    return;
                expired = _asked.Values.Where(c => DateTime.UtcNow - c.AskedAt >= ApprovalTimeout).ToArray();
            }
            foreach (MCPCall call in expired)
                Answer(call.Id, false, CallRefusal.Timeout);
        }

        private void Finish(MCPCall call, CallState state, CallResult result)
        {
            call.State = state;
            call.Outcome = result;
            call.Completion.TrySetResult(result);
            Raise(() => Finished?.Invoke(call, result));
        }

        private void Raise(Action action)
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                Log?.Invoke($"An activity handler failed: {e}");
            }
        }
    }
}
