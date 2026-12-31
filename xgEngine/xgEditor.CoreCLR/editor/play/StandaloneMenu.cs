// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The menu of the chevron beside the toolbar's Play Standalone button.
    public sealed class StandaloneMenu : IContextMenuTool
    {
        private const string Source = "toolbar.standalone";

        // Test hook: XG_UI_TEST_STANDALONE_MENU opens the menu after that many frames.
        internal static readonly ArrowMenu Arrow = new("##standalone_menu", Source, "XG_UI_TEST_STANDALONE_MENU");

        // Why a game can't start now, or null.
        public static string? Blocked =>
            StandaloneLauncher.CanLaunch ? null
            : ProjectService.Current is null ? "Open a project to play standalone" : "Build the scripts to play standalone";

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context)
        {
            string? blocked = Blocked;
            menu.Item("Play Standalone", Icon.PlayWindow, () => StandaloneLauncher.Launch(), enabled: blocked is null,
                tooltip: blocked ?? "Start the game in its own process", shortcut: ContextMenu.ShortcutOf(PlayCommands.StandaloneId));
            menu.Item("Play and Wait for Debugger", Icon.Code, StandaloneDebug.Launch, enabled: blocked is null,
                tooltip: blocked ?? "Debug Standalone: start the game and wait for a C# debugger before any script runs",
                shortcut: ContextMenu.ShortcutOf(PlayCommands.DebugStandaloneId));
        }
    }
}
