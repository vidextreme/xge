// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;

internal static partial class Program
{
    private static void TestNameHint()
    {
        string Fit(float width, params string[] names) => NameHint.Fit(names, width, s => s.Length);
        Check(Fit(5, "Floor") == "Floor", "one name that just fits");
        Check(Fit(4, "Floor") == "F..." && Fit(3, "Floor") == "", "a long name is cut, or left out without room");
        Check(Fit(20, "Pedestal", "Sun") == "Pedestal, Sun", "every name when they fit");
        Check(Fit(16, "Pedestal", "Sun", "Tower Ring") == "Pedestal, Sun +1", "the names that fit, then how many more");
        Check(Fit(12, "Pedestal", "Sun", "Tower Ring") == "Pedestal +2" && Fit(8, "Pedestal", "Sun", "Tower Ring") == "3 Items" && Fit(6, "Pedestal", "Sun", "Tower Ring") == "", "several are counted when no whole name fits");
        Check(Fit(9999, Enumerable.Repeat("A", 12).ToArray()) == "A, A, A, A, A, A, A, A +4", "at most 8 names");
        Check(Fit(100) == "" && Fit(0, "A") == "" && Fit(-5, "A", "B") == "" && Fit(3, "") == "", "nothing to show");
        Check(Fit(4, "\U0001F600\U0001F600\U0001F600") == "...", "surrogate pairs aren't split");

        NameHint status = new(new[] { "Nothing copied" }, Status: true);
        Check(status.Fit(14, s => s.Length) == "Nothing copied" && status.Fit(13, s => s.Length) == "", "a status is whole or left out");

        Check(NameHint.Describe(new[] { "A", "B" }) == "A, B" && NameHint.Describe(new[] { "A", "B", "C" }, 2) == "A, B and 1 more", "the tooltip's list");
        Check(NameHint.Describe(new[] { new string('x', 200) }).Length == 51, "the tooltip cuts very long names");
    }
}
