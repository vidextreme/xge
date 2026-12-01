// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    public sealed class RenameOptions
    {
        // Keep the file's extension: the user edits only the name and sees the extension read-only. Code that needs to
        // change the extension sets this to false (the field then holds the whole file name).
        public bool KeepExtension { get; init; } = true;
        // Called with the new project-relative path after a successful rename.
        public Action<string>? Renamed { get; init; }
        // Frames to wait before opening (an asset created this frame isn't in the index yet).
        public int DelayFrames { get; init; }
    }

    // What the Rename dialog renames: Title ("Rename Actor"), the dim line under it, the starting name and a read-only
    // extension, plus delegates for the preview (48 px square), validation (null = fine) and the rename itself (null =
    // done, otherwise the error to show). Assets get theirs from RenameDialog.Open(path); other callers build one.
    public sealed class RenameRequest
    {
        public string Title { get; init; } = "Rename";
        public string Context { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string Extension { get; init; } = string.Empty;
        public Action<Painter, Rect>? DrawPreview { get; init; }
        public Func<string, string?>? Validate { get; init; }
        public required Func<string, string?> Commit { get; init; }
    }

    // The editor's Rename dialog, usable from any panel or tool: RenameDialog.Open(path) for an asset or folder (title
    // "Rename <kind>", its thumbnail, the name without its extension and the extension read-only; renames through
    // AssetDatabase.Rename, the file and its meta), or RenameDialog.Open(request) for anything else (actors). The shell
    // draws it every frame (OnGUI from EditorShell). To make something new use CreateDialog: nothing is created first and
    // renamed after.
    public static class RenameDialog
    {
        private static readonly NameDialog _dialog = new("xg_rename", "Rename", false);

        public static bool IsOpen => _dialog.IsOpen;

        public static void Open(string relPath, RenameOptions? options = null)
        {
            string path = AssetIndex.Normalize(relPath);
            RenameOptions settings = options ?? new RenameOptions();
            _dialog.Open(() => AssetRequest(path, settings), settings.DelayFrames);
        }

        public static void Open(RenameRequest request, int delayFrames = 0) => _dialog.Open(() => Content(request), delayFrames);

        public static void OnGUI() => _dialog.OnGUI();

        private static NameDialogContent Content(RenameRequest request) =>
            new(request.Title, request.Context, request.Name, request.Extension, request.DrawPreview, request.Validate, request.Commit);

        // An asset or folder: kind title, thumbnail, display path, the extension kept (unless options say otherwise).
        private static NameDialogContent? AssetRequest(string path, RenameOptions options)
        {
            AssetEntry? entry = ProjectService.Assets?.Index.Find(path);
            if (entry is null)
            {
                Debug.LogWarning($"[Assets] Can't rename '{path}': it isn't in the project");
                return null;
            }
            string extension = options.KeepExtension ? entry.DisplayExtension : string.Empty;
            return Content(new RenameRequest
            {
                Title = "Rename " + AssetIndex.LabelOf(entry.Kind),
                Context = AssetNames.DisplayPath(entry.RelPath, entry.IsFolder),
                Name = options.KeepExtension ? entry.DisplayName : entry.Name,
                Extension = extension,
                DrawPreview = (draw, rect) => AssetThumbnails.Draw(draw, rect, entry, 28.0f),
                Validate = name => AssetDatabase.ValidateName(name + extension),
                Commit = name =>
                {
                    if (ProjectService.Assets is not { } assets)
                        return "No project is open";
                    string newName = name + extension;
                    if (assets.Rename(path, newName) is string failed)
                        return failed;
                    string newPath = (entry.Parent.Length > 0 ? entry.Parent + "/" : string.Empty) + newName;
                    Debug.Log($"[Debug] Rename {path} -> {newPath}");
                    options.Renamed?.Invoke(newPath);
                    return null;
                },
            });
        }
    }
}
