// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;

namespace xg.editor
{
    // Info Cards for the values of an enum, shown beside the open list of every field of that type (EnumDrawer).
    public static class EnumCards
    {
        private static readonly Dictionary<Type, Func<int, InfoCard?>> _cards = new();

        // Values without a card show none.
        public static void Set<T>(IReadOnlyDictionary<T, InfoCard> cards) where T : struct, Enum
        {
            T[] values = Enum.GetValues<T>();
            _cards[typeof(T)] = index => index >= 0 && index < values.Length ? cards.GetValueOrDefault(values[index]) : null;
        }

        public static Func<int, InfoCard?>? Of(Type type) => _cards.GetValueOrDefault(type);
    }
}
