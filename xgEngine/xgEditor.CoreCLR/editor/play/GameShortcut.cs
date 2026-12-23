// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace xgEditor.CoreCLR
{
    // "Play <Name>.desktop", for file managers that don't start programs themselves (on Windows the .exe is enough). It
    // starts the game next to it, so the folder can move. Launchers that don't pass the shortcut's own path (%k) get the
    // folder the game was built into.
    [SupportedOSPlatform("linux")]
    internal static partial class GameShortcut
    {
        // work is the folder the game is packed in, folder the one it ends up in.
        public static void Write(ProjectInfo project, string work, string folder)
        {
            string title = GameSettingsPage.Load(project.Root).WindowTitle;
            string builtInto = PlainPath().IsMatch(folder) ? $" [ -x \\\"\\$d/{project.Name}\\\" ] || d='{folder}';" : string.Empty;
            string text = $"""
                [Desktop Entry]
                Type=Application
                Name={(title.Length > 0 ? title : project.Name).ReplaceLineEndings(" ").Replace("\\", "\\\\")}
                Exec=sh -c "d=\\$(dirname \\"\\$0\\");{builtInto.Replace("\\\"", "\\\\\"").Replace("\\$", "\\\\$")} cd \\"\\$d\\" && exec ./{project.Name}" %k
                Icon=applications-games
                Terminal=false
                Categories=Game;

                """;
            string path = Path.Combine(work, $"Play {project.Name}.desktop");
            File.WriteAllText(path, text.ReplaceLineEndings("\n"));
            File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
        }

        // Paths that need no quoting inside the shortcut's command.
        [GeneratedRegex(@"^[\w/ .+-]+$")]
        private static partial Regex PlainPath();
    }
}
