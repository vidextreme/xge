// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestAssetScope()
    {
        Check(AssetScope.IsEditorOnly("Assets/Editor/Gizmo.xcm"), "a file in Assets/Editor is editor-only");
        Check(AssetScope.IsEditorOnly("Assets/Tools/editor/Gizmo.xcm") && AssetScope.IsEditorOnly("Assets/Tools/EDITOR/Sub/Gizmo.xcm"), "any case, any depth");
        Check(!AssetScope.IsEditorOnly("Assets/Editors/Gizmo.xcm") && !AssetScope.IsEditorOnly("Assets/MyEditor/Gizmo.xcm"), "Editors and MyEditor don't count");
        Check(!AssetScope.IsEditorOnly("Assets/Materials/Editor.xcm"), "a file named Editor isn't a folder");
        Check(!AssetScope.IsEditorOnly("Assets/Materials/Rock.xcm"), "runtime asset");
        Check(AssetScope.IsEditorOnly("Assets\\Tools\\Editor\\Gizmo.xcm"), "backslash paths");
        Check(AssetScope.IsEditorOnly("Assets/Editor", isFolder: true) && !AssetScope.IsEditorOnly("Assets/Editor", isFolder: false), "the Editor folder itself");
        Check(!AssetScope.IsEditorOnly("engine/editor/x.xcm") && !AssetScope.IsEditorOnly("engine/materials/default.xcm"), "built-in assets are runtime");
        Check(!AssetScope.IsEditorOnly(null) && !AssetScope.IsEditorOnly(string.Empty), "no path is runtime");
        Check(AssetScope.HasEditorFolder("Tools/Editor") && !AssetScope.HasEditorFolder("Tools") && !AssetScope.HasEditorFolder(null), "HasEditorFolder");

        string runtime = "Assets/Materials/Rock.xcm";
        string editor = "Assets/Editor/Gizmo.xcm";
        Check(AssetScope.CanReference(runtime, runtime), "runtime -> runtime");
        Check(AssetScope.CanReference(editor, runtime), "editor -> runtime");
        Check(AssetScope.CanReference(editor, editor), "editor -> editor");
        Check(!AssetScope.CanReference(runtime, editor), "runtime -> editor is refused");
        Check(!AssetScope.CanReference(null, editor) && AssetScope.CanReference(null, runtime), "no referrer is runtime");
        Check(AssetScope.CanReference(runtime, "engine/materials/default.xcm"), "built-in targets are runtime");

        try
        {
            AssetScope.Resolver = path => path.StartsWith("Kits/Tools/", StringComparison.Ordinal) ? true : path.StartsWith("Kits/Run/Editor/", StringComparison.Ordinal) ? false : null;
            Check(AssetScope.IsEditorOnly("Kits/Tools/Brush.xcm"), "the resolver can mark a path editor-only");
            Check(!AssetScope.IsEditorOnly("Kits/Run/Editor/Brush.xcm"), "the resolver can overrule the folder rule");
            Check(AssetScope.IsEditorOnly("Assets/Editor/Gizmo.xcm"), "null from the resolver falls back to the folder rule");
        }
        finally
        {
            AssetScope.Resolver = null;
        }
    }

    private static void TestTagQuery()
    {
        HashSet<string> rock = new() { "wet", "road" };
        HashSet<string> mud = new() { "wet", "terrain" };
        HashSet<string> sky = new() { "dry" };
        bool Matches(string query, HashSet<string> tags) => TagQuery.Parse(query).Matches(tags.Contains);

        Check(Matches("", sky), "an empty query matches everything");
        Check(Matches("wet road", rock) && !Matches("wet road", mud), "plain chips are ANDed");
        Check(Matches("+road +terrain", rock) && Matches("+road +terrain", mud) && !Matches("+road +terrain", sky), "+ chips are ORed");
        Check(Matches("wet +dry", sky) && Matches("wet +dry", mud), "(all plain) or (any +)");
        Check(TagQuery.Parse("Wet  +Big Rock").ToString() == "wet +big rock", "parse normalises and keeps + chips");
        Check(TagQuery.Normalize(" Big Rock ") == "big_rock", "normalize");
        Check(TagQuery.Parse("@type:material wet").HasAttributes && TagQuery.Parse("@type:material").MatchingPaths(_ => Array.Empty<string>()) is null,
            "attribute chips need per-entry matching");

        Dictionary<string, string[]> index = new() { ["wet"] = new[] { "a", "b" }, ["road"] = new[] { "a" }, ["dry"] = new[] { "c" } };
        IEnumerable<string> Paths(string tag) => index.TryGetValue(tag, out string[]? paths) ? paths : Array.Empty<string>();
        HashSet<string>? found = TagQuery.Parse("wet road +dry").MatchingPaths(Paths);
        Check(found is not null && found.SetEquals(new[] { "a", "c" }), "MatchingPaths from the index");

        TagQuery logic = new();
        logic.Chips.Add(new TagChip("wet", false));
        logic.Chips.Add(new TagChip("road", true));
        logic.Chips.Add(new TagChip("terrain", true));
        Check(logic.Logic("pud") == "wet AND (road OR terrain) AND name has \"pud\"", $"logic line ({logic.Logic("pud")})");
        bool All(string query, HashSet<string> tags) => TagQuery.Parse(query).MatchesAll(tags.Contains);
        Check(All("wet +road +terrain", rock) && All("wet +road +terrain", mud) && !All("wet +road", mud) && !All("wet +dry", sky), "MatchesAll: plain required, one + needed");
        Check(All("wet", mud) && All("", sky) && All("+dry", sky) && !All("+road", sky), "MatchesAll without + chips or without plain chips");
        Check(TagQuery.Parse("wet road").Logic() == "wet AND road" && new TagQuery().Logic(" pud ") == "name has \"pud\"" && new TagQuery().Logic() == string.Empty,
            "logic line without + chips or without chips");
    }
}
