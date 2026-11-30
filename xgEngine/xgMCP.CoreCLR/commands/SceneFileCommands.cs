// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // scene_file, and the checkpoints scene_edit takes before it changes anything.
    internal static class SceneFileCommands
    {
        private const int MaxCheckpoints = 20;
        private const string Folder = "MCP.checkpoints";

        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("scene_file",
                "Creates, opens, saves or restores scenes. Unsaved changes are kept unless discard is true. restore opens a checkpoint taken by scene_edit as a new scene file next to the original.",
                CommandKind.SceneEdit, MCPTool.Arguments(
                    ("action", "string", "new, open, save, save_as or restore."),
                    ("path", "string", "The scene for open and save_as: Assets/....xcs"),
                    ("checkpoint", "string", "The checkpoint for restore."),
                    ("discard", "boolean", "new, open, restore: drop unsaved changes of the open scenes (default false)."),
                    ("overwrite", "boolean", "save_as: replace an existing file (default false).")),
                Run) { Preview = Preview });
        }

        public static void RequireEditing()
        {
            if (PlayMode.IsActive)
                throw new MCPException("The editor is in play mode. Scenes can only be changed after it stops.");
        }

        // Writes the scene as it is now, unsaved work included, and returns the checkpoint's name.
        public static string Checkpoint(EditorScene scene)
        {
            string directory = Directory.CreateDirectory(Path.Combine(ProjectService.Current!.Root, "UserSettings", Folder)).FullName;
            string stem = new(scene.Name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
            string name = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{stem}";
            SceneAsset asset = SceneManager.Capture(scene);
            asset.Meta = scene.Meta?.DeepClone().AsObject();
            File.WriteAllText(Path.Combine(directory, name + SceneAsset.Extension), asset.ToJSON());
            foreach (string old in Directory.GetFiles(directory, "*" + SceneAsset.Extension).OrderDescending(StringComparer.Ordinal).Skip(MaxCheckpoints))
                File.Delete(old);
            return name;
        }

        public static bool IsDirty(EditorScene scene) => SceneManager.Capture(scene).ContentJSON() != scene.Snapshot;

        private static string Preview(MCPArguments arguments)
        {
            RequireEditing();
            string action = arguments.Text("action") ?? string.Empty;
            string lost = arguments.Flag("discard") && SceneManager.Scenes.Any(IsDirty) ? "\nUnsaved changes of the open scene are dropped (a checkpoint is kept)." : string.Empty;
            switch (action)
            {
                case "new":
                    RequireSaved(arguments);
                    return "Create a new, empty scene." + lost;
                case "open":
                    string open = ExistingScene(arguments);
                    RequireSaved(arguments);
                    return $"Open {open}." + lost;
                case "save":
                    return $"Save {Active().Path ?? throw new MCPException("The scene has no file yet. Use save_as with a path.")}.";
                case "save_as":
                    string target = Target(arguments, out bool exists);
                    return exists ? $"Save the scene as {target}, replacing that file." : $"Save the scene as {target}.";
                case "restore":
                    CheckpointFile(arguments);
                    RequireSaved(arguments);
                    return $"Restore checkpoint {arguments.Text("checkpoint")} as a new scene and open it." + lost;
                default:
                    throw new MCPException("Unknown action. Expected: new, open, save, save_as or restore.");
            }
        }

        private static JsonNode Run(MCPArguments arguments)
        {
            Preview(arguments);
            JsonObject result = new();
            string action = arguments.Text("action")!;
            if (action is "new" or "open" or "restore")
                foreach (EditorScene scene in SceneManager.Scenes.Where(IsDirty).ToArray())
                    result["checkpoint"] = Checkpoint(scene);
            switch (action)
            {
                case "new":
                    SceneManager.New();
                    break;
                case "open":
                    Require(Reopen(ExistingScene(arguments)), "The scene couldn't be opened.");
                    break;
                case "save":
                    Require(SceneManager.Save(Active()), "The scene couldn't be saved.");
                    break;
                case "save_as":
                    string target = Target(arguments, out _);
                    if (SceneManager.Scenes.Any(s => s != Active() && string.Equals(s.Path, target, StringComparison.OrdinalIgnoreCase)))
                        throw new MCPException($"{target} is open as another scene.");
                    Require(SceneManager.SaveAs(Active(), target), "The scene couldn't be saved.");
                    break;
                case "restore":
                    Require(Reopen(Restore(CheckpointFile(arguments))), "The restored scene couldn't be opened.");
                    break;
            }
            EditorScene now = Active();
            result["scene"] = now.Name;
            result["path"] = now.Path;
            result["actors"] = now.Members.Count;
            result["unsaved"] = IsDirty(now);
            return result;
        }

        // Opening the scene that is already open reloads it, which Open alone refuses.
        private static bool Reopen(string path)
        {
            SceneAsset.Read(ProjectService.Assets!.FullPath(path)).Ordered(new List<string>());
            if (SceneManager.Scenes.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
                SceneManager.New();
            return SceneManager.Open(path);
        }

        private static string Restore(string file)
        {
            SceneAsset asset = SceneAsset.Read(file);
            asset.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() };
            string? original = Active().Path;
            string folder = original is null ? AssetIndex.RootFolder : original[..original.LastIndexOf('/')];
            string stem = original is null ? "Scene" : Path.GetFileNameWithoutExtension(original);
            int suffix = stem.IndexOf(" Restored", StringComparison.Ordinal);
            string name = (suffix > 0 ? stem[..suffix] : stem) + " Restored" + SceneAsset.Extension;
            return ProjectService.Assets!.CreateAsset(folder, name, asset.ToJSON()) ?? throw new MCPException("The restored scene couldn't be written.");
        }

        private static EditorScene Active() => SceneManager.Active ?? throw new MCPException("No scene is open.");

        private static void Require(bool done, string message)
        {
            if (!done)
                throw new MCPException(message + " See console_read for the reason.");
        }

        private static void RequireSaved(MCPArguments arguments)
        {
            if (!arguments.Flag("discard") && SceneManager.Scenes.FirstOrDefault(IsDirty) is { } dirty)
                throw new MCPException($"{dirty.Name} has unsaved changes. Save it first, or pass discard to drop them.");
        }

        private static string ScenePath(MCPArguments arguments)
        {
            string path = ProjectCommands.Checked(arguments.Text("path") ?? throw new MCPException("path is missing."));
            if (!SceneAsset.IsScene(path) || EngineAssets.IsEnginePath(path))
                throw new MCPException($"{path} isn't a scene path (Assets/....xcs).");
            return path;
        }

        private static string ExistingScene(MCPArguments arguments)
        {
            string path = ScenePath(arguments);
            return ProjectService.Assets!.Index.Find(path)?.RelPath ?? throw new MCPException($"There is no scene {path}.");
        }

        private static string Target(MCPArguments arguments, out bool exists)
        {
            Active();
            string path = ScenePath(arguments);
            string name = path[(path.LastIndexOf('/') + 1)..];
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new MCPException($"{name} isn't a valid file name.");
            exists = File.Exists(ProjectService.Assets!.FullPath(path));
            if (exists && !arguments.Flag("overwrite") && !string.Equals(Active().Path, path, StringComparison.OrdinalIgnoreCase))
                throw new MCPException($"{path} already exists. Pass overwrite to replace it.");
            return path;
        }

        private static string CheckpointFile(MCPArguments arguments)
        {
            string name = arguments.Text("checkpoint") ?? throw new MCPException("checkpoint is missing.");
            if (!name.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'))
                throw new MCPException($"There is no checkpoint {name}.");
            string file = Path.Combine(ProjectService.Current!.Root, "UserSettings", Folder, name + SceneAsset.Extension);
            return File.Exists(file) ? file : throw new MCPException($"There is no checkpoint {name}.");
        }
    }
}
