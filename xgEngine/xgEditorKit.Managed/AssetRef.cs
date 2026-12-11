// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

namespace xg.editor
{
    // A selected project asset: its project-relative path with forward slashes, starting with "Assets". Guid is the
    // asset's meta GUID (empty for folders or when no project is open), resolved through GuidResolver, which the
    // editor's asset database installs. Item, when set, is one item of the asset (a model's submesh or hierarchy, as
    // its chunk GUID from the meta's item table).
    public readonly record struct AssetRef(string Path)
    {
        public AssetRef(string path, string? item) : this(path) => Item = string.IsNullOrEmpty(item) ? null : item;

        public string? Item { get; init; }

        // The asset itself, without the item.
        public AssetRef Asset => new(Path);

        public static Func<string, string?>? GuidResolver { get; set; }

        public string Guid => GuidResolver?.Invoke(Path) ?? string.Empty;

        // The real file name (with its extension), for code.
        public string Name => System.IO.Path.GetFileName(Path);

        // The name the editor shows: without the extension (AssetNames).
        public string DisplayName => AssetNames.DisplayName(Path);

        // Where an index path is on disk (kit files live outside the project); set by the asset database.
        public static Func<string, string?>? PathResolver { get; set; }

        public string FullPath => PathResolver?.Invoke(Path) ?? System.IO.Path.Combine(ScriptRuntime.ProjectPath, Path);

        public override string ToString() => Item is null ? Path : $"{Path}#{Item}";
    }
}
