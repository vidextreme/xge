// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestComponentOrder()
    {
        List<string> items = new() { "transform", "a", "b", "c" };
        ComponentOrderModel.Sort(items, s => s, new[] { "transform", "c", "a" });
        Check(string.Join(",", items) == "transform,c,a,b", "known ids in stored order, unknown after");
        items = new() { "x", "a", "y" };
        ComponentOrderModel.Sort(items, s => s == "x" ? null : s, Array.Empty<string>());
        Check(string.Join(",", items) == "x,a,y", "empty order keeps the live order");

        items = new() { "transform", "a", "b", "c" };
        Check(ComponentOrderModel.Move(items, 3, 0, true) && string.Join(",", items) == "transform,c,a,b", "move to top stops under the pinned Transform");
        Check(!ComponentOrderModel.Move(items, 0, 2, true), "the pinned Transform doesn't move");
        Check(ComponentOrderModel.Move(items, 1, 3, true) && string.Join(",", items) == "transform,a,b,c", "move to bottom");
        Check(!ComponentOrderModel.Move(items, 2, 2, true), "moving in place changes nothing");
        Check(ComponentOrderModel.Move(items, 1, 0, false) && items[0] == "a", "without a pin index 0 is allowed");
        Check(!ComponentOrderModel.CanMove(2, 1, true) && ComponentOrderModel.CanMove(3, 1, true), "one component under Transform can't move");
    }

    private static void TestPickerModel()
    {
        PickerItem Item(string key, string path, string source = "project", string label = "Project", int order = 0, int depth = 1, string? ns = null, bool pickable = true, params string[] tags) =>
            new() { Key = key, Path = path, Name = path[(path.LastIndexOf('/') + 1)..], SourceKey = source, SourceLabel = label, SourceOrder = order, RootDepth = depth, Namespace = ns, Pickable = pickable, Tags = tags };

        List<PickerItem> items = new()
        {
            Item("1", "Assets/Materials/Wood", ns: "Game.Props"),
            Item("2", "Assets/Materials/Metal/Steel", ns: "Game.Props", tags: "shiny"),
            Item("3", "Assets/Editor/Gizmo", pickable: false),
            Item("4", "engine/textures/white", "builtin", "Built-in", 1, ns: "xg"),
            Item("5", "Kits/motion/Scripts/Pulse", "kit:motion", "Motion", 2, 2),
        };
        List<IGrouping<string, PickerItem>> sources = PickerModel.Sources(items);
        Check(string.Join(",", sources.Select(s => s.Key)) == "project,builtin,kit:motion", "sources by order");
        Check(PickerModel.RootOf(sources[0]) == "Assets" && PickerModel.RootOf(sources[2]) == "Kits/motion", "roots by depth");

        PickerFolder top = PickerModel.List(sources[0], "Assets");
        Check(top.Folders.Count == 1 && top.Folders["Materials"] == 2 && top.Hidden == 1, "unpickable items are hidden and their folders dropped");
        PickerLevel opened = PickerModel.Collapse(sources[1], new PickerLevel("builtin", "engine"));
        Check(opened.Folder == "engine/textures", "single-child folders collapse");
        List<(string Label, PickerLevel? Level)> stops = PickerModel.Stops(sources[0], new PickerLevel("project", "Assets/Materials/Metal"));
        Check(string.Join("/", stops.Select(s => s.Label)) == "Sources/Project/Materials/Metal", $"breadcrumb ({string.Join("/", stops.Select(s => s.Label))})");

        List<PickerItem> spaces = PickerModel.ByNamespace(items);
        PickerFolder nsTop = PickerModel.List(spaces, string.Empty);
        Check(nsTop.Folders.ContainsKey("Game") && nsTop.Folders.ContainsKey("xg") && nsTop.Folders.ContainsKey(PickerModel.GlobalNamespace), "namespace tree with (global)");
        Check(PickerModel.Collapse(spaces, new PickerLevel(PickerModel.NamespaceSource, "Game")).Folder == "Game/Props", "namespace segments collapse");

        Check(PickerModel.MatchesText(items[1], "metal") && PickerModel.MatchesText(items[1], "steel") && !PickerModel.MatchesText(items[0], "steel"), "text matches name and folder");
        TagQuery query = TagQuery.Parse("shiny");
        Check(items.Count(i => query.MatchesAll(t => i.Tags.Contains(t))) == 1, "tag chips match item tags");

        List<PickerItem> recent = PickerModel.ByKeys(items, new[] { "4", "missing", "1" });
        Check(string.Join(",", recent.Select(i => i.Key)) == "4,1", "recent keeps order and skips missing keys");
        Check(string.Join(",", PickerModel.Favorites(items, new[] { "2", "1", "gone" }).Select(i => i.Name)) == "Steel,Wood", "favorites by name, missing skipped");
        List<string> pushed = PickerModel.PushRecent(new[] { "a", "b", "c" }, "c", 3);
        Check(string.Join(",", pushed) == "c,a,b", "a repick moves to the front");
        Check(PickerModel.PushRecent(pushed, "d", 3).Count == 3, "recent is capped");
    }
}
