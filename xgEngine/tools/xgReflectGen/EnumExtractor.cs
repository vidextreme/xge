// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using TreeSitter;

public sealed class ReflectedEnumValue
{
    public string Name = string.Empty;
    public string? Value;
    public List<string> Comments = new();
}

public sealed class ReflectedEnum
{
    public string Name = string.Empty;
    public string? Namespace;
    public string UnderlyingType = "int";
    public bool Flags;
    public Dictionary<string, string> Meta = new();
    public int Order;
    public List<string> Comments = new();
    public List<ReflectedEnumValue> Values = new();
}

// Enums marked with XG_ENUM(...) right above them.
public static class EnumExtractor
{
    public static List<ReflectedEnum> Extract(Node root)
    {
        var result = new List<ReflectedEnum>();
        Walk(root, null, result);
        return result;
    }

    private static void Walk(Node node, string? currentNamespace, List<ReflectedEnum> output)
    {
        switch (node.Type)
        {
            case "namespace_definition":
                {
                    var nsName = GetNamespaceName(node) ?? currentNamespace;
                    foreach (var child in node.Children)
                        Walk(child, nsName, output);
                    return;
                }

            case "expression_statement":
                {
                    if (node.Text.TrimStart().StartsWith("XG_ENUM", StringComparison.Ordinal))
                    {
                        var enumNode = FindNextNamedSiblingOfType(node, "enum_specifier");
                        if (enumNode != null)
                        {
                            var re = ExtractEnum(enumNode, currentNamespace, MacroArgs.Parse(node.Text));
                            if (re != null)
                            {
                                re.Comments = SourceComments.Leading(node);
                                re.Order = (int)node.StartIndex;
                                output.Add(re);
                            }
                        }
                    }
                    break;
                }
        }

        foreach (var child in node.Children)
            Walk(child, currentNamespace, output);
    }

    private static ReflectedEnum? ExtractEnum(Node enumNode, string? ns, Dictionary<string, string> meta)
    {
        string name = string.Empty;
        string underlying = "int";
        bool afterColon = false;

        foreach (var child in enumNode.Children)
        {
            if (child.Type == ":")
            {
                afterColon = true;
                continue;
            }
            if (child.Type == "type_identifier" && !afterColon && name.Length == 0)
                name = child.Text.Trim();
            else if (afterColon && (child.Type == "primitive_type" || child.Type == "type_identifier" || child.Type == "sized_type_specifier"))
                underlying = ManagedGenerator.MapType(child.Text.Trim());
        }

        if (string.IsNullOrEmpty(name))
            return null;

        if (meta.TryGetValue("inherit", out var inheritType))
            underlying = inheritType;

        var re = new ReflectedEnum
        {
            Name = name,
            Namespace = ns,
            UnderlyingType = underlying,
            Flags = meta.ContainsKey("flags"),
            Meta = meta,
        };

        var body = FindChildOfType(enumNode, "enumerator_list");
        if (body == null)
            return re;

        foreach (var child in body.Children)
        {
            if (child.Type != "enumerator")
                continue;
            var value = new ReflectedEnumValue { Comments = SourceComments.Leading(child) };
            bool afterEquals = false;
            foreach (var c in child.Children)
            {
                if (c.Type == "=")
                    afterEquals = true;
                else if (!afterEquals && c.Type == "identifier")
                    value.Name = c.Text.Trim();
                else if (afterEquals)
                    value.Value = c.Text.Trim();
            }
            if (value.Name.Length > 0)
                re.Values.Add(value);
        }

        return re;
    }

    private static Node? FindNextNamedSiblingOfType(Node node, string type)
    {
        var n = node.NextNamedSibling;
        while (n != null)
        {
            if (n.Type == type)
                return n;
            if (n.Type != "comment")
                return null;
            n = n.NextNamedSibling;
        }
        return null;
    }

    private static Node? FindChildOfType(Node node, string type)
    {
        foreach (var child in node.Children)
            if (child.Type == type)
                return child;
        return null;
    }

    private static string? GetNamespaceName(Node nsNode)
    {
        foreach (var child in nsNode.Children)
            if (child.Type == "namespace_identifier" || child.Type == "nested_namespace_specifier")
                return child.Text.Trim();
        return null;
    }
}
