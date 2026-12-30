// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Create and open UI Documents and UI Themes: the Scene > Assets buttons and the Navigator's background entries.
    public static class UICommands
    {
        private const string DocumentTip = "Create a UI Document (.xui): a screen, a HUD or a part of one, in the Navigator's folder";
        private const string ThemeTip = "Create a UI Theme (.xuw): the colors, fonts and styles of UI Documents, in the Navigator's folder";

        [ToolButton("Create UI Document", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.UIDocument), Priority = 43, Validate = nameof(HasProject), Tooltip = DocumentTip)]
        [ContextMenuButton("Create UI Document", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.UIDocument), Priority = 43, Validate = nameof(HasProject), Tooltip = DocumentTip)]
        public static void CreateUIDocument() => AssetCreate.UIDocument(ChoreoCommands.Folder);

        [ToolButton("Create UI Theme", OpensUI = true, Category = "Scene", Group = "Assets", Icon = nameof(Icon.UITheme), Priority = 44, Validate = nameof(HasProject), Tooltip = ThemeTip)]
        [ContextMenuButton("Create UI Theme", Sources = "navigator", Category = "Scene", Group = "Assets", Icon = nameof(Icon.UITheme), Priority = 44, Validate = nameof(HasProject), Tooltip = ThemeTip)]
        public static void CreateUITheme() => AssetCreate.UITheme(ChoreoCommands.Folder);

        [ToolValidator]
        public static ToolUsability HasProject() => ProjectService.Assets is not null ? ToolUsability.Usable : ToolUsability.Unusable;

        public static void Open(string path)
        {
            Selection.Set(new AssetRef(path));
            if (UIAssetFiles.IsTheme(path))
                UIThemeEditorPanel.Open(path);
            else
                UIDesignerPanel.Open(path);
        }
    }
}
