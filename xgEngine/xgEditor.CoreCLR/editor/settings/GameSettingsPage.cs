// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // What the game starts with, as the player runs it (ProjectSettings/Game.json): the scene it opens, its window and its icon.
    public sealed record GameProjectSettings(string StartScene, string WindowTitle, int WindowWidth, int WindowHeight, string StartsAs, string Icon);

    // Game: the Start Scene and the player's window. GameSettingsBuilder encodes them, with Physics and Rendering, into
    // Library/Data/GameSettings.xgs, which Play Standalone and the player build read.
    [ProjectSettingsPage("Game", Icon = "PlayWindow", Priority = 5, Id = Id, Tooltip = "The scene the game starts with and its window")]
    internal sealed class GameSettingsPage : ISettingsPage
    {
        public const string Id = "Game";
        public const string StartSceneKey = "startScene";
        public const string WindowTitleKey = "windowTitle";
        public const string IconKey = "icon";
        public const string WindowWidthKey = "windowWidth";
        public const string WindowHeightKey = "windowHeight";
        public const string StartsAsKey = "startsAs";
        public static readonly string[] StartsAsValues = { GameSettingsFile.StartsAsWindow, GameSettingsFile.StartsAsMaximised, GameSettingsFile.StartsAsFullscreen };
        public static readonly string[] StartsAsLabels = { "Window", "Maximised", "Fullscreen" };
        public const int MinWidth = 320;
        public const int MinHeight = 200;

        private sealed class Driver : SettingsFileDriver
        {
            public Driver(string path, string label) : base(path) => Label = label;

            public string Label { get; }
            public readonly AssetPicker StartScene = new();
            public readonly AssetPicker Icon = GameIcon.NewPicker();

            public override void Apply()
            {
                base.Apply();
                GameSettingsBuilder.Write();
            }
        }

        public static string PathOf(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", Id + ".json");

        public static GameProjectSettings Load(string projectRoot)
        {
            SettingsFile file = new(PathOf(projectRoot));
            return new GameProjectSettings(
                file.GetString(StartSceneKey),
                file.GetString(WindowTitleKey),
                Math.Max(file.GetInt(WindowWidthKey, GameSettingsFile.DefaultWidth), MinWidth),
                Math.Max(file.GetInt(WindowHeightKey, GameSettingsFile.DefaultHeight), MinHeight),
                StartsAsValues[StartsAsIndex(file.GetString(StartsAsKey))],
                file.GetString(IconKey));
        }

        public static int StartsAsIndex(string value) => Math.Max(Array.IndexOf(StartsAsValues, value), 0);

        public ISettingsDriver CreateDriver(SettingsPageContext context)
        {
            string path = context.DefaultPath(SettingsScope.Shared);
            return new Driver(path, context.Relative(path));
        }

        public IReadOnlyList<SettingsCard> Describe(ISettingsDriver data)
        {
            Driver driver = (Driver)data;
            SettingsFile file = driver.File;
            SettingsCard start = new SettingsCard("Start", SettingsScope.Shared, driver.Label)
            {
                Icon = Icon.PlayWindow,
                Description = "The scene the game opens first. Play Standalone and the player build start with it.",
            }
                .Add(new Setting(StartSceneKey, "Start Scene", () =>
                {
                    string guid = file.GetString(StartSceneKey);
                    if (driver.StartScene.Field(StartSceneKey, "Start Scene", "scene", ref guid))
                    {
                        if (guid.Length > 0)
                            file.Set(StartSceneKey, guid);
                        else
                            file.Remove(StartSceneKey);
                    }
                    Gui.Tooltip("The scene the game opens first (none = an empty world)");
                })
                {
                    Tooltip = "The scene the game opens first",
                    Keywords = "start scene initial first level xcs",
                    Validate = () => ValidateScene(file.GetString(StartSceneKey)),
                });
            SettingsCard window = new SettingsCard("Window", SettingsScope.Shared, driver.Label) { Icon = Icon.View }
                .Add(Setting.Text(WindowTitleKey, "Window Title",
                    () => file.GetString(WindowTitleKey),
                    value => SetOrRemove(file, WindowTitleKey, value.Trim()),
                    tooltip: "The game window's title (empty = the project name)",
                    keywords: "window title caption name"))
                .Add(new Setting(IconKey, "Icon", () =>
                {
                    string guid = file.GetString(IconKey);
                    if (driver.Icon.Field(IconKey, "Icon", GameIcon.Kind, ref guid))
                        SetOrRemove(file, IconKey, guid);
                    Gui.Tooltip(GameIcon.PickTip);
                    GameIcon.DrawPreviews("##icon_sizes", guid, KitGui.LabelWidth(MathF.Max(Gui.AvailableSize.x, 160.0f)));
                }) { Tooltip = GameIcon.PickTip, Keywords = "icon picture image exe taskbar window logo" })
                .Add(Setting.Int(WindowWidthKey, "Window Width",
                    () => file.GetInt(WindowWidthKey, GameSettingsFile.DefaultWidth),
                    value => file.Set(WindowWidthKey, value),
                    value => value < MinWidth ? $"At least {MinWidth}" : null,
                    "The game window's client width in pixels", "window width size resolution", "px"))
                .Add(Setting.Int(WindowHeightKey, "Window Height",
                    () => file.GetInt(WindowHeightKey, GameSettingsFile.DefaultHeight),
                    value => file.Set(WindowHeightKey, value),
                    value => value < MinHeight ? $"At least {MinHeight}" : null,
                    "The game window's client height in pixels", "window height size resolution", "px"))
                .Add(new Setting(StartsAsKey, "Starts As", () =>
                {
                    int index = StartsAsIndex(file.GetString(StartsAsKey));
                    if (Gui.Combo("Starts As", ref index, StartsAsLabels))
                        SetOrRemove(file, StartsAsKey, index == 0 ? string.Empty : StartsAsValues[index]);
                    Gui.Tooltip("How the game's window opens. Fullscreen covers the screen without a frame");
                }) { Tooltip = "How the game's window opens", Keywords = "window maximised maximized fullscreen borderless start" });
            return [start, window];
        }

        private static string? ValidateScene(string guid)
        {
            if (guid.Length == 0 || ProjectService.Assets is not { } assets)
                return null;
            string? path = assets.PathOf(guid);
            if (path is null)
                return "The scene is missing";
            return SceneAsset.IsScene(path) ? null : "Not a scene";
        }

        private static void SetOrRemove(SettingsFile file, string key, string value)
        {
            if (value.Length > 0)
                file.Set(key, value);
            else
                file.Remove(key);
        }
    }
}
