// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using xg.math;

namespace xg.ui
{
    // "Player > Health.Fraction": a slot, a component of its actor and members of it. For an item: "Item > Name".
    public sealed class UIPath
    {
        public string Slot { get; private init; } = string.Empty;
        public string[] Members { get; private init; } = Array.Empty<string>();

        public static bool TryParse(string? text, [NotNullWhen(true)] out UIPath? path)
        {
            path = null;
            int mark = text?.IndexOf('>') ?? -1;
            if (mark <= 0)
                return false;
            string[] members = text![(mark + 1)..].Split('.', StringSplitOptions.TrimEntries);
            string slot = text[..mark].Trim();
            if (slot.Length == 0 || members.Any(m => m.Length == 0))
                return false;
            path = new UIPath { Slot = slot, Members = members };
            return true;
        }

        public UIPath WithSlot(string slot) => new() { Slot = slot, Members = Members };
        public override string ToString() => $"{Slot} > {string.Join('.', Members)}";
    }

    // "signal:Play": an event that sends a signal to the document's Choreo Graph instead of calling a method.
    public static class UISignal
    {
        public const string Prefix = "signal:";
        // Sent when the document is asked to close. It stays until the flows this starts are over.
        public const string Closing = "Closing";
        // Sent when Back is pressed.
        public const string Back = "Back";

        public static bool TryParse(string? target, [NotNullWhen(true)] out string? signal)
        {
            signal = target?.StartsWith(Prefix, StringComparison.Ordinal) == true ? target[Prefix.Length..].Trim() : null;
            return signal is { Length: > 0 };
        }

        public static string Write(string signal) => Prefix + signal;
    }

    // A text with values in it: "Gold: {Player > Wallet.Gold:0}". "{{" is a brace.
    public sealed class UITemplate
    {
        public readonly record struct Part(string Text, UIPath? Path, string Format);

        public IReadOnlyList<Part> Parts { get; private init; } = Array.Empty<Part>();
        public bool HasValues => Parts.Any(p => p.Path is not null);
        // Braces doubled for the reader only.
        public string Plain => string.Concat(Parts.Select(p => p.Path is null ? p.Text : "{" + p.Path + "}"));

        public static UITemplate Parse(string text)
        {
            List<Part> parts = new();
            StringBuilder plain = new();
            for (int i = 0; i < text.Length; i++)
            {
                if ((text[i] == '{' || text[i] == '}') && i + 1 < text.Length && text[i + 1] == text[i])
                {
                    plain.Append(text[i++]);
                    continue;
                }
                int end = text[i] == '{' ? text.IndexOf('}', i) : -1;
                if (end > 0)
                {
                    string inside = text[(i + 1)..end];
                    int colon = inside.IndexOf(':');
                    if (UIPath.TryParse(colon < 0 ? inside : inside[..colon], out UIPath? path))
                    {
                        if (plain.Length > 0)
                            parts.Add(new Part(plain.ToString(), null, string.Empty));
                        plain.Clear();
                        parts.Add(new Part(string.Empty, path, colon < 0 ? string.Empty : inside[(colon + 1)..]));
                        i = end;
                        continue;
                    }
                }
                plain.Append(text[i]);
            }
            if (plain.Length > 0 || parts.Count == 0)
                parts.Add(new Part(plain.ToString(), null, string.Empty));
            return new UITemplate { Parts = parts };
        }

        // The text with the slot renamed wherever it is read.
        public static string RenameSlot(string text, string from, string to)
        {
            StringBuilder result = new();
            int at = 0;
            while (at < text.Length)
            {
                int start = text.IndexOf('{', at);
                if (start < 0)
                    break;
                if (start + 1 < text.Length && text[start + 1] == '{')
                {
                    result.Append(text, at, start + 2 - at);
                    at = start + 2;
                    continue;
                }
                int end = text.IndexOf('}', start);
                if (end < 0)
                    break;
                result.Append(text, at, start + 1 - at);
                string inside = text[(start + 1)..end];
                int mark = inside.IndexOf('>');
                result.Append(mark > 0 && inside[..mark].Trim() == from ? $"{to} {inside[mark..]}" : inside).Append('}');
                at = end + 1;
            }
            return result.Append(text, at, text.Length - at).ToString();
        }
    }

    // Fills a slot of a preview with values read elsewhere: the designer shows a scene's actor, whose scripts are loaded apart.
    public sealed class UIPreviewSource(Func<UIPath, object?> read)
    {
        public object? Read(UIPath path) => read(path);
    }

    // Reads, writes and calls members of the game's objects by name.
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "Project scripts and the kit are kept whole (xge.Player.targets).")]
    public static class UIMembers
    {
        private const BindingFlags Public = BindingFlags.Public | BindingFlags.Instance;

        private static readonly Dictionary<(Type, string), MemberInfo?> _members = new();

        internal static void Clear() => _members.Clear();

        public static MemberInfo? Find(Type type, string name)
        {
            if (_members.TryGetValue((type, name), out MemberInfo? known))
                return known;
            MemberInfo? member = type.GetField(name, Public);
            if (member is null)
                for (Type? at = type; at is not null && member is null; at = at.BaseType)
                    member = Array.Find(at.GetProperties(Public | BindingFlags.DeclaredOnly), p => p.Name == name && p.CanRead && p.GetIndexParameters().Length == 0);
            return _members[(type, name)] = member;
        }

        public static Type TypeOf(MemberInfo member)
        {
            Type type = member is FieldInfo field ? field.FieldType : ((PropertyInfo)member).PropertyType;
            return type.IsByRef ? type.GetElementType()! : type;
        }

        private static object? Read(MemberInfo member, object holder) => member is FieldInfo field ? field.GetValue(holder) : ((PropertyInfo)member).GetValue(holder);

        public static bool CanWrite(MemberInfo member) => member is FieldInfo { IsInitOnly: false, IsLiteral: false }
            || member is PropertyInfo property && (property.SetMethod is { IsPublic: true } || property.PropertyType.IsByRef);

        // The component a path starts at, or the item itself. used says how many members named it.
        private static object? Start(object? filler, UIPath path, out int used)
        {
            used = 0;
            if (filler is Component component && component.IsAttached)
                filler = component.Actor;
            if (filler is not Actor actor)
                return filler;
            if (!actor.IsValid || path.Members.Length == 0)
                return null;
            used = 1;
            string name = path.Members[0];
            if (name == nameof(Actor))
                return actor;
            foreach (object candidate in actor.Components)
                for (Type? type = candidate.GetType(); type is not null && type != typeof(object); type = type.BaseType)
                    if (type.Name == name || type.FullName == name)
                        return candidate;
            return name == nameof(Transform) ? actor.Transform : null;
        }

        public static bool TryRead(object? filler, UIPath path, out object? value)
        {
            if (filler is UIPreviewSource source)
            {
                value = source.Read(path);
                return value is not null;
            }
            value = Start(filler, path, out int used);
            for (int i = used; i < path.Members.Length; i++)
            {
                if (value is null || Find(value.GetType(), path.Members[i]) is not { } member)
                {
                    value = null;
                    return false;
                }
                value = Read(member, value);
            }
            return value is not null;
        }

        public static bool TryWrite(object? filler, UIPath path, object value)
        {
            object? holder = Start(filler, path, out int used);
            return holder is not null && used < path.Members.Length && Write(ref holder, path.Members, used, value);
        }

        private static bool Write(ref object holder, string[] members, int index, object value)
        {
            if (Find(holder.GetType(), members[index]) is not { } member || !CanWrite(member))
                return false;
            object? written;
            if (index == members.Length - 1)
            {
                if (!TryConvert(value, TypeOf(member), out written))
                    return false;
            }
            else
            {
                written = Read(member, holder);
                if (written is null || !Write(ref written, members, index + 1, value))
                    return false;
                if (!TypeOf(member).IsValueType)
                    return true;
            }
            if (member is FieldInfo field)
                field.SetValue(holder, written);
            else if (member is PropertyInfo { SetMethod: not null } property)
                property.SetValue(holder, written);
            else
                return false;
            return true;
        }

        private static bool TryConvert(object value, Type to, out object? converted)
        {
            converted = null;
            try
            {
                if (to.IsInstanceOfType(value))
                    converted = value;
                else if (to == typeof(bool))
                    converted = Convert.ToSingle(value, CultureInfo.InvariantCulture) != 0.0f;
                else if (to.IsEnum)
                    converted = value is string name ? Enum.Parse(to, name, true) : Enum.ToObject(to, Convert.ToInt64(value, CultureInfo.InvariantCulture));
                else if (value is float number && to.IsPrimitive && to != typeof(float) && to != typeof(double))
                    converted = Convert.ChangeType(MathF.Round(number), to, CultureInfo.InvariantCulture);
                else
                    converted = Convert.ChangeType(value, to, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException or ArgumentException)
            {
                return false;
            }
        }

        // Calls "Self > MainMenu.StartGame". Methods take nothing, the element, or the new value (float, bool, int, string).
        internal static bool TryCall(object? filler, UIPath path, UIElement element, object? value, out string? error)
        {
            error = null;
            object? holder = Start(filler, path, out int used);
            for (int i = used; i < path.Members.Length - 1 && holder is not null; i++)
                holder = Find(holder.GetType(), path.Members[i]) is { } member ? Read(member, holder) : null;
            if (holder is null || used >= path.Members.Length)
            {
                error = "nothing is there";
                return false;
            }
            if (Method(holder.GetType(), path.Members[^1], value?.GetType()) is not { } method)
            {
                error = $"{holder.GetType().Name} has no public method {path.Members[^1]} that fits";
                return false;
            }
            ParameterInfo[] parameters = method.GetParameters();
            object?[] arguments = new object?[parameters.Length];
            if (parameters.Length == 1 && parameters[0].ParameterType.IsAssignableFrom(element.GetType()))
                arguments[0] = element;
            else if (parameters.Length == 1 && (value is null || !TryConvert(value, parameters[0].ParameterType, out arguments[0])))
            {
                error = $"{path.Members[^1]} can't take the value";
                return false;
            }
            method.Invoke(holder, arguments);
            return true;
        }

        public static MethodInfo? Method(Type type, string name, Type? value) =>
            type.GetMethods(Public).Where(m => m.Name == name && !m.IsGenericMethod && Fits(m, value)).OrderByDescending(m => m.GetParameters().Length).FirstOrDefault();

        private static bool Fits(MethodInfo method, Type? value)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length == 0)
                return true;
            Type type = parameters[0].ParameterType;
            return parameters.Length == 1 && (typeof(UIElement).IsAssignableFrom(type) || value is not null && (type.IsPrimitive || type == typeof(string) || type.IsEnum));
        }

        // ------------------------------------------------------------
        // Values
        // ------------------------------------------------------------

        public static bool TryToValue(UIPropertyDef property, object? source, out UIValue value)
        {
            value = default;
            if (source is null)
                return false;
            switch (property.Kind)
            {
                case UIValueKind.Text:
                    value.Text = ToText(source, string.Empty);
                    return true;
                case UIValueKind.Image:
                case UIValueKind.Font:
                    value.Text = source.ToString() ?? string.Empty;
                    return true;
                case UIValueKind.Color:
                    if (source is Color color)
                        value = UIValue.Of(color.r, color.g, color.b, color.a);
                    else
                        return source is string text && UICatalog.TryColor(JsonValue.Create(text), out value);
                    return true;
                case UIValueKind.Bool:
                    value = UIValue.Of(Truth(source));
                    return true;
                case UIValueKind.Choice when source is string or Enum:
                    value.X = UICatalog.ChoiceOf(property, source.ToString()!);
                    return value.X >= 0.0f;
                default:
                    if (source is not IConvertible || source is string words && !float.TryParse(words, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                        return false;
                    value.X = Convert.ToSingle(source, CultureInfo.InvariantCulture);
                    return float.IsFinite(value.X);
            }
        }

        // Whether a value counts as on: not false, 0, empty or missing.
        public static bool Truth(object? value) => value switch
        {
            null => false,
            bool on => on,
            string text => text.Length > 0,
            ICollection list => list.Count > 0,
            IConvertible number => Convert.ToDouble(number, CultureInfo.InvariantCulture) != 0.0,
            _ => true,
        };

        public static string ToText(object? value, string format) => value switch
        {
            null => string.Empty,
            string text => text,
            float or double when format.Length == 0 => ((IFormattable)value).ToString("0.##", CultureInfo.InvariantCulture),
            IFormattable number => SafeFormat(number, format),
            _ => value.ToString() ?? string.Empty,
        };

        private static string SafeFormat(IFormattable value, string format)
        {
            try
            {
                return value.ToString(format.Length > 0 ? format : null, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return value.ToString(null, CultureInfo.InvariantCulture);
            }
        }

        // ------------------------------------------------------------
        // Checks
        // ------------------------------------------------------------

        // What a path gives when its slot holds slotType (null = unknown, so only checked as far as possible). error is null
        // when nothing is wrong with it.
        public static Type? Check(Type? slotType, bool item, UIPath path, bool method, Func<string, Type?> component, out string? error)
        {
            error = null;
            Type? at = slotType;
            int from = 0;
            if (!item)
            {
                at = path.Members[0] == nameof(Actor) ? typeof(Actor) : path.Members[0] == nameof(Transform) ? typeof(Transform) : component(path.Members[0]);
                if (at is null)
                {
                    error = $"there is no component {path.Members[0]}";
                    return null;
                }
                from = 1;
            }
            if (at is null)
                return null;
            int end = method ? path.Members.Length - 1 : path.Members.Length;
            for (int i = from; i < end; i++)
            {
                if (Find(at, path.Members[i]) is not { } member)
                {
                    error = $"{at.Name} has no public {path.Members[i]}";
                    return null;
                }
                at = TypeOf(member);
            }
            if (!method)
                return at;
            if (path.Members.Length <= from)
                error = "no method is named";
            else if (!at.GetMethods(Public).Any(m => m.Name == path.Members[^1]))
                error = $"{at.Name} has no public method {path.Members[^1]}";
            return at;
        }
    }
}
