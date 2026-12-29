// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Something edited in the editor before (or without) being saved, whose whole state undo can put back. Register it with
    // UndoDrafts.Add and every edit becomes an entry in the History panel, wherever it was made. Asset drivers, unsaved
    // drafts and Project Settings pages are one by type and are registered with their own lists.
    public interface IUndoDraft
    {
        // What an entry names ("Set Friction of Ice").
        string UndoName { get; }

        // The word before the name in the History panel's Scope column.
        string UndoKind => "Asset";

        // The state as text: equal states must give equal texts. Null while it can't be edited (unreadable, read-only).
        // Asked several times a second, so cache a slow one by the draft's version.
        string? CaptureUndo();

        void RestoreUndo(string state);

        // A Title Case label for a change, or null for the one UndoLabels makes from the JSON of both states.
        string? DescribeUndo(string before, string after) => null;
    }

    // The drafts that are open. Main thread only.
    public static class UndoDrafts
    {
        internal sealed class Record
        {
            public required string Key;
            // Goes up with every Settle; State is the one it left.
            public int Settled;
            public string? State;
        }

        private static readonly List<WeakReference<IUndoDraft>> _drafts = new();
        private static readonly ConditionalWeakTable<IUndoDraft, Record> _records = new();
        private static int _next;

        public static IReadOnlyList<IUndoDraft> All
        {
            get
            {
                List<IUndoDraft> open = new();
                _drafts.RemoveAll(reference =>
                {
                    if (!reference.TryGetTarget(out IUndoDraft? draft))
                        return true;
                    open.Add(draft);
                    return false;
                });
                return open;
            }
        }

        // Add it once it is loaded: its state now is what the first edit is compared with.
        public static void Add(IUndoDraft draft)
        {
            if (Contains(draft))
                return;
            _drafts.Add(new WeakReference<IUndoDraft>(draft));
            Settle(draft);
        }

        // Its entries are dropped, because nothing is left to restore.
        public static void Remove(IUndoDraft draft) =>
            _drafts.RemoveAll(r => !r.TryGetTarget(out IUndoDraft? open) || ReferenceEquals(open, draft));

        // Takes the draft's state as it is now for known. Call it after the draft changed without the user editing it: a
        // reload, or a file changed outside the editor. Such a change makes no entry.
        public static void Settle(IUndoDraft draft)
        {
            if (!Contains(draft))
                return;
            Record record = RecordOf(draft);
            record.State = Capture(draft);
            record.Settled++;
        }

        public static UndoScope ScopeOf(IUndoDraft draft) => new(UndoScopeKind.Asset, RecordOf(draft).Key, $"{draft.UndoKind}: {draft.UndoName}");

        internal static Record RecordOf(IUndoDraft draft) => _records.GetValue(draft, _ => new Record { Key = $"draft#{++_next}" });

        internal static string? Capture(IUndoDraft draft)
        {
            try
            {
                return draft.CaptureUndo();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Undo] Could not read the state of {draft.UndoName}: {e.Message}");
                return null;
            }
        }

        private static bool Contains(IUndoDraft draft) => _drafts.Exists(r => r.TryGetTarget(out IUndoDraft? open) && ReferenceEquals(open, draft));
    }

    // Every draft of UndoDrafts, or those the filter lets through (an undo system for some editors only).
    public sealed class UndoDraftSource : IUndoSource
    {
        private readonly Func<IUndoDraft, bool>? _filter;
        private readonly Dictionary<string, int> _settled = new();

        public UndoDraftSource(Func<IUndoDraft, bool>? filter = null) => _filter = filter;

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            foreach (IUndoDraft draft in UndoDrafts.All)
                if ((_filter is null || _filter(draft)) && UndoDrafts.Capture(draft) is { } state)
                    states.Add((UndoDrafts.ScopeOf(draft), state));
        }

        public bool IsBusy(UndoScope scope) => false;

        public string? TakeSettled(UndoScope scope)
        {
            if (Find(scope) is not { } draft)
                return null;
            UndoDrafts.Record record = UndoDrafts.RecordOf(draft);
            if (_settled.GetValueOrDefault(scope.Key) == record.Settled)
                return null;
            _settled[scope.Key] = record.Settled;
            return record.State;
        }

        public void Restore(UndoScope scope, string state) => Find(scope)?.RestoreUndo(state);

        public string Describe(UndoScope scope, string before, string after)
        {
            if (Find(scope) is not { } draft)
                return $"Edit {scope.Display}";
            return draft.DescribeUndo(before, after) ?? UndoLabels.Describe(draft.UndoName, before, after);
        }

        private static IUndoDraft? Find(UndoScope scope)
        {
            foreach (IUndoDraft draft in UndoDrafts.All)
                if (UndoDrafts.RecordOf(draft).Key == scope.Key)
                    return draft;
            return null;
        }
    }

    // Labels for changes of states written as JSON.
    public static class UndoLabels
    {
        // The members a draft's state keeps next to its values (UndoState).
        public const string ContentKey = "content";
        public const string TagsKey = "tags";

        public static string Describe(string name, string before, string after)
        {
            try
            {
                return Describe(name, JsonNode.Parse(before) as JsonObject, JsonNode.Parse(after) as JsonObject);
            }
            catch (System.Text.Json.JsonException)
            {
                return $"Edit {name}";
            }
        }

        public static string Describe(string name, JsonObject? before, JsonObject? after)
        {
            if (before is null || after is null)
                return $"Edit {name}";
            if (before.ContainsKey(ContentKey) && after.ContainsKey(ContentKey))
            {
                if (JsonNode.DeepEquals(before[ContentKey], after[ContentKey]))
                    return DescribeTags(name, before[TagsKey] as JsonObject, after[TagsKey] as JsonObject);
                before = before[ContentKey] as JsonObject;
                after = after[ContentKey] as JsonObject;
                if (before is null || after is null)
                    return $"Edit {name}";
            }
            List<string> changed = new();
            Compare(before, after, string.Empty, changed);
            string[] keys = changed.Where(k => k.Length > 0).Distinct().ToArray();
            return keys.Length switch
            {
                0 => $"Edit {name}",
                1 => $"Set {Title(keys[0])} of {name}",
                _ => $"Edit {keys.Length} Properties of {name}",
            };
        }

        // "maxVoices" and "max_voices" as "Max Voices".
        public static string Title(string key)
        {
            StringBuilder text = new();
            for (int i = 0; i < key.Length; i++)
            {
                char c = key[i];
                if (c is '_' or '-')
                {
                    text.Append(' ');
                    continue;
                }
                bool starts = text.Length == 0 || text[^1] == ' ';
                if (!starts && char.IsUpper(c) && !char.IsUpper(key[i - 1]))
                {
                    text.Append(' ');
                    starts = true;
                }
                text.Append(starts ? char.ToUpperInvariant(c) : c);
            }
            return text.ToString();
        }

        private static string DescribeTags(string name, JsonObject? before, JsonObject? after)
        {
            string[] was = TagsOf(before), now = TagsOf(after);
            string[] added = now.Except(was).ToArray(), removed = was.Except(now).ToArray();
            return added.Length == 1 && removed.Length == 0 ? $"Add Tag {added[0]} to {name}"
                : removed.Length == 1 && added.Length == 0 ? $"Remove Tag {removed[0]} from {name}"
                : $"Edit Tags of {name}";
        }

        private static string[] TagsOf(JsonObject? tags) =>
            tags?.SelectMany(p => (p.Value as JsonArray ?? new JsonArray()).Select(t => t?.ToString() ?? string.Empty)).ToArray() ?? Array.Empty<string>();

        // Adds the name of every value that differs; a list with another number of items counts as one.
        private static void Compare(JsonNode? a, JsonNode? b, string key, List<string> changed)
        {
            if (JsonNode.DeepEquals(a, b))
                return;
            if (a is JsonObject x && b is JsonObject y)
            {
                foreach (string member in x.Select(p => p.Key).Union(y.Select(p => p.Key)).ToArray())
                    Compare(x[member], y[member], member, changed);
            }
            else if (a is JsonArray u && b is JsonArray v && u.Count == v.Count && u.All(n => n is JsonObject))
            {
                for (int i = 0; i < u.Count; i++)
                    Compare(u[i], v[i], key, changed);
            }
            else
            {
                changed.Add(key);
            }
        }
    }
}
