// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;

namespace xgEditor.CoreCLR
{
    // The folder a game is packed in, and what each file in it is.
    internal sealed class PackedGame
    {
        private readonly Dictionary<string, BuildFileInfo> _files = new(StringComparer.OrdinalIgnoreCase);

        public PackedGame(string folder) => Folder = folder;

        public string Folder { get; }

        public string PathOf(string file) => Path.Combine(Folder, file);

        // file is relative to the folder. from is the asset GUID a data file was made from.
        public void Copy(string source, string file, BuildFileKind kind, string from = "")
        {
            string target = Add(file, kind, from);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, true);
        }

        // Counts a file that something else writes. Returns where it goes.
        public string Add(string file, BuildFileKind kind, string from = "")
        {
            file = file.Replace('\\', '/');
            _files[file] = new BuildFileInfo { File = file, Kind = kind, From = from };
            return PathOf(file);
        }

        // Every file with its size, once the game is complete.
        public List<BuildFileInfo> Measure()
        {
            foreach (BuildFileInfo file in _files.Values)
                file.Size = new FileInfo(PathOf(file.File)).Length;
            return _files.Values.ToList();
        }
    }
}
