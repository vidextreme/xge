// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The menu of the toolbar's Layout button.
    public sealed class LayoutMenu : IContextMenuTool
    {
        private const string Source = "toolbar.layout";

        private static readonly ContextMenuHost _host = new("##layout_menu");
        private static bool _open;

        public static void Open() => _open = true;

        // Every frame, in the toolbar's ID scope; position is the menu's top left corner.
        public static void OnGUI(Vector2 position)
        {
            if (_open)
                _host.Open(new ContextMenuContext(Source, [], null), position);
            _open = false;
            _host.MoveTo(position);
            _host.OnGUI();
        }

        public ToolUsability OnContextMenu(ContextMenuContext context) =>
            context.Source == Source ? ToolUsability.Usable : ToolUsability.NotApplicable;

        public void OnContextMenuGUI(ContextMenu menu, ContextMenuContext context) =>
            menu.Item("Reset Layout", Icon.View, EditorLayout.Reset, tooltip: "Reopen the default panels and put every panel back in its place");
    }
}
