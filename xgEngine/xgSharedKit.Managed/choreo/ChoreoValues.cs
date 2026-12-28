// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using xg.math;

namespace xg
{
    // The types a Blackboard entry can have, and named values laid over each other: each layer holds only what differs,
    // and the topmost layer that has a value wins.
    public static class ChoreoValues
    {
        public const string YesNo = "Yes/No";
        public const string Number = "Number";
        public const string WholeNumber = "Whole Number";
        public const string Text = "Text";
        public const string Color = "Color";

        private static readonly (string Name, Type Type)[] _types =
        {
            (YesNo, typeof(bool)),
            (Number, typeof(float)),
            (WholeNumber, typeof(int)),
            (Text, typeof(string)),
            ("Vector2", typeof(Vector2)),
            ("Vector3", typeof(Vector3)),
            ("Vector4", typeof(Vector4)),
            (Color, typeof(math.Color)),
            ("Asset", typeof(AssetReference)),
            ("Prefab", typeof(PrefabRef)),
        };

        public static IEnumerable<string> TypeNames => _types.Select(t => t.Name);

        // The .NET type behind a name; an enum is named by its key ("Full.Name, Assembly"). Null when it is gone.
        public static Type? TypeOf(string name)
        {
            foreach ((string known, Type type) in _types)
                if (known == name)
                    return type;
            return ActorRegistry.FindOwnType(name, false) is { IsEnum: true } found ? found : null;
        }

        public static string NameOf(Type type)
        {
            foreach ((string name, Type known) in _types)
                if (known == type || known.FullName == type.FullName)
                    return name;
            return $"{type.FullName}, {type.Assembly.GetName().Name}";
        }

        public static object? Default(Type type) => type == typeof(string) ? string.Empty : type.IsValueType || SerializedValues.Is(type) ? Activator.CreateInstance(type) : null;

        public static JsonNode? Write(object? value) => value is null ? null : ReloadState.WriteValue(value, value.GetType(), 0);

        // The value saved in node as type, or fallback when it can't be read.
        public static object? Read(JsonNode? node, Type type, object? fallback)
        {
            if (node is null)
                return fallback;
            try
            {
                return ReloadState.ReadValue(JsonNode.Parse(node.ToJsonString())!, type, fallback, 0);
            }
            catch (Exception e) when (e is FormatException or InvalidOperationException or InvalidCastException or OverflowException or ArgumentException)
            {
                return fallback;
            }
        }

        // The {type, value} form of a node's or Step asset's value.
        public static JsonObject WriteField(object? value, Type type) => new() { ["type"] = type.FullName, ["value"] = value is null ? null : ReloadState.WriteValue(value, type, 0) };

        public static object? ReadField(JsonNode? field, Type type, object? fallback) => Read((field as JsonObject)?["value"], type, fallback);

        // Converts a saved value to another entry type where that makes sense ("3" to 3, 2 to Yes), else that type's default.
        public static JsonNode? Convert(JsonNode? value, string from, string to)
        {
            if (from == to || TypeOf(to) is not { } target)
                return value?.DeepClone();
            object? source = TypeOf(from) is { } type ? Read(value, type, Default(type)) : null;
            object? result = Default(target);
            string? text = source switch
            {
                string s => s.Trim(),
                bool b => b ? "1" : "0",
                float f => f.ToString("R", CultureInfo.InvariantCulture),
                int i => i.ToString(CultureInfo.InvariantCulture),
                _ => null,
            };
            if (target == typeof(string))
                result = source switch
                {
                    bool b => b ? "Yes" : "No",
                    null => string.Empty,
                    _ => text ?? source.ToString() ?? string.Empty,
                };
            else if (text is not null)
            {
                bool isNumber = double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number);
                if (target == typeof(bool))
                    result = isNumber ? number != 0.0 : text.Equals("yes", StringComparison.OrdinalIgnoreCase) || text.Equals("true", StringComparison.OrdinalIgnoreCase);
                else if (target == typeof(float) && isNumber)
                    result = (float)number;
                else if (target == typeof(int) && isNumber)
                    result = (int)Math.Clamp(Math.Round(number), int.MinValue, int.MaxValue);
            }
            else
            {
                result = (source, target.Name) switch
                {
                    (Vector2 v, nameof(Vector3)) => new Vector3(v.x, v.y, 0.0f),
                    (Vector2 v, nameof(Vector4)) => new Vector4(v.x, v.y, 0.0f, 0.0f),
                    (Vector3 v, nameof(Vector2)) => new Vector2(v.x, v.y),
                    (Vector3 v, nameof(Vector4)) => new Vector4(v.x, v.y, v.z, 0.0f),
                    (Vector3 v, nameof(math.Color)) => new math.Color(v.x, v.y, v.z, 1.0f),
                    (Vector4 v, nameof(Vector2)) => new Vector2(v.x, v.y),
                    (Vector4 v, nameof(Vector3)) => new Vector3(v.x, v.y, v.z),
                    (Vector4 v, nameof(math.Color)) => new math.Color(v.x, v.y, v.z, v.w),
                    (math.Color c, nameof(Vector3)) => new Vector3(c.r, c.g, c.b),
                    (math.Color c, nameof(Vector4)) => new Vector4(c.r, c.g, c.b, c.a),
                    _ => result,
                };
            }
            return Write(result);
        }

        // A value as people read it.
        public static string Display(object? value) => value switch
        {
            null => "None",
            bool b => b ? "Yes" : "No",
            float f => f.ToString("0.###", CultureInfo.InvariantCulture),
            double d => d.ToString("0.###", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };
    }

    // The values of one play. Entries are reached by name from code and by id from the graph; an unknown name or another
    // type is an error in the Console.
    public sealed class Blackboard
    {
        internal abstract class Cell
        {
            public string Id = string.Empty;
            public string Name = string.Empty;
            public abstract Type Type { get; }
            public abstract object? Boxed { get; set; }
        }

        private sealed class Cell<T> : Cell
        {
            public T Value = default!;
            public override Type Type => typeof(T);
            public override object? Boxed { get => Value; set => Value = (T)value!; }
        }

        private sealed class AnyCell : Cell
        {
            private readonly Type _type;
            public AnyCell(Type type) => _type = type;
            public override Type Type => _type;
            public override object? Boxed { get; set; }
        }

        internal readonly List<Cell> Cells = new();

        internal void Add(ChoreoEntry entry, JsonNode? over)
        {
            if (ChoreoValues.TypeOf(entry.Type) is not { } type)
            {
                Debug.LogError($"[Choreo] The Blackboard entry {entry.Name} has a type that no longer exists: {entry.Type}");
                return;
            }
            Cell cell = type == typeof(float) ? new Cell<float>()
                : type == typeof(int) ? new Cell<int>()
                : type == typeof(bool) ? new Cell<bool>()
                : type == typeof(string) ? new Cell<string>()
                : type == typeof(Vector2) ? new Cell<Vector2>()
                : type == typeof(Vector3) ? new Cell<Vector3>()
                : type == typeof(Vector4) ? new Cell<Vector4>()
                : type == typeof(math.Color) ? new Cell<math.Color>()
                : new AnyCell(type);
            cell.Id = entry.Id;
            cell.Name = entry.Name;
            cell.Boxed = ChoreoValues.Read(over, type, ChoreoValues.Read(entry.Value, type, ChoreoValues.Default(type)));
            Cells.Add(cell);
        }

        internal Cell? ById(string id)
        {
            for (int i = 0; i < Cells.Count; i++)
                if (Cells[i].Id == id)
                    return Cells[i];
            return null;
        }

        private Cell? ByName(string name)
        {
            for (int i = 0; i < Cells.Count; i++)
                if (Cells[i].Name == name)
                    return Cells[i];
            Debug.LogError($"[Choreo] The Blackboard has no entry named \"{name}\"");
            return null;
        }

        public bool Has(string name) => Cells.Exists(c => c.Name == name);

        public T Get<T>(string name)
        {
            Cell? cell = ByName(name);
            if (cell is Cell<T> typed)
                return typed.Value;
            if (cell?.Boxed is T value)
                return value;
            if (cell is not null)
                Debug.LogError($"[Choreo] The Blackboard entry {name} is a {ChoreoValues.NameOf(cell.Type)}, not a {ChoreoValues.NameOf(typeof(T))}");
            return default!;
        }

        public bool Set<T>(string name, T value)
        {
            Cell? cell = ByName(name);
            if (cell is Cell<T> typed)
                typed.Value = value;
            else if (cell is not null && cell.Type.IsInstanceOfType(value))
                cell.Boxed = value;
            else
            {
                if (cell is not null)
                    Debug.LogError($"[Choreo] The Blackboard entry {name} is a {ChoreoValues.NameOf(cell.Type)}, not a {ChoreoValues.NameOf(typeof(T))}");
                return false;
            }
            return true;
        }
    }
}
