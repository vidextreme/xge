// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Navigate", Width = 170.0f, Priority = 7, Tooltip = "Move the Scene view's camera")]
[assembly: ToolGroup("Scene", "Views", Width = 170.0f, Priority = 8, Collapsed = true, Tooltip = "Look at the scene along an axis")]

namespace xgEditor.CoreCLR
{
    // Scene view camera commands. Their shortcuts work while the Scene view has focus (keypad: 1 front, 3 right, 7 top,
    // with Ctrl the opposite side; 5 toggles Isometric). Fly navigation (right button + W/A/S/D/Q/E) and Alt+drag live in ScenePanel.
    public static class SceneNavigationCommands
    {
        private static ScenePanel? Scene => ImUI.RegisteredPanels.OfType<ScenePanel>().FirstOrDefault(p => p.IsOpen);

        [ToolButton("Frame Selected", Shortcut = "F", ShortcutContext = "Scene", Category = "Scene", Group = "Navigate", Icon = nameof(Icon.Camera),
            Priority = 10, Validate = nameof(CanFrame), Tooltip = "Move the Scene view's camera to the selected actors")]
        public static void FrameSelected() => Scene?.FrameSelection();

        [ToolToggle("Isometric", Shortcut = "Keypad5", ShortcutContext = "Scene", Category = "Scene", Group = "Navigate", Icon = nameof(Icon.Mesh),
            Priority = 20, State = nameof(IsIsometric), Validate = nameof(HasScene),
            Tooltip = "Orthographic projection with no perspective; from a free angle it turns the view to the isometric angle")]
        public static bool Isometric(bool requested)
        {
            Scene?.SetOrthographic(requested);
            return Scene?.Orthographic ?? false;
        }

        public static bool IsIsometric() => Scene?.Orthographic ?? false;

        [ToolButton("Front View", Shortcut = "Keypad1", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 10,
            Validate = nameof(HasScene), Tooltip = "Look from -Z toward +Z")]
        public static void FrontView() => Scene?.LookFrom(ScenePanel.AxisView.Front);

        [ToolButton("Back View", Shortcut = "Ctrl+Keypad1", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 11,
            Validate = nameof(HasScene), Tooltip = "Look from +Z toward -Z")]
        public static void BackView() => Scene?.LookFrom(ScenePanel.AxisView.Back);

        [ToolButton("Right View", Shortcut = "Keypad3", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 12,
            Validate = nameof(HasScene), Tooltip = "Look from +X toward -X")]
        public static void RightView() => Scene?.LookFrom(ScenePanel.AxisView.Right);

        [ToolButton("Left View", Shortcut = "Ctrl+Keypad3", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 13,
            Validate = nameof(HasScene), Tooltip = "Look from -X toward +X")]
        public static void LeftView() => Scene?.LookFrom(ScenePanel.AxisView.Left);

        [ToolButton("Top View", Shortcut = "Keypad7", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 14,
            Validate = nameof(HasScene), Tooltip = "Look down from +Y")]
        public static void TopView() => Scene?.LookFrom(ScenePanel.AxisView.Top);

        [ToolButton("Bottom View", Shortcut = "Ctrl+Keypad7", ShortcutContext = "Scene", Category = "Scene", Group = "Views", Priority = 15,
            Validate = nameof(HasScene), Tooltip = "Look up from -Y")]
        public static void BottomView() => Scene?.LookFrom(ScenePanel.AxisView.Bottom);

        [ToolValidator]
        public static ToolUsability HasScene() => Scene is null ? ToolUsability.Unusable : ToolUsability.Usable;

        [ToolValidator]
        public static ToolUsability CanFrame() => Scene is not null && (Selection.Actors.Count > 0 || Selection.Groups.Count > 0) ? ToolUsability.Usable : ToolUsability.Unusable;
    }
}
