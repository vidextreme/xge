// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;

namespace xg
{
    internal static class MemberOrder
    {
        // Members of one kind in the order they're declared. NativeAOT has no metadata tokens to sort by; its reflection
        // already returns members in that order.
        public static IEnumerable<T> InDeclarationOrder<T>(this IEnumerable<T> members) where T : MemberInfo =>
            members.OrderBy(m => m.HasMetadataToken() ? m.MetadataToken : 0);
    }
}
