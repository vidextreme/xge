// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

// UI Documents and UI Themes: files, values, every edit the UI Designer and tools share, checks, templates and built files.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.ui;

internal static partial class Program
{
    private static UIElementData AddUI(UIDocumentData document, UIElementData parent, UIElementType type, string name)
    {
        UIElementData element = UIEdit.Create(document, type, name);
        Check(UIEdit.Insert(document, parent, element) is null, $"{type} goes into {parent.Title}");
        return element;
    }

    private static void TestUICatalog()
    {
        Check(UICatalog.Properties.Count == (int)UIProperty.Count, "every property is described");
        foreach (UIPropertyDef def in UICatalog.Properties)
        {
            Check(def.Name.Length > 0 && def.Label.Length > 0 && def.Tooltip.Length > 0, $"{def.Name} has a name, label and tooltip");
            Check(def.Kind != UIValueKind.Choice || def.Choices.Length > 1, $"{def.Name} has choices");
            foreach (UIElementType type in UICatalog.Types)
                if (def.IsFor(type) && !def.IsText && def.Kind != UIValueKind.Element)
                {
                    UIValue value = UICatalog.DefaultOf(type, def.Id);
                    Check(UICatalog.TryRead(def, UICatalog.Write(def, value), out UIValue back, out string? error) && (def.Kind == UIValueKind.Color || back.Equals(value)), $"{type} {def.Name} default survives a save: {error}");
                }
        }
        Check(UICatalog.Properties.Select(p => p.Name).Distinct().Count() == UICatalog.Properties.Count, "names are unique");
        UIThemeData standard = UIThemeData.CreateDefault();
        foreach (UIElementType type in UICatalog.Types)
            Check(UICatalog.DefaultStyle(type).Length == 0 || standard.Style(UICatalog.DefaultStyle(type)) is not null, $"the style of a new {type} exists");
        UIPropertyDef anchor = UICatalog.Get(UIProperty.AnchorX), fill = UICatalog.Get(UIProperty.Fill), width = UICatalog.Get(UIProperty.Width);
        Check(!UICatalog.TryRead(anchor, "Left", out _, out string? wrong) && wrong!.Length > 0, "an unknown choice says so");
        Check(UICatalog.TryRead(fill, "#ff800080", out UIValue color, out _) && MathF.Abs(color.W - 0.502f) < 0.01f, "a colour with alpha");
        Check(!UICatalog.TryRead(width, "wide", out _, out _) && !UICatalog.TryRead(fill, "red", out _, out _), "values of another kind are refused");
        Check(UICatalog.TokenOf(fill, "$Accent") == "Accent" && UICatalog.TokenOf(UICatalog.Get(UIProperty.Text), "$5") is null, "a text is never a token");
    }

    private static void TestUIDocumentEdit()
    {
        UIDocumentData document = new() { Extra = new JsonObject { ["later"] = 1 } };
        UITheme theme = UITheme.Create(UIThemeData.CreateDefault());
        UIElementData menu = AddUI(document, document.Root, UIElementType.Column, "Menu");
        UIElementData play = AddUI(document, menu, UIElementType.Button, "Play"), quit = AddUI(document, menu, UIElementType.Button, "Quit");
        UIElementData bar = AddUI(document, document.Root, UIElementType.Progress, "Health");
        Check(UIEdit.Create(document, UIElementType.Button, "Play").Name == "Play 2", "a new name is free");
        Check(UIEdit.Insert(document, bar, UIEdit.Create(document, UIElementType.Text)) is not null, "a Progress holds nothing");
        Check(UIEdit.Set(document, play, string.Empty, "NavigateDown", "Quit", theme) is null && play.Values["NavigateDown"]!.GetValue<string>() == quit.Id, "a neighbour by name is saved by id");
        Check(UIEdit.Set(document, play, "Hover", "Fill", "$Accent", theme) is null && UIEdit.Set(document, play, "Hover", "Fill", "$Nope", theme) is not null, "tokens are checked");
        Check(UIEdit.Set(document, play, "Hover", "Text", "x", theme) is not null, "a text can't differ by state");
        Check(UIEdit.Set(document, play, string.Empty, "Columns", 3, theme) is not null, "a Button has no columns");
        Check(UIEdit.Set(document, play, string.Empty, "ItemCount", 3, theme) is not null, "internal properties can't be set");
        Check(UIEdit.Set(document, play, "Hover", "Fill", null, theme) is null && play.States.Count == 0, "clearing the last value of a state removes it");

        UISlotData player = UIEdit.AddSlot(document, "Player");
        Check(UIEdit.AddSlot(document, "Player").Name == "Player 2", "a slot gets a free name");
        Check(UIEdit.Bind(document, bar, "Value", "Player > Health.Fraction", 1.0f, 0.4f) is null, "bind");
        Check(UIEdit.Bind(document, bar, "Value", "Nobody > Health.Fraction") is not null && UIEdit.Bind(document, bar, "Value", "Player") is not null, "bad paths are refused");
        Check(UIEdit.Bind(document, bar, "State.Low", "Player > Health.IsLow") is null && UIEdit.Bind(document, bar, "State.Hover", "Player > Health.IsLow") is not null, "only states of its own are bound");
        Check(UIEdit.Call(document, play, "Click", "Player > MainMenu.StartGame") is null && UIEdit.Call(document, bar, "Click", "Player > A.B") is not null, "events by type");
        UIElementData label = AddUI(document, document.Root, UIElementType.Text, "Label");
        label.Values["Text"] = "HP {Player > Health.Value:0} of {{all}}";
        label.Follow = new UIFollowData { Slot = "Player" };
        Check(UIEdit.UsesOf(document, player) == 5, $"uses of a slot: {UIEdit.UsesOf(document, player)}");
        Check(UIEdit.RenameSlot(document, player, "Player 2") is not null && UIEdit.RenameSlot(document, player, "a > b") is not null, "slot names are checked");
        Check(UIEdit.RenameSlot(document, player, "Hero") is null && bar.Bindings["Value"].From == "Hero > Health.Fraction" && play.Events["Click"] == "Hero > MainMenu.StartGame"
            && label.Values["Text"]!.GetValue<string>() == "HP {Hero > Health.Value:0} of {{all}}" && label.Follow.Slot == "Hero", "a rename follows every use");
        Check(UIEdit.RemoveSlot(document, document.Slots[0]) is not null, "Self stays");

        UIDocumentData back = UIDocumentData.Parse(document.Write().ToJsonString());
        Check(JsonNode.DeepEquals(back.Write(), document.Write()) && back.Extra["later"] is not null, "a document survives a save");
        UIElementData copy = UIEdit.Duplicate(document, menu)!;
        Check(copy.Id != menu.Id && copy.Name == "Menu 2" && copy.Children[0].Values["NavigateDown"]!.GetValue<string>() == copy.Children[1].Id, "a copy points into itself");
        Check(document.Elements.Select(e => e.Id).Distinct().Count() == document.Elements.Count(), "ids are unique");
        Check(UIEdit.Move(document, menu, menu) is not null && UIEdit.Move(document, document.Root, menu) is not null, "nothing goes into itself");
        Check(UIEdit.Move(document, quit, menu, 0) is null && menu.Children[0] == quit, "order");
        Check(UIEdit.Remove(document, quit) is null && !play.Values.ContainsKey("NavigateDown"), "removing an element clears what pointed at it");
        Check(UIEdit.Remove(document, document.Root) is not null, "the root stays");
        Check(UIEdit.Rename(document, play, "Health") is not null && UIEdit.Rename(document, play, " ") is not null, "element names are checked");
        Check(UICheck.Issues(document, new UICheckContext { Theme = theme }).All(i => !i.Error), "no errors: " + string.Join("; ", UICheck.Issues(document, new UICheckContext { Theme = theme })));
        document.Slots.Remove(player);
        Check(UICheck.Issues(document, new UICheckContext { Theme = theme }).Count(i => i.Message.Contains("Hero")) >= 4, "a missing slot is found everywhere");
    }

    private static void TestUIThemeEdit()
    {
        UIThemeData parent = UIThemeData.CreateDefault(), data = new() { BasedOn = "p" };
        UITheme theme = UITheme.Create(data, guid => guid == "p" ? parent : null);
        Check(theme.Style("Button.Main") is not null && theme.Token("Accent") is not null, "a theme has what it is based on");
        Check(UIThemeEdit.AddToken(data, "Accent", UIValueKind.Color, "#ff0000", out UITokenData? accent) is null && UIThemeEdit.AddToken(data, "Accent", UIValueKind.Color, null, out _) is not null, "tokens");
        theme.Set(data);
        Check(theme.TryRead(UICatalog.Get(UIProperty.Fill), "$Accent", out UIValue red, out _) && red.X == 1.0f && red.Y == 0.0f, "its own token wins");
        Check(UIThemeEdit.SetToken(accent!, 3) is not null, "a colour token takes no number");
        Check(UIThemeEdit.AddStyle(data, theme, "Button.Big", "Button.Main", UIElementType.Text, out UIStyleData? big) is null && big!.Preview == UIElementType.Button, "a style takes its preview from its base");
        theme.Set(data);
        Check(UIThemeEdit.Set(theme, big!, "Hover", "Fill", "$Accent") is null && UIThemeEdit.Set(theme, big!, "Hover", "X", 3) is not null, "only styled properties");
        Check(theme.SourceOf("Button.Big", "Hover", "Fill") is { } own && own.Style == big && theme.SourceOf("Button.Big", "Normal", "Corners") is { } from && from.Style.Name != "Button.Big", "where a value comes from");
        Check(UIThemeEdit.SetBasedOn(theme, big!, "Button.Big") is not null, "a style isn't based on itself");
        Check(UIThemeEdit.RenameToken(data, accent!, "Brand") is null && big!.States["Hover"]["Fill"]!.GetValue<string>() == "$Brand" && data.Token("Accent") == accent, "a renamed token keeps its uses and its old name");
        Check(UIThemeEdit.RenameStyle(data, big!, "Button.Huge") is null && data.Style("Button.Big") == big, "a renamed style is found by its old name");
        Check(JsonNode.DeepEquals(UIThemeData.Parse(data.Write().ToJsonString()).Write(), data.Write()), "a theme survives a save");
        for (int i = 0; i < UITheme.MaximumStates; i++)
            Check(theme.TryState($"Own {i}", out _), "a state of its own");
        Check(!theme.TryState("One More", out _), "at most eight states of its own");
        Check(UICheck.Issues(parent, UITheme.Create(parent)).Count == 0, "the engine's look has no problems: " + string.Join("; ", UICheck.Issues(parent, UITheme.Create(parent))));
    }

    private static void TestUIDesignerEdit()
    {
        UIDocumentData document = new();
        UITheme theme = UITheme.Create(UIThemeData.CreateDefault());
        float Of(UIElementData element, string name) => element.Values[name]!.GetValue<float>();
        UIElementData box = AddUI(document, document.Root, UIElementType.Button, "Box");
        foreach ((string name, float value) in new[] { ("X", 100.0f), ("Y", 50.0f), ("Width", 200.0f), ("Height", 40.0f) })
            UIEdit.Set(document, box, string.Empty, name, value, theme);
        foreach (UIAnchor anchor in new[] { UIAnchor.Center, UIAnchor.End, UIAnchor.Stretch, UIAnchor.Start })
        {
            UIEdit.SetAnchor(box, false, anchor, 100.0f, 200.0f, 1920.0f);
            Check(Of(box, "X") == (anchor == UIAnchor.Center ? -760.0f : anchor == UIAnchor.End ? 1620.0f : 100.0f), $"anchor {anchor} keeps its place: {Of(box, "X")}");
            Check(anchor == UIAnchor.Stretch ? Of(box, "EndX") == 1620.0f : !box.Values.ContainsKey("EndX"), $"anchor {anchor} and the other edge");
            UIEdit.Drag(box, true, false, 10.0f, 10.0f, 200.0f);
            Check(Of(box, "X") == (anchor == UIAnchor.Center ? -750.0f : anchor == UIAnchor.End ? 1610.0f : 110.0f) && (anchor != UIAnchor.Stretch || Of(box, "EndX") == 1610.0f), $"a move with anchor {anchor}");
        }
        UIEdit.Drag(box, true, false, 0.0f, 50.0f, 200.0f);
        Check(Of(box, "Width") == 250.0f && Of(box, "X") == 110.0f, "the end edge resizes");
        UIEdit.Drag(box, true, false, 20.0f, 0.0f, 250.0f);
        Check(Of(box, "Width") == 230.0f && Of(box, "X") == 130.0f, "the start edge moves and resizes");
        UIEdit.Drag(box, true, false, 900.0f, 0.0f, 230.0f);
        Check(Of(box, "Width") == 1.0f, "never smaller than a pixel");

        UISlotData player = UIEdit.AddSlot(document, "Player");
        UIEdit.AddSlot(document, "Unused");
        UIElementData bar = AddUI(document, document.Root, UIElementType.Progress, "Bar");
        UIEdit.Bind(document, bar, "Value", "Player > Health.Fraction");
        Check(UIEdit.Wrap(document, new[] { bar, box }, UIElementType.Column, out UIElementData? group) is null && document.Root.Children.Single() == group && group!.Children[0] == box && group.Children[1] == bar, "wrapping keeps the order");
        Check(Of(group!, "X") == 1030.0f && !box.Values.ContainsKey("X"), $"the wrapper takes the place: {Of(group!, "X")}");
        Check(UIEdit.Wrap(document, new[] { document.Root }, UIElementType.Row, out _) is not null && UIEdit.Wrap(document, new[] { group!, box }, UIElementType.Row, out _) is not null, "only neighbours are wrapped");
        Check(UIEdit.SetType(document, group!, UIElementType.Grid) is null && group!.Children.Count == 2 && UIEdit.SetType(document, group, UIElementType.Text) is not null, "another container keeps its children");
        UIDocumentData made = UIEdit.Extract(document, group!);
        Check(made.Slot("Player") is not null && made.Slot("Unused") is null && !made.Root.Values.ContainsKey("X") && made.Root.Children.Count == 2, "a new document takes the slots it uses");
        UIDocumentData read = UIDocumentData.Parse(made.Write().ToJsonString());
        Check(JsonNode.DeepEquals(read.Write(), made.Write()), "it survives a save");
        string guid = new('a', 32);
        Check(UIEdit.UseDocument(document, group!, guid) is null && group!.Type == UIElementType.Document && group.Document == guid && group.Children.Count == 0 && group.Slots["Player"] == "Player" && Of(group, "X") == 1030.0f, "the document takes its place");
        Check(UIEdit.UseDocument(document, document.Root, guid) is not null, "the root is no document");
        Check(UIEdit.UsesOf(document, player) == 1, $"the nested slot counts as a use: {UIEdit.UsesOf(document, player)}");

        string inner = made.Root.Children[0].Id;
        Check(UIEdit.Override(group!, made, inner, "Text", "Other", theme) is null && group!.Overrides[inner]["Text"]!.GetValue<string>() == "Other", "override");
        Check(UIEdit.Override(group!, made, inner, "Columns", 2, theme) is not null && UIEdit.Override(group!, made, "nope", "Text", "x", theme) is not null, "bad overrides are refused");
        Check(UIEdit.Override(group!, made, inner, "Text", null) is null && group!.Overrides.Count == 0, "clearing the last override removes it");

        UIPreviewSource source = new(path => path.Members[^1] == "Fraction" ? 0.25f : null);
        UIPath.TryParse("Player > Health.Fraction", out UIPath? fraction);
        UIPath.TryParse("Player > Health.Nope", out UIPath? nope);
        Check(UIMembers.TryRead(source, fraction!, out object? shown) && shown is 0.25f && !UIMembers.TryRead(source, nope!, out _), "a preview reads through its source");
    }

    private static void TestUITemplate()
    {
        UITemplate text = UITemplate.Parse("{Player > Health.Value:0.0} {{x}} {oops");
        Check(text.Parts.Count(p => p.Path is not null) == 1 && text.Parts[0].Format == "0.0", "a template's path and format");
        Check(text.Plain.Contains("{x}") && text.Plain.Contains("oops"), $"the rest is text: {text.Plain}");
        Check(UIPath.TryParse("Self > A.B.C", out UIPath? path) && path.Members.Length == 3 && path.ToString() == "Self > A.B.C", "paths");
        Check(!UIPath.TryParse("Self", out _) && !UIPath.TryParse("> A", out _) && !UIPath.TryParse(null, out _), "not a path");
    }

    private static void TestUIAssets()
    {
        AssetPipeline pipeline = new(Path.GetTempPath());
        UIAssets.Register(pipeline);
        FontAssets.Register(pipeline);
        Check(pipeline.CanImport("Assets/A.xui") && pipeline.CanImport("Assets/A.xut") && pipeline.CanImport("Assets/A.ttf"), "UI files are built");
        Check(FontAssets.Problem(new byte[] { 1, 2, 3 }) is not null && FontAssets.Problem("OTTO............"u8.ToArray()) is not null, "only TrueType fonts");
    }
}
