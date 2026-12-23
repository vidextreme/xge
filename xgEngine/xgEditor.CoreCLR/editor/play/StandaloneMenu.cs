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

        private static readonly ContextMenuHost _host = new("##standalone_menu");
        // Test hook: opens the menu after that many frames.
        private static int _hookFrames = int.TryParse(Environment.GetEnvironmentVariable("XG_UI_TEST_STANDALONE_MENU"), out int frames) ? frames : 0;
        private static bool _open;
        private static bool _pressed;
        private static bool _closing;

        // Why a game can't start now, or null.
        public static string? Blocked =>
            StandaloneLauncher.CanLaunch ? null
            : ProjectService.Current is null ? "Open a project to play standalone" : "Build the scripts to play standalone";

        public static bool IsOpen => _host.IsOpen;

        // The chevron's state this frame, before OnGUI. Pressing it closes an open menu like any click outside one, so
        // that press doesn't open it again.
        public static void Chevron(Result hit)
        {
            bool pressed = (hit & Result.Active) != 0;
            if (pressed && !_pressed)
                _closing = IsOpen;
            _pressed = pressed;
            if (hit.Clicked() && !_closing)
                _open = true;
        }

        // Every frame, in the toolbar's ID scope; position is the menu's top left corner.
        public static void OnGUI(Vector2 position)
        {
            if (_hookFrames > 0 && --_hookFrames == 0)
                _open = true;
            if (_open)
                _host.Open(new ContextMenuContext(Source, [], null), position);
            _open = false;
            _host.MoveTo(position);
            _host.OnGUI();
        }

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
