// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Reflection;
using System.Text;
using xg.math;

namespace xg.editor
{
    // One field of a live object (a component), possibly inside nested structs. Reads and writes go to the live object,
    // and struct fields are written back up the path. FieldType and FieldInfo are the editor's copies, so drawers can
    // compare them with typeof(...) and cast attributes to their own types. With other targets (a multi-selection) the
    // value is Target's, MixedMask tells which parts differ, and writes go to every target.
    public sealed class SerializedProperty
    {
        private readonly object _target;
        private readonly object[] _others;
        private readonly FieldInfo[] _livePath;
        private readonly FieldInfo[] _editorPath;
        private List<SerializedProperty>? _children;

        internal SerializedProperty(object target, IReadOnlyList<object> others, FieldInfo[] livePath, FieldInfo[] editorPath)
        {
            _target = target;
            _others = others as object[] ?? others.ToArray();
            _livePath = livePath;
            _editorPath = editorPath;
            DisplayName = Nicify(Name);
        }

        public object Target => _target;
        // Every object this property edits: Target first.
        public IEnumerable<object> Targets => _others.Prepend(_target);
        public bool HasMultipleTargets => _others.Length > 0;

        // Which parts differ between the targets: bit i = element i of a vector or colour, bit 0 for anything else.
        public uint MixedMask
        {
            get
            {
                if (_others.Length == 0)
                    return 0;
                object? first = LiveValueOf(_target);
                float[]? elements = Elements(TypeBridge.Convert(first, FieldType));
                uint mask = 0;
                foreach (object other in _others)
                {
                    object? value = LiveValueOf(other);
                    if (elements is not null && Elements(TypeBridge.Convert(value, FieldType)) is float[] theirs && theirs.Length == elements.Length)
                    {
                        for (int i = 0; i < elements.Length; i++)
                            if (!elements[i].Equals(theirs[i]))
                                mask |= 1u << i;
                    }
                    else if (!SameValue(first, value))
                        mask |= 1;
                }
                return mask;
            }
        }

        public bool HasMixedValue => MixedMask != 0;

        private static float[]? Elements(object? value) => value switch
        {
            Vector2 v => [v.x, v.y],
            Vector3 v => [v.x, v.y, v.z],
            Vector4 v => [v.x, v.y, v.z, v.w],
            Color c => [c.r, c.g, c.b, c.a],
            _ => null,
        };

        private static bool SameValue(object? a, object? b)
        {
            if (a is null || b is null)
                return a is null && b is null;
            if (SerializedValues.Is(a.GetType()) && SerializedValues.Is(b.GetType()))
                return SerializedValues.Write(a)?.ToJsonString() == SerializedValues.Write(b)?.ToJsonString();
            return a.Equals(b);
        }

        // Writes the given elements (bit i of mask = element i) of a vector or colour field into every target, keeping
        // each target's other elements.
        public void SetElements(ReadOnlySpan<float> values, uint mask)
        {
            foreach (object target in Targets)
            {
                object? current = TypeBridge.Convert(LiveValueOf(target), FieldType);
                if (Elements(current) is not float[] elements)
                    continue;
                for (int i = 0; i < elements.Length && i < values.Length; i++)
                    if ((mask & (1u << i)) != 0)
                        elements[i] = values[i];
                object? updated = current switch
                {
                    Vector2 => new Vector2(elements[0], elements[1]),
                    Vector3 => new Vector3(elements[0], elements[1], elements[2]),
                    Vector4 => new Vector4(elements[0], elements[1], elements[2], elements[3]),
                    Color => new Color(elements[0], elements[1], elements[2], elements[3]),
                    _ => null,
                };
                if (updated is not null)
                    Write(target, 0, TypeBridge.Convert(updated, _livePath[^1].FieldType));
            }
        }
        public FieldInfo FieldInfo => _editorPath[^1];
        public Type FieldType => TypeBridge.ToEditor(FieldInfo.FieldType);
        // The field's type in the target's own load context.
        public Type LiveFieldType => _livePath[^1].FieldType;
        public string Name => FieldInfo.Name;
        public string DisplayName { get; }
        public string PropertyPath => string.Join(".", _editorPath.Select(f => f.Name));
        public int Depth => _editorPath.Length - 1;

        // The value converted to the editor's copy of FieldType.
        public object? Value
        {
            get => TypeBridge.Convert(LiveValue, FieldType);
            set
            {
                Type liveType = _livePath[^1].FieldType;
                object? live = TypeBridge.Convert(value, liveType);
                Write(_target, 0, live);
                foreach (object other in _others)
                    Write(other, 0, live is not null && SerializedValues.Is(live.GetType()) ? SerializedValues.Copy(live, liveType) : TypeBridge.Convert(value, liveType));
            }
        }

        public float FloatValue { get => System.Convert.ToSingle(LiveValue); set => Value = value; }
        public int IntValue { get => System.Convert.ToInt32(LiveValue); set => Value = value; }
        public bool BoolValue { get => LiveValue is true; set => Value = value; }
        public string StringValue { get => LiveValue as string ?? string.Empty; set => Value = value; }
        public Vector2 Vector2Value { get => Value is Vector2 v ? v : default; set => Value = value; }
        public Vector3 Vector3Value { get => Value is Vector3 v ? v : default; set => Value = value; }

        // Enum fields: the value's index in EnumNames (-1 when the value is not a named constant).
        public string[] EnumNames => FieldType.IsEnum ? Enum.GetNames(FieldType) : Array.Empty<string>();
        public int EnumIndex
        {
            get => FieldType.IsEnum ? Array.IndexOf(Enum.GetValues(FieldType), Value) : -1;
            set
            {
                Array values = Enum.GetValues(FieldType);
                if (value >= 0 && value < values.Length)
                    Value = values.GetValue(value);
            }
        }

        // [Flags] enum fields: the bits set in every target, and those set in at least one.
        public (ulong All, ulong Any) FlagBits
        {
            get
            {
                ulong all = ulong.MaxValue;
                ulong any = 0;
                foreach (object target in Targets)
                {
                    ulong bits = BitsOf(LiveValueOf(target));
                    all &= bits;
                    any |= bits;
                }
                return (all, any);
            }
        }

        // Sets or clears bits of a [Flags] enum field in every target, keeping each target's other bits.
        public void SetFlagBits(ulong bits, bool on)
        {
            Type liveType = _livePath[^1].FieldType;
            foreach (object target in Targets)
            {
                ulong current = BitsOf(LiveValueOf(target));
                ulong next = on ? current | bits : current & ~bits;
                if (next != current)
                    Write(target, 0, Enum.ToObject(liveType, next));
            }
        }

        // An enum value's bits, without the sign extension of negative values; 0 for anything else.
        internal static ulong BitsOf(object? value)
        {
            if (value is not Enum constant)
                return 0;
            return constant.GetTypeCode() switch
            {
                TypeCode.SByte => (byte)System.Convert.ToSByte(constant),
                TypeCode.Int16 => (ushort)System.Convert.ToInt16(constant),
                TypeCode.Int32 => (uint)System.Convert.ToInt32(constant),
                TypeCode.Int64 => (ulong)System.Convert.ToInt64(constant),
                _ => System.Convert.ToUInt64(constant),
            };
        }

        // Visible fields of a nested struct field.
        public IReadOnlyList<SerializedProperty> Children
        {
            get
            {
                if (_children is null)
                {
                    _children = new List<SerializedProperty>();
                    Type liveType = _livePath[^1].FieldType;
                    if (liveType.IsValueType && !liveType.IsPrimitive && !liveType.IsEnum)
                        foreach ((FieldInfo live, FieldInfo editor) in SerializedObject.VisibleFields(liveType))
                            _children.Add(new SerializedProperty(_target, _others, [.. _livePath, live], [.. _editorPath, editor]));
                }
                return _children;
            }
        }

        public bool HasChildren => Children.Count > 0;

        // Another field of the object or struct that holds this one; null when it has none by that name.
        public SerializedProperty? Sibling(string name)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type liveOwner = _livePath.Length > 1 ? _livePath[^2].FieldType : _target.GetType();
            Type editorOwner = _editorPath.Length > 1 ? _editorPath[^2].FieldType : TypeBridge.ToEditor(_target.GetType());
            if (liveOwner.GetField(name, flags) is not FieldInfo live || editorOwner.GetField(name, flags) is not FieldInfo editor)
                return null;
            return new SerializedProperty(_target, _others, [.. _livePath[..^1], live], [.. _editorPath[..^1], editor]);
        }

        // False while its [ShowIf] doesn't hold for every target.
        public bool IsShown
        {
            get
            {
                if (GetAttribute<ShowIfAttribute>() is not { } rule || Sibling(rule.Field) is not { } other)
                    return true;
                return !other.HasMixedValue && rule.Values.Any(value => Equals(value, other.Value));
            }
        }

        public T? GetAttribute<T>() where T : Attribute => FieldInfo.GetCustomAttribute<T>();

        private object? LiveValue => LiveValueOf(_target);

        private object? LiveValueOf(object target)
        {
            object? current = target;
            foreach (FieldInfo step in _livePath)
            {
                if (current is null)
                    return null;
                if (!step.DeclaringType!.IsInstanceOfType(current))
                    return null;
                current = step.GetValue(current);
            }
            return current;
        }

        private object Write(object container, int depth, object? value)
        {
            FieldInfo field = _livePath[depth];
            if (!field.DeclaringType!.IsInstanceOfType(container))
                return container;
            if (depth == _livePath.Length - 1)
            {
                field.SetValue(container, value);
                return container;
            }
            object? child = field.GetValue(container);
            if (child is null)
                return container;
            field.SetValue(container, Write(child, depth + 1, value));
            return container;
        }

        // The names as shown: "CubeMap" -> "Cube Map".
        public string[] EnumLabels => EnumNames.Select(Nicify).ToArray();

        // "_moveSpeed" / "moveSpeed" / "MoveSpeed" -> "Move Speed".
        public static string Nicify(string name)
        {
            string trimmed = name.TrimStart('_');
            if (trimmed.Length > 2 && trimmed[0] == 'm' && trimmed[1] == '_')
                trimmed = trimmed[2..];
            StringBuilder builder = new(trimmed.Length + 4);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                if (i == 0)
                    builder.Append(char.ToUpperInvariant(c));
                else if (char.IsUpper(c) && !char.IsUpper(trimmed[i - 1]))
                    builder.Append(' ').Append(c);
                else
                    builder.Append(c);
            }
            return builder.ToString();
        }
    }
}
