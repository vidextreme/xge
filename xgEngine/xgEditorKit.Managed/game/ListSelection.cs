// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // Which rows of a list are selected, by key: a click selects one, Ctrl+click adds or removes one, Shift+click selects
    // the range from the last row clicked without Shift. The primary row is the one a single-row view shows.
    public sealed class ListSelection
    {
        private readonly HashSet<string> _keys = new();
        private string? _anchor;

        // Null when nothing is selected.
        public string? Primary { get; private set; }
        public int Count => _keys.Count;

        public bool Contains(string key) => _keys.Contains(key);

        // order: every key, as the list shows them.
        public void Click(string key, bool toggle, bool range, IReadOnlyList<string> order)
        {
            if (range && _anchor is not null && IndexOf(order, _anchor) is >= 0 and int from && IndexOf(order, key) is >= 0 and int to)
            {
                _keys.Clear();
                for (int i = Math.Min(from, to); i <= Math.Max(from, to); i++)
                    _keys.Add(order[i]);
                Primary = key;
                return;
            }
            if (!toggle)
            {
                Only(key);
                return;
            }
            _anchor = key;
            if (_keys.Add(key))
                Primary = key;
            else if (_keys.Count > 1)
            {
                _keys.Remove(key);
                if (Primary == key)
                    Primary = order.LastOrDefault(_keys.Contains);
            }
        }

        public void Only(string key)
        {
            _keys.Clear();
            _keys.Add(key);
            Primary = _anchor = key;
        }

        public void Set(IEnumerable<string> keys)
        {
            _keys.Clear();
            Primary = null;
            foreach (string key in keys)
            {
                _keys.Add(key);
                Primary = _anchor = key;
            }
        }

        // Drops the rows that are gone. With none left, fallback is selected.
        public void Keep(IReadOnlyList<string> order, string fallback)
        {
            _keys.RemoveWhere(k => !order.Contains(k));
            if (_keys.Count == 0)
                Only(fallback);
            else if (Primary is null || !_keys.Contains(Primary))
                Primary = order.Last(_keys.Contains);
        }

        private static int IndexOf(IReadOnlyList<string> order, string key)
        {
            for (int i = 0; i < order.Count; i++)
                if (order[i] == key)
                    return i;
            return -1;
        }
    }
}
