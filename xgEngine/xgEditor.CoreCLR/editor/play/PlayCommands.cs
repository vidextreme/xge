// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

[assembly: ToolGroup("Scene", "Play", Width = 170.0f, Priority = 6, Tooltip = "Play the game in the editor or as its own process")]

namespace xgEditor.CoreCLR
{
    // The toolbar's play buttons as commands, so they have shortcuts: F5 plays, pauses and resumes, F6 steps one frame
    // while paused, F7 stops (all three also while the Game view has focus), F8 starts a standalone player,
    // Shift+F8 one that waits for a debugger.
    public static class PlayCommands
    {
        public const string PlayPauseId = "xgEditor.CoreCLR.PlayCommands.PlayPause";
        public const string StepId = "xgEditor.CoreCLR.PlayCommands.StepOneFrame";
        public const string StopId = "xgEditor.CoreCLR.PlayCommands.Stop";
        public const string StandaloneId = "xgEditor.CoreCLR.PlayCommands.PlayStandalone";
        public const string DebugStandaloneId = "xgEditor.CoreCLR.PlayCommands.DebugStandalone";

        [ToolButton("Play / Pause", Shortcut = "F5", ShortcutInPlay = true, Category = "Scene", Group = "Play", Icon = nameof(Icon.Play), Priority = 10,
            Tooltip = "Play in the editor; while playing, pause, and while paused, resume")]
        public static void PlayPause() => PlayMode.TogglePlayPause();

        [ToolButton("Step One Frame", Shortcut = "F6", ShortcutInPlay = true, Category = "Scene", Group = "Play", Icon = nameof(Icon.Play), Priority = 12,
            Validate = nameof(IsPaused), Tooltip = "Run one game frame while paused")]
        public static void StepOneFrame() => PlayMode.Step();

        [ToolValidator]
        public static ToolUsability IsPaused() => PlayMode.State == PlayState.Paused ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolButton("Stop", Shortcut = "F7", ShortcutInPlay = true, Category = "Scene", Group = "Play", Icon = nameof(Icon.Pause), Priority = 15,
            Validate = nameof(IsPlaying), Tooltip = "Stop playing and put the scene back the way it was")]
        public static void Stop() => PlayMode.Stop();

        [ToolValidator]
        public static ToolUsability IsPlaying() => PlayMode.IsActive ? ToolUsability.Usable : ToolUsability.Unusable;

        [ToolButton("Play Standalone", Shortcut = "F8", Category = "Scene", Group = "Play", Icon = nameof(Icon.PlayWindow), Priority = 20,
            Validate = nameof(CanLaunch), Tooltip = "Start the game in its own process, without the editor")]
        public static void PlayStandalone() => StandaloneLauncher.Launch();

        [ToolButton("Debug Standalone", Shortcut = "Shift+F8", Category = "Scene", Group = "Play", Icon = nameof(Icon.Code), Priority = 21,
            Validate = nameof(CanLaunch), Tooltip = "Start the game in its own process and wait for a C# debugger before any script runs; attaches Visual Studio when it has the project open")]
        public static void DebugStandalone() => StandaloneDebug.Launch();

        [ToolValidator]
        public static ToolUsability CanLaunch() => StandaloneLauncher.CanLaunch ? ToolUsability.Usable : ToolUsability.Unusable;

        // " (F5)" for a tooltip, or nothing when the command has no shortcut.
        public static string ShortcutSuffix(string id) =>
            Subsystem.Get<Tools>()?.Shortcuts.TextOf(id) is { Length: > 0 } text ? $" ({text})" : string.Empty;
    }
}
