// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;

namespace xg.editor
{
    // The editor's undo history: a list of entries and a cursor (how many are applied). Recording drops the undone
    // entries after the cursor. Tools record through Tools.Undo (IUndoRecorder); sources (IUndoSource) are compared
    // with their last recorded state at the end of every outermost Group and, between interactions, by Tick, so an
    // edit made anywhere becomes an entry (labelled by the source's Describe).
    public sealed class UndoSystem : ISubsystem, IUndoRecorder
    {
        public const int MaxEntries = 500;
        public const long MaxBytes = 256L * 1024 * 1024;
        private const long SyncMilliseconds = 300;
        private const double MergeSeconds = 0.75;

        private readonly List<UndoEntry> _entries = new();
        private readonly List<IUndoSource> _sources = new();
        private readonly Dictionary<string, (IUndoSource Source, UndoScope Scope, string State)> _baseline = new();
        private readonly HashSet<string> _unsettled = new();
        private readonly List<(UndoScope Scope, string State)> _states = new();
        private readonly List<IUndoStep> _pending = new();
        private int _cursor;
        private int _depth;
        private string? _groupLabel;
        private bool _discard;
        private bool _wasSuspended;
        private long _syncedAt;
        private long _nextId = 1;
        private int _press;
        private bool _pressed;
        private bool _inputBusy;

        public IReadOnlyList<UndoEntry> Entries => _entries;
        // How many entries are applied; entries at Cursor and after are undone.
        public int Cursor => _cursor;
        public int Version { get; private set; }
        public bool CanUndo => _cursor > 0;
        public bool CanRedo => _cursor < _entries.Count;
        // True while an entry is being undone or redone; nothing is recorded then.
        public bool IsApplying { get; private set; }
        public IUndoItemResolver? Resolver { get; set; }
        // Recording, undo and redo stop while this returns true (play mode).
        public Func<bool>? Suspended { get; set; }
        // Tick waits while this returns true (an edit in progress that input alone doesn't show, like a gizmo drag).
        public Func<bool>? Busy { get; set; }
        // True while something is being dragged or typed, so Tick waits.
        public bool IsHeld => _inputBusy || Busy?.Invoke() == true;

        public event Action? Changed;

        public void Initialize() { }
        public void Update(float dt) { }
        public void Shutdown() { }

        public void AddSource(IUndoSource source)
        {
            if (!_sources.Contains(source))
                _sources.Add(source);
        }

        // ------------------------------------------------------------
        // Recording
        // ------------------------------------------------------------
        public void Record(string label, Action undo, Action redo)
        {
            using (Group(label))
                AddStep(new DelegateUndoStep(UndoScope.Editor, undo, redo));
        }

        public IDisposable Group(string label)
        {
            if (_depth++ == 0)
            {
                _groupLabel = label;
                _pending.Clear();
                _discard = false;
            }
            return new GroupScope(this);
        }

        // Adds a step to the open group, or records it as its own entry.
        public void AddStep(IUndoStep step, string? label = null, string? mergeKey = null)
        {
            if (IsApplying || IsSuspended)
                return;
            if (_depth > 0)
            {
                _pending.Add(step);
                return;
            }
            Sync(step is SelectionUndoStep);
            Push(new List<IUndoStep> { step }, label ?? "Edit", mergeKey);
        }

        // Called by Selection on every change it makes for the user (not for Validate or remaps). A change that only
        // drops items that no longer exist (a removed actor) is part of the edit that removed them, not an action.
        public void RecordSelection(object[] before, object[] after)
        {
            if (IsApplying || IsSuspended)
                return;
            SelectionUndoStep step = new(Stabilize(before), Stabilize(after));
            bool pruning = after.All(before.Contains) && before.Where(b => !after.Contains(b)).All(b => Resolver?.Resolve(b) is null);
            if (pruning && _depth == 0)
            {
                List<IUndoStep> steps = new() { step };
                CommitContent(steps, false);
                if (steps.OfType<SnapshotUndoStep>().FirstOrDefault() is { } snapshot)
                    Push(steps, Describe(snapshot), null);
                return;
            }
            string? mergeKey = _pressed ? $"selection#{_press}" : null;
            AddStep(step, SelectionLabel(after), mergeKey);
        }

        private object[] Stabilize(object[] items) => Resolver is null ? items.ToArray() : items.Select(Resolver.Stabilize).ToArray();

        private string SelectionLabel(object[] items)
        {
            if (items.Length == 0)
                return "Clear Selection";
            string Name(object item) => Resolver?.NameOf(item) ?? item.ToString() ?? "?";
            if (items.Length == 1)
                return $"Select {Name(items[0])}";
            string names = string.Join(", ", items.Take(2).Select(Name));
            return items.Length > 2 ? $"Select {names}, ... ({items.Length})" : $"Select {names} ({items.Length})";
        }

        private void EndGroup()
        {
            if (--_depth > 0)
                return;
            List<IUndoStep> steps = new(_pending);
            _pending.Clear();
            string label = _groupLabel ?? "Edit";
            _groupLabel = null;
            if (IsSuspended)
                return;
            CommitContent(steps, false);
            if (_discard)
            {
                _discard = false;
                return;
            }
            if (steps.Count > 0)
                Push(steps, label, null);
        }

        private void Push(List<IUndoStep> steps, string label, string? mergeKey)
        {
            if (steps.Count == 0)
                return;
            if (_cursor < _entries.Count)
                _entries.RemoveRange(_cursor, _entries.Count - _cursor);
            if (mergeKey is not null && _entries.Count > 0 && _entries[^1] is { } last && last.MergeKey == mergeKey
                && (DateTime.Now - last.Time).TotalSeconds < MergeSeconds)
            {
                last.Steps.AddRange(steps);
                last.Label = label;
                last.Time = DateTime.Now;
            }
            else
            {
                _entries.Add(new UndoEntry(_nextId++, label, steps, mergeKey));
            }
            long bytes = _entries.Sum(e => e.Bytes);
            while (_entries.Count > 1 && (_entries.Count > MaxEntries || bytes > MaxBytes))
            {
                bytes -= _entries[0].Bytes;
                _entries.RemoveAt(0);
            }
            _cursor = _entries.Count;
            Bump();
            Debug.Log($"[Undo] Recorded \"{_entries[^1].Label}\" ({_entries[^1].Scope.Display}), cursor {_cursor}/{_entries.Count}");
        }

        // Appends a snapshot step per source scope whose state changed since it was last recorded, and drops the history
        // when a scope went away (its scene closed), since its entries can't be applied any more.
        private void CommitContent(List<IUndoStep> into, bool poll)
        {
            bool removed = false;
            HashSet<string> seen = new();
            foreach (IUndoSource source in _sources)
            {
                _states.Clear();
                source.Collect(_states, poll);
                foreach ((UndoScope scope, string state) in _states)
                {
                    seen.Add(scope.Key);
                    string? settled = source.TakeSettled(scope);
                    if (source.IsBusy(scope))
                    {
                        _unsettled.Add(scope.Key);
                        continue;
                    }
                    if (_unsettled.Remove(scope.Key) || (!_baseline.TryGetValue(scope.Key, out var known) && settled is null))
                    {
                        _baseline[scope.Key] = (source, scope, state);
                        continue;
                    }
                    if (settled is not null)
                        _baseline[scope.Key] = known = (source, scope, settled);
                    if (known.State == state)
                        continue;
                    into.Add(new SnapshotUndoStep(source, scope, known.State, state));
                    _baseline[scope.Key] = (source, scope, state);
                }
            }
            foreach ((string key, var known) in _baseline.Where(p => !seen.Contains(p.Key)).ToArray())
            {
                _baseline.Remove(key);
                _unsettled.Remove(key);
                if (known.Scope.Kind == UndoScopeKind.Scene)
                    removed = true;
                else
                    DropScope(known.Scope);
            }
            if (removed && _entries.Count > 0)
            {
                Debug.Log("[Undo] A scene closed; history cleared");
                ClearEntries();
            }
        }

        // Removes a closed scope's steps (an asset editor closed) and the entries left empty, keeping the rest.
        private void DropScope(UndoScope scope)
        {
            int dropped = 0;
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                if (_entries[i].Steps.RemoveAll(s => s.Scope.Key == scope.Key) == 0 || _entries[i].Steps.Count > 0)
                    continue;
                _entries.RemoveAt(i);
                if (i < _cursor)
                    _cursor--;
                dropped++;
            }
            if (dropped == 0)
                return;
            Bump();
            Debug.Log($"[Undo] {scope.Display} closed; dropped {dropped} entr{(dropped == 1 ? "y" : "ies")}");
        }

        // Takes the sources' current states as recorded, without making an entry.
        private void Rebaseline()
        {
            foreach (IUndoSource source in _sources)
            {
                _states.Clear();
                source.Collect(_states, false);
                foreach ((UndoScope scope, string state) in _states)
                {
                    source.TakeSettled(scope);
                    if (source.IsBusy(scope))
                        _unsettled.Add(scope.Key);
                    else
                        _baseline[scope.Key] = (source, scope, state);
                }
            }
        }

        // Records changes made outside any group as their own entry. Returns true when it recorded one. poll: see
        // IUndoSource.Collect.
        public bool Sync(bool poll = false)
        {
            if (IsApplying || IsSuspended || _depth > 0)
                return false;
            _syncedAt = Environment.TickCount64;
            List<IUndoStep> steps = new();
            int before = _entries.Count;
            CommitContent(steps, poll);
            if (steps.Count == 0)
                return before != _entries.Count;
            string label = steps.Count == 1 && steps[0] is SnapshotUndoStep snapshot
                ? Describe(snapshot)
                : $"Edit {steps.Count} Scopes";
            Push(steps, label, null);
            return true;
        }

        private string Describe(SnapshotUndoStep step)
        {
            IUndoSource? source = _sources.FirstOrDefault(s => _baseline.TryGetValue(step.Scope.Key, out var known) && known.Source == s);
            try
            {
                return source?.Describe(step.Scope, step.Before, step.After) ?? $"Edit {step.Scope.Display}";
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Undo] Could not describe a change of {step.Scope.Display}: {e.Message}");
                return $"Edit {step.Scope.Display}";
            }
        }

        // Once a frame from inside a GUI pass, the only place input can be read: notes mouse presses (selection changes
        // during one press merge) and whether a drag or an edit is in progress, which holds Tick back.
        public void SampleInput()
        {
            if (!Gui.IsAvailable)
                return;
            bool down = Gui.MouseDown(0) || Gui.MouseDown(1) || Gui.MouseDown(2);
            if (down && !_pressed)
                _press++;
            _pressed = down;
            _inputBusy = down || Gui.AnyItemActive;
        }

        // Once a frame: follows play mode and records edits made outside groups while nothing is being dragged or typed
        // (as SampleInput last saw it).
        public void Tick()
        {
            if (IsSuspended)
            {
                _wasSuspended = true;
                return;
            }
            if (_wasSuspended)
            {
                _wasSuspended = false;
                Rebaseline();
                return;
            }
            if (IsHeld || Environment.TickCount64 - _syncedAt < SyncMilliseconds)
                return;
            Sync(true);
        }

        // ------------------------------------------------------------
        // Undo, redo, jump
        // ------------------------------------------------------------
        public bool Undo() => Move(() => _cursor - 1, false);

        public bool Redo() => Move(() => _cursor + 1, false);

        // Undoes or redoes entries until cursor entries are applied (0 = the initial state).
        public bool JumpTo(int cursor) => Move(() => cursor, true);

        private bool Move(Func<int> target, bool absolute)
        {
            if (_depth > 0)
                _discard = true;
            if (IsSuspended)
            {
                Debug.LogWarning("[Undo] Stop play mode to undo or redo");
                return false;
            }
            if (IsApplying)
                return false;
            int before = _cursor;
            bool flushed = FlushUnrecorded();
            int cursor = target();
            if (flushed && absolute && cursor > before)
            {
                Debug.Log("[Undo] Unrecorded changes were recorded first, which removed the undone actions; jump skipped");
                return false;
            }
            if (cursor < 0 || cursor > _entries.Count || cursor == _cursor)
                return false;
            IsApplying = true;
            try
            {
                while (_cursor > cursor)
                    Apply(_entries[--_cursor], true);
                while (_cursor < cursor)
                    Apply(_entries[_cursor++], false);
            }
            finally
            {
                IsApplying = false;
            }
            Rebaseline();
            Bump();
            string current = _cursor == 0 ? "Initial State" : _entries[_cursor - 1].Label;
            Debug.Log($"[Undo] Cursor {_cursor}/{_entries.Count}: {current}");
            return true;
        }

        private bool FlushUnrecorded()
        {
            int depth = _depth;
            _depth = 0;
            try
            {
                return Sync();
            }
            finally
            {
                _depth = depth;
            }
        }

        private static void Apply(UndoEntry entry, bool undo)
        {
            for (int phase = 0; phase <= 1; phase++)
            {
                if (undo)
                {
                    for (int i = entry.Steps.Count - 1; i >= 0; i--)
                        Run(entry, entry.Steps[i], phase, true);
                }
                else
                {
                    foreach (IUndoStep step in entry.Steps)
                        Run(entry, step, phase, false);
                }
            }
        }

        private static void Run(UndoEntry entry, IUndoStep step, int phase, bool undo)
        {
            if (step.Phase != phase)
                return;
            try
            {
                if (undo)
                    step.Undo();
                else
                    step.Redo();
            }
            catch (Exception e)
            {
                Debug.LogError($"[Undo] {(undo ? "Undo" : "Redo")} of \"{entry.Label}\" failed: {e.Message}");
            }
        }

        public void Clear()
        {
            ClearEntries();
            Rebaseline();
            Debug.Log("[Undo] History cleared");
        }

        private void ClearEntries()
        {
            _entries.Clear();
            _cursor = 0;
            Bump();
        }

        private bool IsSuspended => Suspended?.Invoke() == true;

        private void Bump()
        {
            Version++;
            Changed?.Invoke();
        }

        private sealed class GroupScope : IDisposable
        {
            private UndoSystem? _owner;

            public GroupScope(UndoSystem owner) => _owner = owner;

            public void Dispose()
            {
                _owner?.EndGroup();
                _owner = null;
            }
        }
    }
}
