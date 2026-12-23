// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // The folder of a built game. A build lists the files it wrote in gamefiles.json, so the next one can replace them and
    // keep what the game or the user added, such as saves.
    public static class GameFolder
    {
        public const string ListName = "gamefiles.json";
        public const string BinName = "bin";
        public const string LogName = "player.log";
        private const string FilesKey = "files";
        private const string PreviousSuffix = ".previous";

        // Folders a game from before gamefiles.json has only its own files in.
        private static readonly string[] _ownFolders = { BinName + "/", "data/", "engine/", "licenses/" };

        private static StringComparer PathComparer => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        // Relative paths with forward slashes, sorted.
        public static List<string> Files(string folder) =>
            Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

        // Lists every file in a folder that was just put together. Call it before KeepOthers.
        public static void WriteList(string folder)
        {
            JsonArray files = new();
            foreach (string file in Files(folder).Where(f => f != ListName).Append(ListName))
                files.Add(file);
            JSONFile.Write(Path.Combine(folder, ListName), new JsonObject { [FilesKey] = files });
        }

        // The files in a built game's folder that the build didn't write.
        public static List<string> Others(string folder)
        {
            HashSet<string>? own = ReadList(folder);
            return Files(folder).Where(f => !PathComparer.Equals(f, LogName) && !PathComparer.Equals(f, ListName)
                && (own is not null ? !own.Contains(f) : !_ownFolders.Any(o => f.StartsWith(o, StringComparison.OrdinalIgnoreCase)))).ToList();
        }

        // Copies those files from the last build into the new one. Returns the ones left out, because the new build has a file
        // or a folder of its own there. DLLs next to the program that are now in bin are left out too, as the game would load
        // them instead; without a list they are the last build's own, from before there was a bin folder.
        public static List<string> KeepOthers(string from, string to)
        {
            List<string> left = new();
            bool listed = ReadList(from) is not null;
            foreach (string file in Others(from))
            {
                string target = Path.Combine(to, file);
                if (!file.Contains('/') && File.Exists(Path.Combine(to, BinName, file)))
                {
                    if (listed)
                        left.Add(file);
                    continue;
                }
                if (File.Exists(target) || Directory.Exists(target) || HasFileAsFolder(to, file))
                {
                    left.Add(file);
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(from, file), target);
            }
            return left;
        }

        // Puts back the last build when an earlier swap was interrupted halfway.
        public static void Recover(string folder)
        {
            string previous = folder + PreviousSuffix;
            if (Directory.Exists(previous) && !Directory.Exists(folder) && IsBuilt(previous))
                Directory.Move(previous, folder);
        }

        // Moves the new build into place. The last one stays until that worked. Returns the folder it's still in when it
        // couldn't be deleted, or null.
        public static string? Swap(string work, string folder)
        {
            if (!Directory.Exists(folder))
            {
                Directory.Move(work, folder);
                return null;
            }
            string previous = folder + PreviousSuffix;
            if (Directory.Exists(previous))
            {
                if (!IsBuilt(previous))
                    throw new IOException($"{previous} is in the way; move it and build again");
                Directory.Delete(previous, true);
            }
            try
            {
                Directory.Move(folder, previous);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"{folder} is in use; close the game and anything else open in it, and build again", e);
            }
            try
            {
                Directory.Move(work, folder);
            }
            catch
            {
                Directory.Move(previous, folder);
                throw;
            }
            try
            {
                Directory.Delete(previous, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return previous;
            }
            return null;
        }

        public static bool IsBuilt(string folder) =>
            File.Exists(Path.Combine(folder, "gameconfig.json")) && File.Exists(Path.Combine(folder, "data", GameSettingsFile.FileName));

        // Null without a readable list.
        private static HashSet<string>? ReadList(string folder)
        {
            string path = Path.Combine(folder, ListName);
            if (!File.Exists(path))
                return null;
            try
            {
                return JsonNode.Parse(File.ReadAllText(path))?[FilesKey] is JsonArray files
                    ? files.Select(f => f?.GetValue<string>() ?? string.Empty).ToHashSet(PathComparer)
                    : null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return null;
            }
        }

        private static bool HasFileAsFolder(string root, string file)
        {
            for (int slash = file.IndexOf('/'); slash >= 0; slash = file.IndexOf('/', slash + 1))
                if (File.Exists(Path.Combine(root, file[..slash])))
                    return true;
            return false;
        }
    }
}
