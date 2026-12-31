// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The menu of the arrow beside the toolbar's Play button: how the game is shown while it plays.
    public sealed class GameViewMenu : IContextMenuTool
    {
        private const string Source = "toolbar.gameview";

        // Test hook: XG_UI_TEST_GAME_VIEW_MENU opens the menu after that many frames.
        internal static readonly ArrowMenu Arrow = new("##game_view_menu", Source, "XG_UI_TEST_GAME_VIEW_MENU");

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            menu.Custom(18.0f, (draw, rect) => draw.Text(new Vector2(rect.min.x + 4.0f, rect.min.y + 1.0f), Style.Color(StyleColor.TextDim), "Game View"));
            Choice(menu, GameViewMode.Normal, Icon.Game, "The game plays in the Game panel where it is");
            Choice(menu, GameViewMode.Expanded, Icon.WinMaximize, "The Game panel fills the editor below the play buttons");
            Choice(menu, GameViewMode.Fullscreen, Icon.Fullscreen, "The game covers the whole screen");
        }

        private static void Choice(ContextMenu menu, GameViewMode mode, Icon icon, string tooltip) =>
            menu.Choice(mode.ToString(), icon, GameView.Mode == mode, () => GameView.Mode = mode, tooltip: tooltip);
    }
}
