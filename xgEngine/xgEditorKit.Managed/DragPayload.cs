// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

namespace xg.editor
{
    // Items being dragged between panels: Hierarchy rows onto Inspector fields, Navigator assets into the Scene view, the
    // Hierarchy and asset fields. The source sets them when a drag starts and releases them when the mouse button comes
    // up over nothing of its own; a target that sees a released payload under the mouse takes it. A released payload no
    // one takes is dropped two frames later. The shell ends panel drags itself (UpdateMouse), because the panel a drag came
    // from may be folded or behind another tab by then. While dragging, the target under the mouse claims the frame with Hover, and
    // the shell's ghost chip shows what a release would do there.
    public static class DragPayload
    {
        private static int _frame;
        private static int _releasedAt = -1;
        private static int _hoverFrame = -10;
        private static bool _betweenPanels;

        public static object[]? Items { get; private set; }
        public static string Source { get; private set; } = string.Empty;
        public static bool IsDragging => Items is not null && _releasedAt < 0;
        public static bool IsDropping => Items is not null && _releasedAt >= 0;

        // The ghost chip: drawn by the shell for payloads that ask for it (the Hierarchy draws its own row ghost).
        public static bool ShowGhost { get; private set; }
        public static string Label { get; private set; } = string.Empty;
        public static Icon Icon { get; private set; } = Icon.File;
        public static Color32? IconColor { get; private set; }
        public static Texture? Thumbnail { get; private set; }

        // Counts calls to Tick (one a frame).
        public static int Frame => _frame;

        // Test hooks aim a payload at a kind of target ("scene", "hierarchy", "field") without a real mouse.
        public static string? TestTarget { get; set; }

        // The asset items of the payload.
        public static IEnumerable<AssetRef> Assets => Items?.OfType<AssetRef>() ?? Enumerable.Empty<AssetRef>();

        // The single asset being dragged, or null.
        public static AssetRef? Asset => Items is { Length: 1 } items && items[0] is AssetRef asset ? asset : null;

        // The latest claim by a target under the mouse (this frame or the one before), or null.
        public static string? HoverText => _frame - _hoverFrame <= 1 ? _hoverText : null;
        public static bool HoverValid => _hoverValid;
        public static object? HoverOwner => _frame - _hoverFrame <= 1 ? _hoverOwner : null;

        private static string? _hoverText;
        private static bool _hoverValid;
        private static object? _hoverOwner;

        // betweenPanels: folded panels and tabs open under the mouse, and the shell releases or cancels the drag.
        public static void Begin(string source, object[] items, bool betweenPanels = false)
        {
            _betweenPanels = betweenPanels;
            Source = source;
            Items = items;
            _releasedAt = -1;
            _hoverFrame = -10;
            ShowGhost = false;
            Label = string.Empty;
            Thumbnail = null;
            IconColor = null;
        }

        // Begins a drag that the shell draws a ghost chip for.
        public static void Begin(string source, object[] items, string label, Icon icon, Color32? iconColor = null, Texture? thumbnail = null, bool betweenPanels = false)
        {
            Begin(source, items, betweenPanels);
            ShowGhost = true;
            Label = label;
            Icon = icon;
            IconColor = iconColor;
            Thumbnail = thumbnail;
        }

        public static void Release()
        {
            if (Items is not null)
                _releasedAt = _frame;
        }

        public static void Cancel()
        {
            Items = null;
            _releasedAt = -1;
            _hoverFrame = -10;
            ShowGhost = false;
            Thumbnail = null;
        }

        public static object[]? Take()
        {
            object[]? items = Items;
            Cancel();
            return items;
        }

        // A target under the mouse says what a release would do there (valid) or why it's refused.
        public static void Hover(object owner, string text, bool valid)
        {
            _hoverOwner = owner;
            _hoverText = text;
            _hoverValid = valid;
            _hoverFrame = _frame;
        }

        // Once a frame from the shell, before the panels draw.
        public static void UpdateMouse()
        {
            if (_betweenPanels && IsDragging)
            {
                if (Gui.KeyPressed(Key.Escape, false))
                    Cancel();
                else if (!Gui.MouseDown(0))
                    Release();
            }
            ImUI.SetItemDrag(_betweenPanels && IsDragging);
        }

        // Once a frame (ScriptEntry.Update).
        public static void Tick()
        {
            _frame++;
            if (_releasedAt >= 0 && _frame - _releasedAt > 2)
                Cancel();
        }
    }
}
