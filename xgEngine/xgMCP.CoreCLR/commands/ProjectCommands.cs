// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // project_info and asset_find.
    internal static class ProjectCommands
    {
        public static void Register(CommandHost host)
        {
            host.Add(new MCPTool("project_info",
                "The open project: paths, scenes, selection, play mode and script state.",
                CommandKind.Read, MCPTool.Arguments(), _ => Info()));
            host.Add(new MCPTool("asset_find",
                "Finds project assets, or describes one: with path or guid it includes what asset_edit can change (material values, archetype objects, Choreo Graph nodes and links, import settings). Filters combine. tags uses the Navigator's syntax: plain tags must all match, +tag matches on its own, and @type:<kind> and @ext:<extension> are computed.",
                CommandKind.Read, MCPTool.Arguments(
                    ("path", "string", "Describe the asset or folder at this path (Assets/..., or engine/... for built-in assets)."),
                    ("guid", "string", "Describe the asset with this GUID."),
                    ("folder", "string", "Only assets under this folder, for example Assets/Models."),
                    ("text", "string", "Only names containing this text."),
                    ("kind", "string", "Only this kind: Folder, Script, Image, Material, Shader, Mesh, Archetype, ChoreoGraph, Step, Audio, Scene, Text or Other."),
                    ("tags", "string", "Tag query, for example: tree +rock @type:mesh"),
                    ("offset", "integer", "Where to start (default 0)."),
                    ("limit", "integer", "How many at most (default 100, up to 500).")),
                Find));
        }

        private static JsonNode Info()
        {
            ProjectInfo project = ProjectService.Current ?? throw new MCPException("No project is open.");
            Selection.Validate();
            JsonArray scenes = new();
            foreach (EditorScene scene in SceneManager.Scenes)
                scenes.Add(new JsonObject
                {
                    ["name"] = scene.Name,
                    ["path"] = scene.Path,
                    ["active"] = scene == SceneManager.Active,
                    ["unsaved"] = scene.IsDirty,
                    ["locked"] = scene.Locked,
                    ["actors"] = scene.Members.Count,
                });
            JsonArray selection = new();
            foreach (object item in Selection.Objects)
                selection.Add(item switch
                {
                    ActorID actor => new JsonObject { ["actor"] = actor.Value.ToString(), ["name"] = ActorTree.GetName(actor) },
                    AssetRef asset => new JsonObject { ["asset"] = asset.Path, ["item"] = asset.Item },
                    _ => new JsonObject { ["object"] = item.ToString() },
                });
            return new JsonObject
            {
                ["name"] = project.Name,
                ["root"] = project.Root,
                ["engineVersion"] = ScriptRuntime.EngineVersion,
                ["scenes"] = scenes,
                ["selection"] = selection,
                ["play"] = PlayMode.State.ToString(),
                ["scripts"] = new JsonObject
                {
                    ["loaded"] = ProjectService.HasScripts,
                    ["building"] = ProjectService.IsBuilding,
                    ["lastBuildFailed"] = File.Exists(project.BuildFailedMarkerPath),
                    ["stale"] = ProjectService.ScriptsStaleReason(project),
                    ["hasEditorScripts"] = project.HasEditorScripts,
                },
                ["assets"] = ProjectService.Assets?.Index.Entries.Count(e => !e.IsFolder) ?? 0,
                ["assetBuildsPending"] = ProjectService.Assets?.PendingBuilds ?? 0,
            };
        }

        private static JsonNode Find(MCPArguments arguments)
        {
            AssetDatabase assets = ProjectService.Assets ?? throw new MCPException("No project is open.");
            if (arguments.Text("path") is string path)
                return Describe(assets, Checked(path));
            if (arguments.Text("guid") is string guid)
                return Describe(assets, assets.PathOf(guid) ?? throw new MCPException($"No asset has the GUID {guid}."));

            string? folder = arguments.Text("folder") is string f ? Checked(f) : null;
            if (folder is not null && !assets.Index.IsDirectory(folder))
                throw new MCPException($"{folder} isn't a folder of this project.");
            AssetKind? kind = null;
            if (arguments.Text("kind") is string kindText)
                kind = !kindText.All(char.IsDigit) && Enum.TryParse(kindText, true, out AssetKind parsed)
                    ? parsed
                    : throw new MCPException($"Unknown kind {kindText}. Expected: {string.Join(", ", Enum.GetNames<AssetKind>())}.");
            string? text = arguments.Text("text");
            TagQuery? tags = arguments.Text("tags") is string query ? TagQuery.Parse(query) : null;
            string prefix = folder is null ? string.Empty : folder + "/";

            List<JsonNode> found = new();
            foreach (AssetEntry entry in assets.Index.Entries.OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase))
            {
                if (kind is null ? entry.IsFolder : entry.Kind != kind)
                    continue;
                if (!entry.RelPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (text is not null && !entry.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (tags is not null && !tags.Matches(entry, assets.Tags))
                    continue;
                found.Add(Summary(assets, entry));
            }
            return MCPPage.Of("assets", found, arguments.Range("offset", 0, 0, int.MaxValue), arguments.Range("limit", 100, 1, 500));
        }

        // Project-relative and inside Assets, or a built-in asset; never outside the project.
        internal static string Checked(string path)
        {
            string normalized = AssetIndex.Normalize(path);
            bool inside = string.Equals(normalized, AssetIndex.RootFolder, StringComparison.OrdinalIgnoreCase)
                || normalized.StartsWith(AssetIndex.RootFolder + "/", StringComparison.OrdinalIgnoreCase)
                || EngineAssets.IsEnginePath(normalized);
            if (!inside || normalized.Split('/').Any(part => part is "" or "." or "..") || normalized.Contains(':'))
                throw new MCPException($"\"{path}\" isn't a path inside Assets.");
            return normalized;
        }

        private static JsonObject Summary(AssetDatabase assets, AssetEntry entry)
        {
            JsonObject result = new() { ["path"] = entry.RelPath, ["kind"] = entry.Kind.ToString() };
            if (entry.IsFolder)
                return result;
            result["guid"] = assets.GuidOf(entry.RelPath);
            result["size"] = entry.Size;
            if (assets.TagsOf(entry.RelPath) is { Count: > 0 } tags)
                result["tags"] = new JsonArray(tags.Select(t => (JsonNode)t).ToArray());
            return result;
        }

        private static JsonNode Describe(AssetDatabase assets, string path)
        {
            if (EngineAssets.IsEnginePath(path))
                return EngineAssets.GuidOf(path) is string builtIn
                    ? AssetDetails.Add(new JsonObject { ["path"] = path, ["guid"] = builtIn, ["builtIn"] = true }, path)
                    : throw new MCPException($"There is no built-in asset {path}.");
            AssetEntry entry = assets.Index.Find(path) ?? throw new MCPException($"There is no asset {path}.");
            JsonObject result = Summary(assets, entry);
            if (entry.IsFolder)
            {
                result["children"] = new JsonArray(assets.Index.Children(path).Take(200).Select(c => (JsonNode)c.RelPath).ToArray());
                return result;
            }
            result["modified"] = entry.Modified.ToString("s");
            if (assets.ImportTagsOf(path) is { Count: > 0 } imported)
                result["importTags"] = new JsonArray(imported.Select(t => (JsonNode)t).ToArray());
            JsonArray items = new();
            foreach (AssetItem item in assets.ItemsOf(path).Take(200))
            {
                JsonObject described = new() { ["kind"] = item.Kind, ["path"] = item.Path, ["guid"] = item.Guid };
                if (item.Missing)
                    described["missing"] = true;
                items.Add(described);
            }
            if (items.Count > 0)
                result["items"] = items;
            if (assets.GuidOf(path) is string guid && assets.Pipeline.ManifestOf(guid) is { } manifest)
                result["build"] = manifest.Error ?? "built";
            AssetDetails.Add(result, path);
            return result;
        }
    }
}
