// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.imui;
using xg.math;

[assembly: xg.editor.ToolGroup("Scene", "History", Width = 190.0f, Priority = 1, Tooltip = "Undo and redo editor actions")]

namespace xg.editor
{
    public static class UndoCommands
    {
        private const float ReadoutHeight = 56.0f;

        // A panel with an undo of its own (the Choreo Graph Editor in play mode) returns it while it has the focus.
        public static Func<UndoSystem?>? Override { get; set; }

        private static UndoSystem? Current => Override?.Invoke() ?? Subsystem.Get<UndoSystem>();

        [ToolButton("Undo", Shortcut = "Ctrl+Z", Category = "Scene", Group = "History", Priority = 10, AllowLocked = true, Icon = "Undo",
            Validate = nameof(CanUndo), Tooltip = "Reverse the last action")]
        public static void Undo() => Current?.Undo();

        [ToolButton("Redo", Shortcut = "Ctrl+Shift+Z", Category = "Scene", Group = "History", Priority = 20, AllowLocked = true, Icon = "Redo",
            Validate = nameof(CanRedo), Tooltip = "Repeat the last undone action")]
        public static void Redo() => Current?.Redo();

        [ToolValidator]
        public static ToolUsability CanUndo() => Current is { CanUndo: true } ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolValidator]
        public static ToolUsability CanRedo() => Current is { CanRedo: true } ? ToolUsability.Usable : ToolUsability.Unusable;

        // The action Undo would reverse and its scope, under the buttons.
        [ToolGUI(Label = "Last Action", Category = "Scene", Group = "History", Priority = 30, Icon = "Clock")]
        public static void LastAction()
        {
            UndoSystem? undo = Subsystem.Get<UndoSystem>();
            UndoEntry? entry = undo is { Cursor: > 0 } ? undo.Entries[undo.Cursor - 1] : null;
            float width = System.Math.Max(Gui.AvailableSize.x, 60.0f);
            using CanvasScope canvas = Gui.Canvas("##undo_last_action", new Vector2(width, ReadoutHeight));
            Painter draw = canvas.Draw;
            Color32 dim = Style.Color(StyleColor.TextDim);
            string head = entry is null ? "Last action" : $"Last action · {entry.Time:HH:mm:ss}";
            draw.Text(new Vector2(2.0f, 2.0f), dim, head);
            string label = entry?.Label ?? (undo is { Entries.Count: > 0 } ? "Initial State" : "Nothing yet");
            draw.Text(new Vector2(2.0f, 20.0f), entry is null ? dim : Style.Color(StyleColor.Text), Fit(label, width - 4.0f));
            if (entry is not null)
                Gui.Tooltip($"{entry.Label}\n{entry.Scope.Display}\n{entry.Time:yyyy-MM-dd HH:mm:ss}");
            if (entry is not null)
                draw.Text(new Vector2(2.0f, 38.0f), Style.Color(StyleColor.Accent), Fit(entry.Scope.Display, width - 4.0f));
        }

        private static string Fit(string text, float maxWidth)
        {
            if (Gui.MeasureText(text).x <= maxWidth)
                return text;
            for (int length = text.Length - 1; length > 0; length--)
            {
                string cut = text[..length] + "...";
                if (Gui.MeasureText(cut).x <= maxWidth)
                    return cut;
            }
            return "...";
        }
    }
}
