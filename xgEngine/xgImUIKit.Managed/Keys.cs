// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.imui
{
    // Mirrors xg::imui::Key. Order is part of the ABI: append only.
    public enum Key
    {
        None = 0,
        Tab, Left, Right, Up, Down, PageUp, PageDown, Home, End, Delete, Backspace, Enter, Escape,
        // ApiVersion 41.
        A, C,
        // ApiVersion 42.
        B, D, E, F, G, H, I, J, K, L, M, N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
        Num0, Num1, Num2, Num3, Num4, Num5, Num6, Num7, Num8, Num9,
        F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12,
        Space, Insert, Minus, Equals, LeftBracket, RightBracket, Semicolon, Apostrophe, Comma, Period, Slash, Backslash, Grave,
        Keypad0, Keypad1, Keypad2, Keypad3, Keypad4, Keypad5, Keypad6, Keypad7, Keypad8, Keypad9,
    }

    // Mirrors xg::imui::MouseCursor (Gui.SetMouseCursor).
    public enum MouseCursor : int
    {
        Arrow = 0,
        Hand = 1,
        NotAllowed = 2,
        ResizeHorizontal = 3,
    }

    // Mirrors xg::imui::KeyModifiers.
    [Flags]
    public enum KeyModifiers : byte
    {
        None = 0,
        Ctrl = 1 << 0,
        Shift = 1 << 1,
        Alt = 1 << 2,
    }
}
