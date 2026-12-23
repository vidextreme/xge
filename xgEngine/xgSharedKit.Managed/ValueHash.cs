// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace xg
{
    // 64-bit hashes of live values, for noticing that something changed without capturing it. They cover every value
    // ReloadState.CaptureFields writes, and may also change when nothing it writes did (padding, hidden struct fields).
    // They're only comparable within one run.
    public static class ValueHash
    {
        public const ulong Seed = 0xCBF29CE484222325;

        // Each step is reversible for a given value, so two inputs that differ in one value never collide.
        public static ulong Add(ulong hash, ulong value)
        {
            hash = System.Numerics.BitOperations.RotateLeft(hash ^ value, 29) * 0x9E3779B97F4A7C15;
            return hash ^ (hash >> 32);
        }

        public static ulong Add(ulong hash, string? text) =>
            text is null ? Add(hash, ulong.MaxValue) : Add(Add(hash, (ulong)text.Length), MemoryMarshal.AsBytes(text.AsSpan()));

        public static ulong Add<T>(ulong hash, in T value) where T : unmanaged =>
            Add(hash, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in value)));

        public static ulong Add(ulong hash, ReadOnlySpan<byte> bytes)
        {
            ReadOnlySpan<ulong> words = MemoryMarshal.Cast<byte, ulong>(bytes);
            foreach (ulong word in words)
                hash = Add(hash, word);
            ulong rest = 0;
            foreach (byte tail in bytes[(words.Length * sizeof(ulong))..])
                rest = (rest << 8) | tail;
            return (bytes.Length & 7) != 0 ? Add(hash, rest) : hash;
        }

        // The Inspector-visible fields of a component or a boxed data element.
        public static ulong AddFields(ulong hash, object target)
        {
            Plan plan = _plans.GetValue(target.GetType(), static type => new Plan(type));
            if (plan.Whole is not null)
                return plan.Whole.Add(hash, target);
            for (int i = 0; i < plan.Fields.Length; i++)
            {
                object? value = plan.Fields[i].GetValue(target);
                if (value is null)
                    hash = Add(hash, (string?)null);
                else if (value is string text)
                    hash = Add(hash, text);
                else if (plan.Raw[i] is { } raw)
                    hash = raw.Add(hash, value);
                else
                    hash = Add(hash, ReloadState.WriteValue(value, plan.Fields[i].FieldType, 0)?.ToJsonString());
            }
            return hash;
        }

        private static readonly ConditionalWeakTable<Type, Plan> _plans = new();

        private sealed class Plan
        {
            public readonly RawValue? Whole;
            public readonly FieldInfo[] Fields;
            public readonly RawValue?[] Raw;

            public Plan(Type type)
            {
                Whole = RawValue.Of(type);
                Fields = Whole is null ? ReloadState.Visible(type) : [];
                Raw = Fields.Select(field => RawValue.Of(field.FieldType)).ToArray();
            }
        }

        // Hashes a boxed struct's bytes; only for types without references.
        private abstract class RawValue
        {
            protected abstract bool HasReferences { get; }

            public abstract ulong Add(ulong hash, object boxed);

            public static RawValue? Of(Type type)
            {
                if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
                    return null;
                RawValue raw = (RawValue)Activator.CreateInstance(typeof(RawValue<>).MakeGenericType(type))!;
                return raw.HasReferences ? null : raw;
            }
        }

        private sealed class RawValue<T> : RawValue where T : struct
        {
            protected override bool HasReferences => RuntimeHelpers.IsReferenceOrContainsReferences<T>();

            public override ulong Add(ulong hash, object boxed) =>
                ValueHash.Add(hash, MemoryMarshal.AsBytes(new ReadOnlySpan<T>(in Unsafe.Unbox<T>(boxed))));
        }
    }
}
