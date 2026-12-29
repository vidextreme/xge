// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // ProjectSettings/UI.json. Reference 0 = 1920 x 1080.
    public sealed record UIProjectSettings(string Theme, int ReferenceWidth, int ReferenceHeight, string[] FallbackFonts)
    {
        public const int MaxFonts = 6;

        public static UIProjectSettings Load(string projectRoot) => UISettingsPage.Load(projectRoot);

        // Null leaves a value as it is; an empty theme is the engine's own look.
        public static void Save(string projectRoot, string? theme, int? width, int? height, IReadOnlyList<string>? fonts)
        {
            SettingsFile file = new(UISettingsPage.PathOf(projectRoot));
            if (theme is not null)
                UISettingsPage.SetOrRemove(file, UISettingsPage.ThemeKey, theme);
            if (width is { } wide)
                file.Set(UISettingsPage.WidthKey, wide);
            if (height is { } high)
                file.Set(UISettingsPage.HeightKey, high);
            if (fonts is not null)
                UISettingsPage.SetOrRemove(file, UISettingsPage.FontsKey, string.Join(',', fonts));
            AssetUndo.File("Edit UI Settings", file.Path, () => file.Apply(), () => GameSettingsBuilder.Write());
            GameSettingsBuilder.Write();
        }

        // For GameSettings.xgs; empty when nothing differs from the engine's own.
        public string ToJSON() => Theme.Length == 0 && FallbackFonts.Length == 0 && ReferenceWidth == 1920 && ReferenceHeight == 1080 ? string.Empty
            : new JsonObject { ["theme"] = Theme, ["referenceWidth"] = ReferenceWidth, ["referenceHeight"] = ReferenceHeight, ["fallbackFonts"] = string.Join(',', FallbackFonts) }.ToJsonString();
    }

    [ProjectSettingsPage("UI", Icon = "UIDocument", Priority = 30, Id = Id, Tooltip = "The theme and size UI Documents use unless they say otherwise")]
    internal sealed class UISettingsPage : ISettingsPage
    {
        public const string Id = "UI";
        public const string ThemeKey = "theme";
        public const string WidthKey = "referenceWidth";
        public const string HeightKey = "referenceHeight";
        public const string FontsKey = "fallbackFonts";

        private static (string Root, long Stamp, UIProjectSettings Settings)? _loaded;

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker Theme = new();
            public readonly AssetPicker[] Fonts = Enumerable.Range(0, UIProjectSettings.MaxFonts).Select(_ => new AssetPicker()).ToArray();

            public override void Apply()
            {
                base.Apply();
                GameSettingsBuilder.Write();
            }
        }

        public static string PathOf(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public static UIProjectSettings Load(string projectRoot)
        {
            string path = PathOf(projectRoot);
            long stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks : 0;
            if (_loaded is { } known && known.Root == projectRoot && known.Stamp == stamp)
                return known.Settings;
            SettingsFile file = new(path);
            UIProjectSettings settings = new(file.GetString(ThemeKey), file.GetInt(WidthKey, 1920), file.GetInt(HeightKey, 1080), FontsOf(file));
            _loaded = (projectRoot, stamp, settings);
            return settings;
        }

        private static string[] FontsOf(SettingsFile file) => file.GetString(FontsKey).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsFile file = driver.File;
            SettingsCard look = new SettingsCard("Look", SettingsScope.Shared, driver.Label) { Icon = Icon.UITheme, Description = "What a UI Document without a theme of its own uses." }
                .Add(new Setting(ThemeKey, "Default Theme", () =>
                {
                    string guid = file.GetString(ThemeKey);
                    if (driver.Theme.Field(ThemeKey, "Default Theme", "uitheme", ref guid))
                        SetOrRemove(file, ThemeKey, guid);
                    Gui.Tooltip("None = the engine's own look");
                }) { Tooltip = "The UI Theme (.xut) of documents that don't pick one", Keywords = "theme style look xut" });
            for (int i = 0; i < UIProjectSettings.MaxFonts; i++)
            {
                int index = i;
                look.Add(new Setting($"{FontsKey}{i}", $"Fallback Font {i + 1}", () =>
                {
                    List<string> fonts = FontsOf(file).ToList();
                    string guid = index < fonts.Count ? fonts[index] : string.Empty;
                    if (!driver.Fonts[index].Field($"{FontsKey}{index}", $"Fallback Font {index + 1}", "font", ref guid))
                        return;
                    while (fonts.Count <= index)
                        fonts.Add(string.Empty);
                    fonts[index] = guid;
                    SetOrRemove(file, FontsKey, string.Join(',', fonts.Where(f => f.Length > 0)));
                }) { Tooltip = "Tried in this order when a text's own font lacks a letter", Keywords = "font fallback language letters" });
            }
            SettingsCard size = new SettingsCard("Reference Size", SettingsScope.Shared, driver.Label) { Icon = Icon.UIDocument, Description = "The screen size documents are made for. Other sizes scale to fit." }
                .Add(Setting.Int(WidthKey, "Width", () => file.GetInt(WidthKey, 1920), value => file.Set(WidthKey, value), value => value < 320 ? "At least 320" : null, "The width documents are made for", "reference width resolution", "px"))
                .Add(Setting.Int(HeightKey, "Height", () => file.GetInt(HeightKey, 1080), value => file.Set(HeightKey, value), value => value < 200 ? "At least 200" : null, "The height documents are made for", "reference height resolution", "px"));
            return new[] { look, size };
        }

        public static void SetOrRemove(SettingsFile file, string key, string value)
        {
            if (value.Length > 0)
                file.Set(key, value);
            else
                file.Remove(key);
        }
    }
}
