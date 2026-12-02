// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Tools ribbon View > Tool Windows: shows or hides every dismounted tool palette at once.
    public static class ToolPaletteCommands
    {
        [ToolToggle("Show Palettes", Category = PanelTools.Category, Group = PanelTools.Group, Icon = nameof(Icon.Dismount), Priority = 10000,
            AllowLocked = true, State = nameof(PalettesShown), Tooltip = "Show or hide every dismounted tool palette; hidden palettes stay dismounted")]
        public static bool ShowPalettes(bool requested)
        {
            ToolsPanel? panel = ImUI.RegisteredPanels.OfType<ToolsPanel>().FirstOrDefault();
            panel?.SetPalettesVisible(requested);
            return panel?.PalettesVisible ?? requested;
        }

        public static bool PalettesShown() => ImUI.RegisteredPanels.OfType<ToolsPanel>().FirstOrDefault()?.PalettesVisible ?? true;
    }
}
