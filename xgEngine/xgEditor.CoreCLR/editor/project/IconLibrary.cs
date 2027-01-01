// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's icons for the icon picker (ProjectIcons.Source): images (PNG/BMP/TGA) found under any folder named
    // Icons (any case, any depth) in Assets/. The list is rebuilt when the asset index changes.
    public static class IconLibrary
    {
        private static readonly HashSet<string> _extensions = new(StringComparer.OrdinalIgnoreCase) { "png", "bmp", "tga" };

        private static readonly List<ProjectIcon> _project = new();
        private static AssetIndex? _index;
        private static int _version = -1;

        public static void Install() => ProjectIcons.Source = () => Project;

        public static IReadOnlyList<ProjectIcon>? Project
        {
            get
            {
                AssetIndex? index = ProjectService.Assets?.Index;
                if (index is null)
                {
                    _project.Clear();
                    _index = null;
                    return null;
                }
                if (index != _index || index.Version != _version)
                {
                    _index = index;
                    _version = index.Version;
                    _project.Clear();
                    _project.AddRange(index.Entries.Where(IsProjectIcon).OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase)
                        .Select(e => new ProjectIcon(e.RelPath, e.DisplayName)));
                }
                return _project;
            }
        }

        // An image inside a folder named Icons below Assets/.
        public static bool IsProjectIcon(AssetEntry entry)
        {
            if (entry.IsFolder || !_extensions.Contains(entry.Extension))
                return false;
            string[] folders = entry.Parent.Split('/');
            for (int i = 1; i < folders.Length; i++)
                if (string.Equals(folders[i], ProjectIcons.FolderName, StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }
    }
}
