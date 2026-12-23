// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace xgEditor.CoreCLR
{
    // "Play <Name>.desktop", for file managers that don't start programs themselves (on Windows the .exe is enough). It
    // starts the game next to it, so the folder can move. Launchers that don't pass the shortcut's own path (%k) get the
    // folder the game was built into.
    // The icon is found by its full path, so a game that moved shows a general one.
    internal static partial class GameShortcut
    {
        // The game's icon, next to it. Its windows use it too (xge.cpp).
        public const string IconName = "icon.png";

        // work is the folder the game is packed in, folder the one it ends up in.
        // Returns the shortcut's file name.
        [SupportedOSPlatform("linux")]
        public static string Write(GameBuildPlan plan, string work, string folder)
        {
            ProjectInfo project = plan.Project;
            string builtInto = PlainPath().IsMatch(folder) ? $" [ -x \\\"\\$d/{project.Name}\\\" ] || d='{folder}';" : string.Empty;
            string text = $"""
                [Desktop Entry]
                Type=Application
                Name={plan.Settings.WindowTitle.ReplaceLineEndings(" ").Replace("\\", "\\\\")}
                Exec=sh -c "d=\\$(dirname \\"\\$0\\");{builtInto.Replace("\\\"", "\\\\\"").Replace("\\$", "\\\\$")} cd \\"\\$d\\" && exec ./{project.Name}" %k
                Icon={(File.Exists(Path.Combine(work, IconName)) ? Path.Combine(folder, IconName).Replace("\\", "\\\\") : "applications-games")}
                Terminal={(plan.Profile.Console ? "true" : "false")}
                Categories=Game;

                """;
            string name = $"Play {project.Name}.desktop";
            string path = Path.Combine(work, name);
            File.WriteAllText(path, text.ReplaceLineEndings("\n"));
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            return name;
        }

        // Paths that need no quoting inside the shortcut's command.
        [GeneratedRegex(@"^[\w/ .+-]+$")]
        private static partial Regex PlainPath();
    }
}
