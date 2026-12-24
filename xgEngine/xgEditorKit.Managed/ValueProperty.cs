// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Reflection;

namespace xg.editor
{
    // A value that isn't a field of anything, for EditorGUI.PropertyField: a Step's parameter, a Blackboard entry.
    public sealed class ValueHolder
    {
        public object? Value;
    }

    // Draws a ValueHolder with the drawers fields have. name tells it from other values drawn in the same place, live is
    // the value's type, and attributes the parameter or field that carries [Range], [Tooltip] and the like.
    public static class ValueProperty
    {
        public static SerializedProperty Create(ValueHolder holder, string name, Type live, ICustomAttributeProvider? attributes = null)
        {
            ICustomAttributeProvider? own = attributes is null ? null : ToEditor(attributes);
            return new SerializedProperty(holder, Array.Empty<object>(), [new ValueField(name, live, own)], [new ValueField(name, TypeBridge.ToEditor(live), own)]);
        }

        private static ICustomAttributeProvider ToEditor(ICustomAttributeProvider provider)
        {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            switch (provider)
            {
                case FieldInfo { DeclaringType: { } owner } field:
                    return TypeBridge.ToEditor(owner).GetField(field.Name, flags) ?? field;
                case ParameterInfo { Member: MethodInfo { DeclaringType: { } owner } method } parameter:
                    foreach (MethodInfo candidate in TypeBridge.ToEditor(owner).GetMethods(flags))
                        if (candidate.Name == method.Name && candidate.GetParameters() is { } parameters && parameters.Length == method.GetParameters().Length)
                            return parameters[parameter.Position];
                    return parameter;
                default:
                    return provider;
            }
        }

        private sealed class ValueField : FieldInfo
        {
            private readonly ICustomAttributeProvider? _attributes;

            public ValueField(string name, Type type, ICustomAttributeProvider? attributes)
            {
                Name = name;
                FieldType = type;
                _attributes = attributes;
            }

            public override string Name { get; }
            public override Type FieldType { get; }
            public override Type DeclaringType => typeof(ValueHolder);
            public override Type ReflectedType => typeof(ValueHolder);
            public override FieldAttributes Attributes => FieldAttributes.Public;
            public override RuntimeFieldHandle FieldHandle => throw new NotSupportedException();
            public override object? GetValue(object? obj) => (obj as ValueHolder)?.Value;

            public override void SetValue(object? obj, object? value, BindingFlags invokeAttr, Binder? binder, CultureInfo? culture)
            {
                if (obj is ValueHolder holder)
                    holder.Value = value;
            }

            public override object[] GetCustomAttributes(bool inherit) => _attributes?.GetCustomAttributes(inherit) ?? Array.Empty<object>();

            public override object[] GetCustomAttributes(Type attributeType, bool inherit)
            {
                object[] found = GetCustomAttributes(inherit).Where(attributeType.IsInstanceOfType).ToArray();
                object[] typed = (object[])Array.CreateInstance(attributeType, found.Length);
                found.CopyTo(typed, 0);
                return typed;
            }

            public override bool IsDefined(Type attributeType, bool inherit) => GetCustomAttributes(inherit).Any(attributeType.IsInstanceOfType);
        }
    }
}
