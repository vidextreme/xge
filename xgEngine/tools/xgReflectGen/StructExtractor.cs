// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
using TreeSitter;

public sealed class ReflectedStruct
{
    public string Name { get; set; } = string.Empty;
    public string? Namespace { get; set; }

    public bool IsClass;
    public int Order;
    public List<string> Comments = new();

    public Dictionary<string, string> Meta { get; set; } = new();

    // Every data member in declaration order; Marked ones had XG_FIELD above them.
    public List<ReflectedField> Fields { get; set; } = new();

    // XG_SERIALIZABLE(managed) gets a managed mirror; native schemas are made without it, or with native.
    public bool IsManaged => Meta.ContainsKey("managed");
    public bool IsNative => !IsManaged || Meta.ContainsKey("native");
    public IEnumerable<ReflectedField> NativeFields => Fields.Where(f => f.Marked);
}

public sealed class ReflectedField
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int ArrayLength;
    // The array size when it is a named constant (resolved from the header's constexpr integers).
    public string? ArraySize;
    public bool Marked;
    public List<string> Comments = new();

    public Dictionary<string, string> Meta { get; set; } = new();
}

// Structs and classes marked with XG_SERIALIZABLE(...) right above them.
public static class StructExtractor
{
    private static readonly HashSet<string> _typeNodes = new()
    {
        "primitive_type", "type_identifier", "qualified_identifier", "sized_type_specifier", "template_type",
    };

    public static List<ReflectedStruct> Extract(Node root)
    {
        var result = new List<ReflectedStruct>();
        Walk(root, null, result);
        return result;
    }

    private static void Walk(Node node, string? currentNamespace, List<ReflectedStruct> output)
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
                    if (node.Text.TrimStart().StartsWith("XG_SERIALIZABLE", StringComparison.Ordinal))
                    {
                        var structNode = FindNextNamedSiblingOfType(node, "struct_specifier", "class_specifier");
                        if (structNode != null)
                        {
                            var rs = ExtractStruct(structNode, currentNamespace, MacroArgs.Parse(node.Text));
                            if (rs != null)
                            {
                                rs.Comments = SourceComments.Leading(node);
                                rs.Order = (int)node.StartIndex;
                                output.Add(rs);
                            }
                        }
                    }
                    break;
                }
        }

        foreach (var child in node.Children)
            Walk(child, currentNamespace, output);
    }

    private static ReflectedStruct? ExtractStruct(Node structNode, string? ns, Dictionary<string, string> meta)
    {
        string name = string.Empty;
        foreach (var child in structNode.Children)
        {
            if (child.Type == "type_identifier")
            {
                name = child.Text.Trim();
                break;
            }
        }

        if (string.IsNullOrEmpty(name))
            return null;

        var rs = new ReflectedStruct
        {
            Name = name,
            Namespace = ns,
            Meta = meta,
            IsClass = structNode.Type == "class_specifier",
        };

        var body = FindChildOfType(structNode, "field_declaration_list");
        if (body == null)
            return rs;

        Dictionary<string, string>? pendingMeta = null;
        List<string> pendingComments = new();
        foreach (var child in body.Children)
        {
            string text = child.Text.TrimStart();
            if (child.Type == "comment")
                continue;
            if (text.StartsWith("XG_FIELD", StringComparison.Ordinal))
            {
                pendingMeta = MacroArgs.Parse(text);
                pendingComments = SourceComments.Leading(child);
                continue;
            }
            if (child.Type != "field_declaration" || text.StartsWith("XG_", StringComparison.Ordinal))
            {
                pendingMeta = null;
                continue;
            }

            var field = ExtractField(child);
            if (field != null)
            {
                field.Marked = pendingMeta != null;
                field.Meta = pendingMeta ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var own = SourceComments.Leading(child);
                field.Comments = own.Count > 0 ? own : pendingComments;
                rs.Fields.Add(field);
            }
            pendingMeta = null;
            pendingComments = new();
        }

        return rs;
    }

    private static ReflectedField? ExtractField(Node fieldDecl)
    {
        string baseType = string.Empty;
        bool isConst = false;
        int pointerCount = 0;
        int arrayLength = 0;
        string? arraySize = null;
        string name = string.Empty;

        foreach (var child in fieldDecl.Children)
        {
            if (child.Type == "type_qualifier" && child.Text.Trim() == "const")
                isConst = true;
            else if (_typeNodes.Contains(child.Type) && baseType.Length == 0)
                baseType = child.Text.Trim();
        }

        void ScanDeclarator(Node n)
        {
            switch (n.Type)
            {
                case "default_value":
                case "bitfield_clause":
                    return;
                case "pointer_declarator":
                    pointerCount++;
                    break;
                case "array_declarator":
                    foreach (var c in n.Children)
                    {
                        if (c.Type == "number_literal" && int.TryParse(c.Text.Trim().TrimEnd('u', 'U'), out int length))
                            arrayLength = length;
                        else if (c.Type == "identifier" || c.Type == "qualified_identifier")
                            arraySize = c.Text.Trim();
                    }
                    break;
                case "field_identifier":
                    if (name.Length == 0)
                        name = n.Text.Trim();
                    return;
            }
            foreach (var c in n.Children)
                ScanDeclarator(c);
        }

        foreach (var child in fieldDecl.Children)
            if (!_typeNodes.Contains(child.Type))
                ScanDeclarator(child);

        if (string.IsNullOrEmpty(baseType) || string.IsNullOrEmpty(name))
            return null;

        string finalType = (isConst ? "const " : string.Empty) + baseType + new string('*', pointerCount);
        return new ReflectedField { Name = name, Type = finalType, ArrayLength = arrayLength, ArraySize = arraySize };
    }

    private static Node? FindNextNamedSiblingOfType(Node node, string type, string otherType)
    {
        var n = node.NextNamedSibling;
        while (n != null)
        {
            if (n.Type == type || n.Type == otherType)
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
