// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using System.Text;
using System.Text.RegularExpressions;
using TreeSitter;

// Arguments of XG_ENUM(...), XG_SERIALIZABLE(...) and XG_FIELD(...): comma separated, key = value or a bare flag
// (stored as "true"); string values lose their quotes.
public static class MacroArgs
{
    public static Dictionary<string, string> Parse(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int open = text.IndexOf('(');
        int close = text.LastIndexOf(')');
        if (open < 0 || close <= open)
            return result;
        string inner = text.Substring(open + 1, close - open - 1);
        var parts = new List<string>();
        var current = new StringBuilder();
        bool quoted = false;
        foreach (char c in inner)
        {
            if (c == '"')
                quoted = !quoted;
            if (c == ',' && !quoted)
            {
                parts.Add(current.ToString());
                current.Clear();
                continue;
            }
            current.Append(c);
        }
        parts.Add(current.ToString());
        foreach (string part in parts)
        {
            string trimmed = part.Trim();
            if (trimmed.Length == 0)
                continue;
            int eq = trimmed.IndexOf('=');
            if (eq < 0)
                result[trimmed] = "true";
            else
                result[trimmed[..eq].Trim()] = trimmed[(eq + 1)..].Trim().Trim('"');
        }
        return result;
    }
}

public static class SourceComments
{
    // The // comment lines directly above a node (no blank line between), without the slashes.
    public static List<string> Leading(Node node)
    {
        var lines = new List<string>();
        Node? previous = node.PreviousSibling;
        int row = (int)node.StartPosition.Row;
        while (previous != null && previous.Type == "comment" && (int)previous.EndPosition.Row >= row - 1)
        {
            string text = previous.Text.Trim();
            if (!text.StartsWith("//"))
                break;
            lines.Insert(0, text[2..].TrimStart());
            row = (int)previous.StartPosition.Row;
            previous = previous.PreviousSibling;
        }
        return lines;
    }
}

// Writes <header>.generated.cs: the header's XG_ENUM enums and its XG_SERIALIZABLE(managed) structs as blittable
// mirrors with the native field order. Hand-written parts (defaults, helpers, constructors) go in partial structs.
//
// XG_SERIALIZABLE(managed[, native][, key = "xg.Pool"][, former = "Old.Name"]): key adds [ComponentDataKey] and
// IComponentData; former adds [FormerlyNamed] (also on XG_ENUM and XG_FIELD).
// XG_FIELD(hide | min = a, max = b | type = T | suffix = XYZ | name = N | asset = kind): [HideInInspector], [Range(a, b)],
// the managed type (an array becomes one field of that type), the names of an expanded array (Name0..NameN-1 by
// default), the managed name (also the base of an expanded array) and [AssetType(kind)]. Array sizes may be the
// header's constexpr integers. notch = "x,y,z" adds [NotchTags] (units like "m" or "kg" for a number), tooltip = "..."
// adds [Tooltip], attr = Name adds [Name].
// XG_ENUM(flags[, inherit = byte][, name = Managed]): flags adds [Flags]; name renames the managed enum.
public static class ManagedGenerator
{
    private static readonly Dictionary<string, string> _types = new()
    {
        ["uint8_t"] = "byte",
        ["int8_t"] = "sbyte",
        ["uint16_t"] = "ushort",
        ["int16_t"] = "short",
        ["uint32_t"] = "uint",
        ["int32_t"] = "int",
        ["int"] = "int",
        ["uint64_t"] = "ulong",
        ["int64_t"] = "long",
        ["float"] = "float",
        ["double"] = "double",
        ["bool"] = "bool",
        ["ActorID"] = "ulong",
        ["xgID"] = "ulong",
        ["xg::Color"] = "Color",
        ["Color"] = "Color",
    };

    public static string MapType(string cpp)
    {
        string type = cpp.Replace("const ", string.Empty).Trim().TrimStart(':');
        if (type.EndsWith('*'))
            return "nint";
        if (_types.TryGetValue(type, out string? mapped))
            return mapped;
        int scope = type.LastIndexOf("::", StringComparison.Ordinal);
        return scope >= 0 ? type[(scope + 2)..] : type;
    }

    public static string MapEnumValue(string cpp)
    {
        return Regex.Replace(cpp, @"(\d)(ull|ULL|llu|LLU)\b", "$1UL");
    }

    public static void Write(string headerPath, List<ReflectedEnum> enums, List<ReflectedStruct> structs, string destManaged)
    {
        _constants.Clear();
        foreach (Match m in Regex.Matches(File.ReadAllText(headerPath), @"constexpr\s+[\w:]+\s+(\w+)\s*=\s*(\d+)[uU]?\s*;"))
            _constants[m.Groups[1].Value] = int.Parse(m.Groups[2].Value);
        Directory.CreateDirectory(destManaged);
        string fileName = Path.GetFileNameWithoutExtension(headerPath);
        string outputPath = Path.Combine(destManaged, fileName + ".generated.cs");

        var sb = new StringBuilder();
        sb.AppendLine("// AUTO-GENERATED. DO NOT EDIT.");
        sb.AppendLine($"// Source: {Path.GetFileName(headerPath)}");
        sb.AppendLine();
        if (structs.Count > 0)
        {
            sb.AppendLine("using System.Runtime.InteropServices;");
            sb.AppendLine("using xg.math;");
            sb.AppendLine();
        }

        foreach (var group in Ordered(enums, structs).GroupBy(item => (item.Namespace ?? "xg").Replace("::", ".")))
        {
            sb.AppendLine($"namespace {group.Key}");
            sb.AppendLine("{");
            bool first = true;
            foreach (var item in group)
            {
                if (!first)
                    sb.AppendLine();
                first = false;
                if (item.Enum != null)
                    WriteEnum(sb, item.Enum);
                else
                    WriteStruct(sb, item.Struct!);
            }
            sb.AppendLine("}");
            sb.AppendLine();
        }

        string text = sb.ToString().TrimEnd() + "\n";
        string normalized = text.Replace("\r\n", "\n").Replace("\n", "\r\n");
        if (File.Exists(outputPath) && File.ReadAllText(outputPath) == normalized)
            return;
        File.WriteAllText(outputPath, normalized, new UTF8Encoding(false));
        Console.WriteLine($"Generated C#: {outputPath}");
    }

    private static readonly Dictionary<string, int> _constants = new();

    private static void WriteFormer(StringBuilder sb, Dictionary<string, string> meta, string indent)
    {
        if (meta.TryGetValue("former", out string? former))
            sb.AppendLine($"{indent}[FormerlyNamed(\"{former}\")]");
    }

    private sealed record Item(string? Namespace, int Order, ReflectedEnum? Enum, ReflectedStruct? Struct);

    private static IEnumerable<Item> Ordered(List<ReflectedEnum> enums, List<ReflectedStruct> structs)
    {
        return enums.Select(e => new Item(e.Namespace, e.Order, e, null))
            .Concat(structs.Select(s => new Item(s.Namespace, s.Order, null, s)))
            .OrderBy(item => item.Order);
    }

    private static void WriteComments(StringBuilder sb, List<string> comments, string indent)
    {
        foreach (string line in comments)
            sb.AppendLine(line.Length > 0 ? $"{indent}// {line}" : $"{indent}//");
    }

    private static void WriteEnum(StringBuilder sb, ReflectedEnum e)
    {
        WriteComments(sb, e.Comments, "    ");
        if (e.Flags)
            sb.AppendLine("    [System.Flags]");
        WriteFormer(sb, e.Meta, "    ");
        string enumName = e.Meta.TryGetValue("name", out string? rename) ? rename : e.Name;
        sb.AppendLine($"    public enum {enumName} : {e.UnderlyingType}");
        sb.AppendLine("    {");
        foreach (var value in e.Values)
        {
            WriteComments(sb, value.Comments, "        ");
            sb.AppendLine(value.Value != null ? $"        {value.Name} = {MapEnumValue(value.Value)}," : $"        {value.Name},");
        }
        sb.AppendLine("    }");
    }

    private static void WriteStruct(StringBuilder sb, ReflectedStruct s)
    {
        WriteComments(sb, s.Comments, "    ");
        sb.AppendLine("    [StructLayout(LayoutKind.Sequential)]");
        bool component = s.Meta.TryGetValue("key", out string? key);
        if (component)
            sb.AppendLine($"    [ComponentDataKey(\"{key}\")]");
        WriteFormer(sb, s.Meta, "    ");
        sb.AppendLine($"    public partial struct {s.Name}{(component ? " : IComponentData" : string.Empty)}");
        sb.AppendLine("    {");
        foreach (var field in s.Fields)
        {
            WriteComments(sb, field.Comments, "        ");
            var attributes = new List<string>();
            if (field.Meta.ContainsKey("hide"))
                attributes.Add("HideInInspector");
            if (field.Meta.TryGetValue("min", out string? min) && field.Meta.TryGetValue("max", out string? max))
                attributes.Add($"Range({FloatLiteral(min)}, {FloatLiteral(max)})");
            if (field.Meta.TryGetValue("asset", out string? asset))
                attributes.Add($"AssetType(\"{asset}\")");
            if (field.Meta.TryGetValue("former", out string? former))
                attributes.Add($"FormerlyNamed(\"{former}\")");
            if (field.Meta.TryGetValue("notch", out string? notch))
                attributes.Add($"NotchTags(\"{notch}\")");
            if (field.Meta.TryGetValue("tooltip", out string? tooltip))
                attributes.Add($"Tooltip(\"{tooltip.Replace("\"", "\\\"")}\")");
            if (field.Meta.TryGetValue("attr", out string? extra))
                attributes.Add(extra);
            string fieldName = field.Meta.TryGetValue("name", out string? rename) ? rename : field.Name;
            int arrayLength = field.ArrayLength;
            if (arrayLength == 0 && field.ArraySize != null)
            {
                int scope = field.ArraySize.LastIndexOf("::", StringComparison.Ordinal);
                string constant = scope >= 0 ? field.ArraySize[(scope + 2)..] : field.ArraySize;
                if (!_constants.TryGetValue(constant, out arrayLength))
                    throw new InvalidOperationException($"{s.Name}.{field.Name}: unknown array size {field.ArraySize}");
            }
            string attributeLine = attributes.Count > 0 ? $"        [{string.Join(", ", attributes)}]" : string.Empty;

            if (field.Meta.TryGetValue("type", out string? overrideType))
            {
                if (attributeLine.Length > 0)
                    sb.AppendLine(attributeLine);
                sb.AppendLine($"        public {overrideType} {fieldName};");
                continue;
            }

            string type = MapType(field.Type);
            if (arrayLength == 0)
            {
                if (attributeLine.Length > 0)
                    sb.AppendLine(attributeLine);
                sb.AppendLine($"        public {type} {fieldName};");
                continue;
            }

            field.Meta.TryGetValue("suffix", out string? suffix);
            for (int i = 0; i < arrayLength; i++)
            {
                string name = suffix != null && i < suffix.Length ? fieldName + suffix[i] : fieldName + i;
                if (attributeLine.Length > 0)
                    sb.AppendLine(attributeLine);
                sb.AppendLine($"        public {type} {name};");
            }
        }
        sb.AppendLine("    }");
    }

    private static string FloatLiteral(string value)
    {
        string v = value.TrimEnd('f', 'F');
        return (v.Contains('.') ? v : v + ".0") + "f";
    }
}
