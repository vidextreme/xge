// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    // Commands on the panel the user works in: the focused one, or the last focused one while the ribbon that holds the
    // buttons has the focus.
    public static class PanelCommands
    {
        public const string FullscreenId = "xgEditor.CoreCLR.PanelCommands.ToggleFullscreen";

        private static Panel? _panel;

        // Every frame in a GUI callback, before the shortcuts are read.
        public static void TrackFocus()
        {
            if (ImUI.FocusedPanel is Panel focused && (focused.IsFullscreen || focused is not (ToolsPanel or ToolPalettePanel or GameCover)))
                _panel = focused;
        }

        [ToolButton("Fullscreen Panel", Shortcut = "Shift+F11", ShortcutInPlay = true, Category = PanelTools.Category, Group = PanelTools.Group,
            Icon = nameof(Icon.Fullscreen), Priority = 10010, AllowLocked = true,
            Tooltip = "Fill the window with the focused docked panel, or put the panels back. While playing, switches the game between its big view and the editor")]
        public static void ToggleFullscreen()
        {
            if (GameView.Toggle(_panel))
                return;
            if (_panel is { IsOpen: true } panel)
                panel.SetFullscreen(!panel.IsFullscreen);
        }
    }
}
