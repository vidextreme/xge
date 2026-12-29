// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;

namespace xg.editor
{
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
