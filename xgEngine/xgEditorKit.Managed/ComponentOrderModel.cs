// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // The display order of an actor's components, as pure list logic: items with a stored id come in the stored order,
    // items without one follow in their live order, and a pinned first item (Transform) never moves.
    public static class ComponentOrderModel
    {
        public static void Sort<T>(List<T> items, Func<T, string?> idOf, IReadOnlyList<string> order)
        {
            if (order.Count == 0 || items.Count < 2)
                return;
            Dictionary<string, int> rank = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++)
                rank.TryAdd(order[i], i);
            List<T> sorted = items
                .Select((item, index) => (Item: item, Index: index, Rank: idOf(item) is string id && rank.TryGetValue(id, out int r) ? r : int.MaxValue))
                .OrderBy(k => k.Rank).ThenBy(k => k.Index)
                .Select(k => k.Item).ToList();
            items.Clear();
            items.AddRange(sorted);
        }

        // The lowest index an item can move to.
        public static int First(bool pinnedFirst) => pinnedFirst ? 1 : 0;

        public static bool CanMove(int count, int from, bool pinnedFirst) => from >= First(pinnedFirst) && from < count && count - First(pinnedFirst) > 1;

        // Moves items[from] so it ends at index `to` (clamped below a pinned first item). False when nothing changes.
        public static bool Move<T>(List<T> items, int from, int to, bool pinnedFirst)
        {
            if (!CanMove(items.Count, from, pinnedFirst))
                return false;
            to = Math.Clamp(to, First(pinnedFirst), items.Count - 1);
            if (to == from)
                return false;
            T item = items[from];
            items.RemoveAt(from);
            items.Insert(to, item);
            return true;
        }
    }
}
