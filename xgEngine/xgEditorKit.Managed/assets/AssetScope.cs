// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // Which assets only the editor uses. An asset is editor-only when any folder above it is named "Editor" (any case,
    // any depth), the same rule that puts Assets/**/Editor/** scripts into the editor assembly. Editor assets may refer
    // to runtime assets, never the other way round. Built-in engine assets are runtime.
    public static class AssetScope
    {
        public const string EditorFolder = "Editor";
        // Built-in engine asset paths start with this (EngineAssets.Prefix).
        public const string BuiltInPrefix = "engine/";

        // Decides paths the folder rule can't (a kit's Editor .xam folder, an Editor DLL kit): true or false settles it,
        // null falls back to the folder rule.
        public static Func<string, bool?>? Resolver { get; set; }

        public static bool IsEditorFolderName(string name) => string.Equals(name, EditorFolder, StringComparison.OrdinalIgnoreCase);

        // Whether any folder in this folder path (relative, '/' or '\') is named Editor.
        public static bool HasEditorFolder(string? folderPath)
        {
            if (string.IsNullOrEmpty(folderPath))
                return false;
            foreach (string part in folderPath.Split('/', '\\'))
                if (IsEditorFolderName(part))
                    return true;
            return false;
        }

        // path: project-relative ("Assets/Tools/Editor/Gizmo.xcm"); isFolder: the path is a folder, which is editor-only
        // when it or a folder above it is named Editor.
        public static bool IsEditorOnly(string? path, bool isFolder = false)
        {
            if (string.IsNullOrEmpty(path) || IsBuiltIn(path))
                return false;
            if (Resolver?.Invoke(path) is bool resolved)
                return resolved;
            if (isFolder)
                return HasEditorFolder(path);
            int slash = path.LastIndexOfAny(new[] { '/', '\\' });
            return slash > 0 && HasEditorFolder(path[..slash]);
        }

        // Whether an asset at referrerPath may reference the asset at targetPath. A null referrer is runtime.
        public static bool CanReference(string? referrerPath, string? targetPath) => IsEditorOnly(referrerPath) || !IsEditorOnly(targetPath);

        public static bool IsBuiltIn(string path) => path.StartsWith(BuiltInPrefix, StringComparison.OrdinalIgnoreCase);
    }
}
