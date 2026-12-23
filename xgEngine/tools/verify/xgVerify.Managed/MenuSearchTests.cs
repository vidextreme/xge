// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

internal static partial class Program
{
    private static void TestMenuSearch()
    {
        Check(!MenuSearch.HasSearch(0) && !MenuSearch.HasSearch(3) && MenuSearch.HasSearch(4), "search shows with more than 3 rows");

        MenuSearch.Row[] rows =
        {
            new("Copy"),
            new("Paste", false),
            new("Create Actor", true, null, "new add"),
            new("Create Camera", true, null, "new add"),
            new("Remove Actor", true, null, "delete erase"),
            new("Enemies", true, "Move to"),
            new("Bosses / Enemies", true, "Move to"),
            new("Deploy", false),
        };
        string Found(string query) => string.Join(",", MenuSearch.Filter(rows, query));
        Check(Found("") == "0,1,2,3,4,5,6,7" && Found("   ") == Found(""), "an empty search keeps every row in order");
        Check(Found("copy") == "0" && Found("COPY") == "0", "case doesn't matter");
        Check(Found("cc") == "3", "initials");
        Check(Found("delete") == "4", "keywords");
        Check(Found("ene") == "5,6", "the start of the label comes before the start of a word");
        Check(Found("move") == "5,6,4" && Found("move bos") == "6", "a list's name finds its rows before Remove, every word has to match");
        Check(Found("actor") == "2,4" && Found("actor rem") == "4", "words in any order");
        Check(Found("p") == "0,1,7", "disabled rows come last, even when they match better");
        Check(Found("paste") == "1", "disabled rows are still found");
        Check(Found("zzz") == "" && Found("copy zzz") == "", "no match");
        Check(MenuSearch.Filter(new MenuSearch.Row[] { new("Démarrer"), new("a+b (c)") }, "dé").Count == 1
            && MenuSearch.Filter(new MenuSearch.Row[] { new("a+b (c)") }, "(c").Count == 1, "accents and symbols");

        bool[] enabled = { true, false, true, false };
        Check(MenuSearch.Step(enabled, -1, 1) == 0 && MenuSearch.Step(enabled, -1, -1) == 2, "the first key press takes the first or last enabled row");
        Check(MenuSearch.Step(enabled, 0, 1) == 2 && MenuSearch.Step(enabled, 2, 1) == 0 && MenuSearch.Step(enabled, 0, -1) == 2, "disabled rows are skipped, around the ends");
        Check(MenuSearch.Step(new[] { false, false }, -1, 1) == -1 && MenuSearch.Step(Array.Empty<bool>(), -1, 1) == -1, "nothing to select");
        Check(MenuSearch.Step(new[] { false, true }, 1, 1) == 1, "a single enabled row stays selected");

        Check(MenuSearch.Highlight("Bosses / Enemies", MenuSearch.Words("ene")) == (9, 3), "highlight at a word start");
        Check(MenuSearch.Highlight("Create Camera", MenuSearch.Words("cc")) == (0, 0), "initials mark nothing");
    }
}
