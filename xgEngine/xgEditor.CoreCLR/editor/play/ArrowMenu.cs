// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    // The menu of a small arrow beside a toolbar button. Its entries come from the IContextMenuTool of its source.
    internal sealed class ArrowMenu(string id, string source, string testVariable)
    {
        private readonly ContextMenuHost _host = new(id);
        private int _hookFrames = int.TryParse(Environment.GetEnvironmentVariable(testVariable), out int frames) ? frames : 0;
        private bool _open;
        private bool _pressed;
        private bool _closing;

        public bool IsOpen => _host.IsOpen;

        // The arrow's state this frame, before OnGUI. Pressing it closes an open menu like any click outside one, so that
        // press doesn't open it again.
        public void Press(Result hit)
        {
            bool pressed = (hit & Result.Active) != 0;
            if (pressed && !_pressed)
                _closing = IsOpen;
            _pressed = pressed;
            if (hit.Clicked() && !_closing)
                _open = true;
        }

        // Every frame, in the toolbar's ID scope; position is the menu's top left corner.
        public void OnGUI(Vector2 position)
        {
            if (_hookFrames > 0 && --_hookFrames == 0)
                _open = true;
            if (_open)
                _host.Open(new ContextMenuContext(source, [], null), position);
            _open = false;
            _host.MoveTo(position);
            _host.OnGUI();
        }
    }
}
