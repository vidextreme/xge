// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    public enum UndoScopeKind
    {
        Editor,
        Selection,
        Scene,
        Asset,
    }

    // What an undo step changes: the selection, a scene (Key = scene GUID), an asset (Key = asset path) or editor state.
    public readonly record struct UndoScope(UndoScopeKind Kind, string Key, string Display)
    {
        public static readonly UndoScope Editor = new(UndoScopeKind.Editor, "editor", "Editor");
        public static readonly UndoScope Selection = new(UndoScopeKind.Selection, "selection", "Selection");
    }

    // One reversible change. Content steps (phase 0) run before selection steps (phase 1) in both directions, so a
    // selection can name actors that the content steps bring back.
    public interface IUndoStep
    {
        UndoScope Scope { get; }
        int Phase { get; }
        long Bytes { get; }
        void Undo();
        void Redo();
    }

    // State captured as text (a scene's JSON, an asset draft): UndoSystem compares captures with the last recorded one
    // and records the difference as a snapshot step, so edits made anywhere are undoable.
    public interface IUndoSource
    {
        // Appends the current state of every scope this source owns. poll = asked regularly, not because an edit ended: a
        // source whose state is slow to capture may return one that misses a change for about a second.
        void Collect(List<(UndoScope Scope, string State)> states, bool poll);

        // True while a scope's capture isn't settled yet (loading, a preview in progress); it isn't compared then.
        bool IsBusy(UndoScope scope);

        void Restore(UndoScope scope, string state);

        // A Title Case label for the change from before to after ("Rename Crate to Box").
        string Describe(UndoScope scope, string before, string after);
    }

    // Maps selection items to references that survive their actors being recreated (undo of a delete, a scene reload).
    public interface IUndoItemResolver
    {
        object Stabilize(object item);

        // The live item, or null when it's gone.
        object? Resolve(object stable);

        string NameOf(object item);
    }

    public sealed class UndoEntry
    {
        internal UndoEntry(long id, string label, List<IUndoStep> steps, string? mergeKey)
        {
            Id = id;
            Label = label;
            Steps = steps;
            MergeKey = mergeKey;
            Time = DateTime.Now;
        }

        public long Id { get; }
        public DateTime Time { get; internal set; }
        public string Label { get; internal set; }
        public List<IUndoStep> Steps { get; }
        public string? MergeKey { get; }
        public long Bytes => Steps.Sum(s => s.Bytes);

        // The first step that isn't editor state names the scope.
        public UndoScope Scope =>
            Steps.FirstOrDefault(s => s.Phase == 0 && s.Scope.Kind != UndoScopeKind.Editor)?.Scope
            ?? Steps.FirstOrDefault(s => s.Phase == 0)?.Scope
            ?? (Steps.Count > 0 ? Steps[0].Scope : UndoScope.Editor);
    }

    public sealed class DelegateUndoStep : IUndoStep
    {
        private readonly Action _undo;
        private readonly Action _redo;

        public DelegateUndoStep(UndoScope scope, Action undo, Action redo)
        {
            Scope = scope;
            _undo = undo;
            _redo = redo;
        }

        public UndoScope Scope { get; }
        public int Phase => 0;
        public long Bytes => 64;
        public void Undo() => _undo();
        public void Redo() => _redo();
    }

    // Selection before and after, as stable references (IUndoItemResolver).
    public sealed class SelectionUndoStep : IUndoStep
    {
        private readonly object[] _before;
        private readonly object[] _after;

        public SelectionUndoStep(object[] before, object[] after)
        {
            _before = before;
            _after = after;
        }

        public UndoScope Scope => UndoScope.Selection;
        public int Phase => 1;
        public long Bytes => 32 + (_before.Length + _after.Length) * 16;
        public void Undo() => Apply(_before);
        public void Redo() => Apply(_after);

        private static void Apply(object[] items)
        {
            IUndoItemResolver? resolver = Subsystem.Get<UndoSystem>()?.Resolver;
            Selection.Set(resolver is null ? items : items.Select(resolver.Resolve).OfType<object>().ToArray());
        }
    }

    // A source's state before and after (IUndoSource); Restore keeps the selection by stable references.
    public sealed class SnapshotUndoStep : IUndoStep
    {
        private readonly IUndoSource _source;

        public SnapshotUndoStep(IUndoSource source, UndoScope scope, string before, string after)
        {
            _source = source;
            Scope = scope;
            Before = before;
            After = after;
        }

        public UndoScope Scope { get; }
        public string Before { get; }
        public string After { get; }
        public int Phase => 0;
        public long Bytes => 64 + (Before.Length + After.Length) * 2L;
        public void Undo() => Restore(Before);
        public void Redo() => Restore(After);

        private void Restore(string state)
        {
            IUndoItemResolver? resolver = Subsystem.Get<UndoSystem>()?.Resolver;
            object[] kept = resolver is null ? Selection.Objects : Selection.Objects.Select(resolver.Stabilize).ToArray();
            _source.Restore(Scope, state);
            Selection.Set(resolver is null ? kept : kept.Select(resolver.Resolve).OfType<object>().ToArray());
        }
    }
}
