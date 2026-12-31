// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg.editor;
using xg.imui;
using xg.math;

namespace xgEditor.CoreCLR
{
    public enum AssetKind
    {
        Folder,
        Script,
        Image,
        Material,
        Shader,
        Mesh,
        Archetype,
        Pipeline,
        RenderTexture,
        Mood,
        PhysicsMaterial,
        ControlProfile,
        ChoreoGraph,
        Step,
        Audio,
        Scene,
        Text,
        Document,
        Other,
        KitAssembly,
        Prefab,
        UIDocument,
        UITheme,
        Font,
        Navmesh,
        DispatchGraph,
    }

    public sealed class AssetEntry
    {
        internal AssetEntry(string relPath, string fullPath, AssetKind kind, DateTime modified, long size = 0)
        {
            RelPath = relPath;
            FullPath = fullPath;
            Kind = kind;
            Modified = modified;
            Size = size;
            int slash = relPath.LastIndexOf('/');
            Name = slash < 0 ? relPath : relPath[(slash + 1)..];
            Parent = slash < 0 ? string.Empty : relPath[..slash];
            Extension = kind == AssetKind.Folder ? string.Empty : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();
        }

        // Project-relative path with forward slashes, starting with "Assets" (or "Kits" for kit files).
        public string RelPath { get; }
        public string FullPath { get; }
        public string Name { get; }
        public string Parent { get; }
        public string Extension { get; }
        public AssetKind Kind { get; }
        public DateTime Modified { get; }
        public long ModifiedTicksUtc => Modified.ToUniversalTime().Ticks;
        // File size in bytes (0 for folders).
        public long Size { get; }
        public bool IsFolder => Kind == AssetKind.Folder;
        // The kit this file or folder belongs to (null for Assets).
        public string? Kit { get; internal set; }
        // DLL kit files: extracted copies the editor never changes.
        public bool ReadOnly { get; internal set; }
        // A kit file an Assets file is used instead of (its copy, or a file at the kit's mount path): shown struck
        // through, without a GUID in the asset database.
        public string? OverriddenBy { get; internal set; }
        // The name the editor shows: without the extension (AssetNames).
        public string DisplayName => AssetNames.DisplayName(Name, IsFolder);
        // The extension with its dot (".png"), or empty for folders.
        public string DisplayExtension => AssetNames.Extension(Name, IsFolder);
    }

    // Everything under the project's Assets folder, rescanned when a directory changes (checked at most once a second)
    // or on request. Version changes after every rescan so views can rebuild their caches. Meta files never become
    // entries (the Navigator never sees them); MetaFiles lists them for the asset database. Hidden names (".x") and
    // temporary files ("x~", "x.tmp") are skipped.
    // A folder the index shows besides Assets: a kit's files under "Kits/<name>", read from FullPath. OverriddenBy names
    // the Assets file used instead of a kit file (kit-relative path), or null.
    public sealed record AssetRoot(string RelPath, string FullPath, string Kit, bool ReadOnly, Func<string, string?>? OverriddenBy = null);

    public sealed class AssetIndex
    {
        public const string RootFolder = "Assets";
        // The virtual folder that holds every kit's root.
        public const string KitsFolder = "Kits";

        // The kit roots to index (KitService); read on every rescan.
        public static Func<IReadOnlyList<AssetRoot>>? RootProvider { get; set; }

        // The icon colour of render pipelines (.xgp), also used by the Pipeline Editor.
        public static readonly Color32 PipelineColor = new(110, 196, 226, 255);
        // The prefab rose (also the prefab bar and the Hierarchy's instance markers).
        public static readonly Color32 PrefabColor = new(232, 100, 154, 255);
        // The icon colour of render textures (.xcr), the Camera component's colour.
        public static readonly Color32 RenderTextureColor = new(111, 179, 232, 255);
        // The icon colour of moods (.xcl), the Mood Zone component's colour.
        public static readonly Color32 MoodColor = new(127, 209, 168, 255);
        // The icon colour of physics materials (.xcy), the collider components' colour.
        public static readonly Color32 PhysicsMaterialColor = new(124, 196, 127, 255);
        // The icon colour of navmeshes (.xcn), the Nav Surface component's colour.
        public static readonly Color32 NavmeshColor = new(90, 169, 230, 255);
        // The icon colour of audio clips, also used by the clip Inspector and the Audio Events editor.
        public static readonly Color32 AudioColor = new(118, 196, 126, 255);
        // The icon colour of control profiles (.xck), also used by the Control Profile Editor.
        public static readonly Color32 ControlProfileColor = new(214, 150, 226, 255);
        // The icon colour of Choreo Graphs (.xgg), also used by the Choreo Driver component, and of Step assets (.xgo).
        public static readonly Color32 ChoreoGraphColor = new(122, 184, 232, 255);
        // The icon colour of Dispatch Graphs (.xgx), also used by the Dispatch Graph panel.
        public static readonly Color32 DispatchGraphColor = new(143, 176, 220, 255);
        public static readonly Color32 StepColor = new(150, 205, 170, 255);
        // The icon colours of UI Documents (.xui), UI Themes (.xuw) and fonts (.ttf).
        public static readonly Color32 UIDocumentColor = new(96, 176, 240, 255);
        public static readonly Color32 UIThemeColor = new(240, 170, 110, 255);
        public static readonly Color32 FontColor = new(206, 206, 150, 255);
        // The tag colour of shader files (.hlsl).
        public static readonly Color32 ShaderColor = new(224, 123, 90, 255);
        // The tag colour of Markdown documents (.md).
        public static readonly Color32 DocumentColor = new(167, 128, 224, 255);

        private static readonly Dictionary<string, AssetKind> _kinds = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cs"] = AssetKind.Script,
            ["png"] = AssetKind.Image, ["bmp"] = AssetKind.Image, ["tga"] = AssetKind.Image, ["jpg"] = AssetKind.Image,
            ["jpeg"] = AssetKind.Image, ["psd"] = AssetKind.Image, ["dds"] = AssetKind.Image, ["tif"] = AssetKind.Image,
            ["tiff"] = AssetKind.Image, ["gif"] = AssetKind.Image,
            ["mat"] = AssetKind.Material, ["material"] = AssetKind.Material, ["xcm"] = AssetKind.Material,
            ["hlsl"] = AssetKind.Shader, ["hlsli"] = AssetKind.Shader,
            ["xco"] = AssetKind.Archetype,
            ["xcf"] = AssetKind.Prefab,
            ["xgp"] = AssetKind.Pipeline,
            ["xcr"] = AssetKind.RenderTexture,
            ["xcl"] = AssetKind.Mood,
            ["xcy"] = AssetKind.PhysicsMaterial,
            ["xcn"] = AssetKind.Navmesh,
            ["xck"] = AssetKind.ControlProfile,
            ["xgx"] = AssetKind.DispatchGraph, ["xgg"] = AssetKind.ChoreoGraph, ["xgo"] = AssetKind.Step,
            ["xui"] = AssetKind.UIDocument, ["xuw"] = AssetKind.UITheme, ["ttf"] = AssetKind.Font,
            ["fbx"] = AssetKind.Mesh, ["xcv"] = AssetKind.Mesh, ["obj"] = AssetKind.Mesh, ["gltf"] = AssetKind.Mesh, ["glb"] = AssetKind.Mesh,
            ["dae"] = AssetKind.Mesh, ["blend"] = AssetKind.Mesh, ["mesh"] = AssetKind.Mesh, ["mdl"] = AssetKind.Mesh,
            ["wav"] = AssetKind.Audio, ["ogg"] = AssetKind.Audio, ["mp3"] = AssetKind.Audio, ["flac"] = AssetKind.Audio,
            ["scene"] = AssetKind.Scene, ["xgscene"] = AssetKind.Scene, ["xcs"] = AssetKind.Scene,
            ["txt"] = AssetKind.Text, ["md"] = AssetKind.Document, ["markdown"] = AssetKind.Document, ["json"] = AssetKind.Text, ["xml"] = AssetKind.Text,
            ["xgk"] = AssetKind.KitAssembly,
            ["yaml"] = AssetKind.Text, ["yml"] = AssetKind.Text, ["csv"] = AssetKind.Text, ["ini"] = AssetKind.Text,
        };

        private readonly List<AssetEntry> _entries = new();
        private readonly Dictionary<string, AssetEntry> _byPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<AssetEntry>> _children = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _directories = new();
        private readonly List<string> _metaFiles = new();
        private readonly List<AssetRoot> _roots = new();
        private DateTime _stamp;
        private long _lastCheck;
        private AssetRoot? _scanRoot;

        public AssetIndex(string projectRoot)
        {
            ProjectRoot = projectRoot;
            Rescan();
        }

        public string ProjectRoot { get; }
        public string AssetsPath => Path.Combine(ProjectRoot, RootFolder);
        public int Version { get; private set; }
        public IReadOnlyList<AssetEntry> Entries => _entries;
        // Every directory path ("Assets", "Assets/Scripts", ...) in path order.
        public IReadOnlyList<string> Directories => _directories;
        // Project-relative paths of every meta file ("Assets/Sword.png.xmd").
        public IReadOnlyList<string> MetaFiles => _metaFiles;
        public IReadOnlyList<AssetRoot> Roots => _roots;
        public bool HasKits => _roots.Count > 0;

        // The kit root a project-relative path is in, or null.
        public AssetRoot? RootOf(string relPath)
        {
            string path = Normalize(relPath);
            AssetRoot? best = null;
            foreach (AssetRoot root in _roots)
                if ((path.Length == root.RelPath.Length || (path.Length > root.RelPath.Length && path[root.RelPath.Length] == '/'))
                    && path.StartsWith(root.RelPath, StringComparison.OrdinalIgnoreCase) && (best is null || root.RelPath.Length > best.RelPath.Length))
                    best = root;
            return best;
        }

        // The file on disk for a project-relative path (kit roots map to their own folders).
        public string FullPathOf(string relPath)
        {
            string path = Normalize(relPath);
            if (RootOf(path) is AssetRoot root)
            {
                string rest = path.Length > root.RelPath.Length ? path[(root.RelPath.Length + 1)..] : string.Empty;
                return rest.Length == 0 ? root.FullPath : Path.Combine(root.FullPath, rest.Replace('/', Path.DirectorySeparatorChar));
            }
            return Path.Combine(ProjectRoot, path.Replace('/', Path.DirectorySeparatorChar));
        }

        // Whether the editor may change the file: false for DLL kit files.
        public bool IsReadOnly(string relPath) => RootOf(relPath)?.ReadOnly ?? false;

        public AssetEntry? Find(string relPath) => _byPath.TryGetValue(Normalize(relPath), out AssetEntry? entry) ? entry : null;

        public bool IsDirectory(string relPath)
        {
            string path = Normalize(relPath);
            return string.Equals(path, RootFolder, StringComparison.OrdinalIgnoreCase) || (HasKits && string.Equals(path, KitsFolder, StringComparison.OrdinalIgnoreCase))
                || (Find(path)?.IsFolder ?? false);
        }

        public IReadOnlyList<AssetEntry> Children(string folder) =>
            _children.TryGetValue(Normalize(folder), out List<AssetEntry>? list) ? list : Array.Empty<AssetEntry>();

        public bool HasSubfolders(string folder)
        {
            foreach (AssetEntry child in Children(folder))
                if (child.IsFolder)
                    return true;
            return false;
        }

        public static string Normalize(string path)
        {
            string result = path.Replace('\\', '/').Trim().TrimEnd('/');
            return result;
        }

        public static AssetKind KindOf(string extension) =>
            _kinds.TryGetValue(extension, out AssetKind kind) ? kind : AssetKind.Other;

        public static Icon IconOf(AssetKind kind) => kind switch
        {
            AssetKind.Folder => Icon.Folder,
            AssetKind.Script => Icon.CSharpFile,
            AssetKind.Image => Icon.Image,
            AssetKind.Material => Icon.Material,
            AssetKind.Shader => Icon.ShaderFile,
            AssetKind.Mesh => Icon.Mesh,
            AssetKind.Archetype => Icon.Blocks,
            AssetKind.Prefab => Icon.Prefab,
            AssetKind.Pipeline => Icon.Effects,
            AssetKind.RenderTexture => Icon.Camera,
            AssetKind.Mood => Icon.Lighting,
            AssetKind.PhysicsMaterial => Icon.Physics,
            AssetKind.Navmesh => Icon.SceneGrid,
            AssetKind.ControlProfile => Icon.Game,
            AssetKind.ChoreoGraph => Icon.Graph,
            AssetKind.DispatchGraph => Icon.Graph,
            AssetKind.Step => Icon.StepAsset,
            AssetKind.UIDocument => Icon.UIDocument,
            AssetKind.UITheme => Icon.UITheme,
            AssetKind.Font => Icon.Font,
            AssetKind.Audio => Icon.Wave,
            AssetKind.Scene => Icon.Scene,
            AssetKind.Document => Icon.MarkdownFile,
            AssetKind.KitAssembly => Icon.Puzzle,
            _ => Icon.File,
        };

        public static Color32 IconColorOf(AssetKind kind) => kind switch
        {
            AssetKind.Folder => Style.Color(StyleColor.IconObject),
            AssetKind.Script => Style.Color(StyleColor.IconData),
            AssetKind.Image => Style.Color(StyleColor.IconMaterial),
            AssetKind.Material => Style.Color(StyleColor.IconMaterial),
            AssetKind.Shader => ShaderColor,
            AssetKind.Mesh => Style.Color(StyleColor.IconComponent),
            AssetKind.Archetype => Style.Color(StyleColor.IconWarning),
            AssetKind.Prefab => PrefabColor,
            AssetKind.Pipeline => PipelineColor,
            AssetKind.RenderTexture => RenderTextureColor,
            AssetKind.Mood => MoodColor,
            AssetKind.PhysicsMaterial => PhysicsMaterialColor,
            AssetKind.Navmesh => NavmeshColor,
            AssetKind.ControlProfile => ControlProfileColor,
            AssetKind.ChoreoGraph => ChoreoGraphColor,
            AssetKind.DispatchGraph => DispatchGraphColor,
            AssetKind.Step => StepColor,
            AssetKind.UIDocument => UIDocumentColor,
            AssetKind.UITheme => UIThemeColor,
            AssetKind.Font => FontColor,
            AssetKind.Audio => AudioColor,
            AssetKind.Scene => Style.Color(StyleColor.IconWarning),
            AssetKind.Document => DocumentColor,
            AssetKind.KitAssembly => KitGui.FolderColor,
            _ => Style.Color(StyleColor.Icon),
        };

        // The kind's name as the editor shows it ("Texture" for images).
        public static string LabelOf(AssetKind kind) => kind switch
        {
            AssetKind.Folder => "Folder",
            AssetKind.Script => "Script",
            AssetKind.Image => "Texture",
            AssetKind.Material => "Material",
            AssetKind.Shader => "Shader",
            AssetKind.Mesh => "Mesh",
            AssetKind.Archetype => "Archetype",
            AssetKind.Prefab => "Prefab",
            AssetKind.Pipeline => "Pipeline",
            AssetKind.RenderTexture => "Render Texture",
            AssetKind.Mood => "Mood",
            AssetKind.PhysicsMaterial => "Physics Material",
            AssetKind.Navmesh => "Navmesh",
            AssetKind.ControlProfile => "Control Profile",
            AssetKind.ChoreoGraph => "Choreo Graph",
            AssetKind.DispatchGraph => "Dispatch Graph",
            AssetKind.Step => "Step",
            AssetKind.UIDocument => "UI Document",
            AssetKind.UITheme => "UI Theme",
            AssetKind.Font => "Font",
            AssetKind.Audio => "Audio",
            AssetKind.Scene => "Scene",
            AssetKind.Text => "Text",
            AssetKind.Document => "Document",
            AssetKind.KitAssembly => "Kit Assembly",
            _ => "File",
        };

        public static string PluralName(AssetKind kind) => kind switch
        {
            AssetKind.Folder => "Folders",
            AssetKind.Script => "Scripts",
            AssetKind.Image => "Images",
            AssetKind.Material => "Materials",
            AssetKind.Shader => "Shaders",
            AssetKind.Mesh => "Meshes",
            AssetKind.Archetype => "Archetypes",
            AssetKind.Prefab => "Prefabs",
            AssetKind.Pipeline => "Pipelines",
            AssetKind.RenderTexture => "Render Textures",
            AssetKind.Mood => "Moods",
            AssetKind.PhysicsMaterial => "Physics Materials",
            AssetKind.Navmesh => "Navmeshes",
            AssetKind.ControlProfile => "Control Profiles",
            AssetKind.ChoreoGraph => "Choreo Graphs",
            AssetKind.DispatchGraph => "Dispatch Graphs",
            AssetKind.Step => "Steps",
            AssetKind.UIDocument => "UI Documents",
            AssetKind.UITheme => "UI Themes",
            AssetKind.Font => "Fonts",
            AssetKind.Audio => "Audio",
            AssetKind.Scene => "Scenes",
            AssetKind.Text => "Text",
            AssetKind.Document => "Documents",
            AssetKind.KitAssembly => "Kit Assemblies",
            _ => "Other",
        };

        // Rescans when forced, or when a directory's write time changed since the last scan (checked once a second).
        public bool Refresh(bool force = false)
        {
            long now = Environment.TickCount64;
            if (!force && now - _lastCheck < 1000)
                return false;
            _lastCheck = now;
            if (!force && ComputeStamp() == _stamp)
                return false;
            Rescan();
            return true;
        }

        private DateTime ComputeStamp()
        {
            DateTime stamp = DateTime.MinValue;
            try
            {
                if (!Directory.Exists(AssetsPath))
                    return stamp;
                stamp = Directory.GetLastWriteTimeUtc(AssetsPath);
                foreach (string dir in Directory.EnumerateDirectories(AssetsPath, "*", SearchOption.AllDirectories))
                {
                    DateTime time = Directory.GetLastWriteTimeUtc(dir);
                    if (time > stamp)
                        stamp = time;
                }
                foreach (AssetRoot root in _roots)
                {
                    if (!Directory.Exists(root.FullPath))
                        continue;
                    foreach (string dir in Directory.EnumerateDirectories(root.FullPath, "*", SearchOption.AllDirectories).Append(root.FullPath))
                    {
                        DateTime time = Directory.GetLastWriteTimeUtc(dir);
                        if (time > stamp)
                            stamp = time;
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return stamp;
        }

        private void Rescan()
        {
            _entries.Clear();
            _byPath.Clear();
            _children.Clear();
            _directories.Clear();
            _metaFiles.Clear();
            _directories.Add(RootFolder);
            _children[RootFolder] = new List<AssetEntry>();
            _roots.Clear();
            if (RootProvider?.Invoke() is { } roots)
                _roots.AddRange(roots.Where(r => r.RelPath.StartsWith(KitsFolder + "/", StringComparison.OrdinalIgnoreCase)));
            _stamp = ComputeStamp();
            if (Directory.Exists(AssetsPath))
                Scan(AssetsPath, RootFolder);
            if (_roots.Count > 0)
            {
                _directories.Add(KitsFolder);
                _children[KitsFolder] = new List<AssetEntry>();
                foreach (AssetRoot root in _roots)
                    ScanRoot(root);
            }
            foreach (List<AssetEntry> list in _children.Values)
                list.Sort(CompareEntries);
            _directories.Sort(StringComparer.OrdinalIgnoreCase);
            Version++;
        }

        private void ScanRoot(AssetRoot root)
        {
            string[] parts = Normalize(root.RelPath).Split('/');
            string rel = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string parent = rel;
                rel += "/" + parts[i];
                if (_byPath.ContainsKey(rel))
                    continue;
                bool last = i == parts.Length - 1;
                string full = last ? root.FullPath : Path.Combine(ProjectRoot, rel.Replace('/', Path.DirectorySeparatorChar));
                DateTime time = Directory.Exists(full) ? Directory.GetLastWriteTime(full) : DateTime.Now;
                AssetEntry folder = new(rel, full, AssetKind.Folder, time) { Kit = last ? root.Kit : null, ReadOnly = last && root.ReadOnly };
                Add(folder);
                _directories.Add(rel);
                _children[rel] = new List<AssetEntry>();
            }
            if (!Directory.Exists(root.FullPath))
                return;
            _scanRoot = root;
            try
            {
                Scan(root.FullPath, root.RelPath);
            }
            finally
            {
                _scanRoot = null;
            }
        }

        private string? OverriddenInRoot(string rel) =>
            _scanRoot?.OverriddenBy is { } overridden && rel.Length > _scanRoot.RelPath.Length ? overridden(rel[(_scanRoot.RelPath.Length + 1)..]) : null;

        private void Scan(string fullDir, string relDir)
        {
            IEnumerable<string> dirs;
            IEnumerable<string> files;
            try
            {
                dirs = Directory.GetDirectories(fullDir);
                files = Directory.GetFiles(fullDir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }

            foreach (string dir in dirs)
            {
                string name = Path.GetFileName(dir);
                if (name.StartsWith('.') || name.Equals("obj", StringComparison.OrdinalIgnoreCase) || name.Equals("bin", StringComparison.OrdinalIgnoreCase))
                    continue;
                string rel = relDir + "/" + name;
                Add(new AssetEntry(rel, dir, AssetKind.Folder, Directory.GetLastWriteTime(dir)));
                _directories.Add(rel);
                _children[rel] = new List<AssetEntry>();
                Scan(dir, rel);
            }

            foreach (string file in files)
            {
                string name = Path.GetFileName(file);
                if (name.StartsWith('.') || name.EndsWith('~') || name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    continue;
                if (AssetMeta.IsMetaPath(name))
                {
                    if (OverriddenInRoot(relDir + "/" + AssetMeta.AssetPathOf(name)) is null)
                        _metaFiles.Add(relDir + "/" + name);
                    continue;
                }
                FileInfo info = new(file);
                Add(new AssetEntry(relDir + "/" + name, file, KindOf(Path.GetExtension(name).TrimStart('.')), info.LastWriteTime, info.Length)
                {
                    OverriddenBy = OverriddenInRoot(relDir + "/" + name),
                });
            }
        }

        private void Add(AssetEntry entry)
        {
            if (_scanRoot is not null)
            {
                entry.Kit = _scanRoot.Kit;
                entry.ReadOnly = _scanRoot.ReadOnly;
            }
            _entries.Add(entry);
            _byPath[entry.RelPath] = entry;
            if (_children.TryGetValue(entry.Parent, out List<AssetEntry>? list))
                list.Add(entry);
        }

        private static int CompareEntries(AssetEntry a, AssetEntry b)
        {
            if (a.IsFolder != b.IsFolder)
                return a.IsFolder ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
