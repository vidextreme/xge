// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    public enum ModelExtractStatus
    {
        ToExtract,
        Skipped,
        Extracted,
        Embedded,
        InProject,
        Missing,
    }

    // The data of the Model Import view for one model asset (.fbx): what the file holds (read once with FbxReader), the
    // saved import settings and a draft of them, the asset's items from its meta and the last build's result. Extract
    // writes the FBX's materials and embedded textures into the project; Apply (Save) extracts first when Extract on
    // Save is on, then writes the draft to the .xmd and queues a build; Revert drops it. No UI calls.
    public sealed class ModelImportDriver : IAssetDriver
    {
        public static readonly string[] OutputExtensions =
        {
            MeshAssets.ProcessedExtension, MeshAssets.HierarchyExtension, MeshAssets.RawMeshExtension, MeshAssets.RawHierarchyExtension,
        };

        private int _buildVersion = -1;
        private long _metaTime;

        public ModelImportDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Name = AssetNames.DisplayName(path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; }
        public string Name { get; }
        public string Guid { get; private set; } = string.Empty;
        public string? Error { get; private set; }
        public FbxContents Contents { get; private set; } = new();
        public ModelImportSettings Saved { get; private set; } = new();
        public ModelImportSettings Draft { get; private set; } = new();
        public string? BuildError { get; private set; }
        public List<(string Extension, long Size)> Outputs { get; } = new();
        // Changes on every draft edit (views rebuild what depends on the settings).
        public int DraftVersion { get; private set; }

        public bool HasPendingChanges => !Draft.SameAs(Saved) || Tags.IsDirty;

        // Unsaved edits to the user tags of the model and its items.
        public TagDraft Tags { get; }

        public IEnumerable<string> MeshNames => Contents.MeshNames;
        public IEnumerable<FbxContents.Part> PartsOf(string mesh) => Contents.Parts.Where(p => p.Mesh == mesh);
        public int MeshesOn => MeshNames.Count(Draft.IsMeshImported);
        public int MappedSubmeshes => SubmeshItems.Count(i => Draft.Resolve(i.Guid, ModelSubmeshes.NameOf(i), out _) is not null);
        // The submesh items of meshes the file still has (stale items of renamed or removed meshes are left out).
        public IEnumerable<AssetItem> SubmeshItems =>
            Items.Where(i => i.Kind == MeshAssets.SubmeshKind && MeshNames.Contains(ModelSubmeshes.MeshOf(i)));
        public bool HasHierarchy => Contents.NodeList.Count > 1;
        public bool HasSkeleton => Contents.Bones > 0;

        // The submesh items of the asset's meta (missing ones included), by item path ("mesh/material").
        public IReadOnlyList<AssetItem> Items => ProjectService.Assets?.ItemsOf(Path) ?? Array.Empty<AssetItem>();

        public AssetItem? ItemOf(string mesh, string material) =>
            Items.FirstOrDefault(i => i.Kind == MeshAssets.SubmeshKind && i.Path == $"{mesh}/{material}");

        public AssetItem? HierarchyItem => Items.FirstOrDefault(i => i.Kind == MeshAssets.HierarchyKind);

        public void Changed() => DraftVersion++;

        public void SetDraft(ModelImportSettings settings)
        {
            Draft = settings;
            Changed();
        }

        string IUndoDraft.UndoName => Name;

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(UndoContent(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state) => SetDraft(ModelImportSettings.FromJSON(UndoState.Read(state, Tags)));

        private string UndoContent()
        {
            JsonObject content = new();
            Draft.WriteTo(content);
            return content.ToJsonString();
        }

        public void SetMeshImported(string mesh, bool on)
        {
            if (Draft.IsMeshImported(mesh) == on)
                return;
            Draft.SetMeshImported(mesh, on);
            Changed();
        }

        public void SetMaterial(string submesh, string? guid)
        {
            if ((Draft.MaterialOf(submesh) ?? string.Empty) == (guid ?? string.Empty) && Draft.PendingOf(submesh) is null)
                return;
            Draft.SetMaterial(submesh, guid);
            Changed();
        }

        // Points a submesh at an FBX material that isn't extracted yet, and ticks that material for extraction.
        public void SetPending(string submesh, string fbxMaterial)
        {
            Draft.SetPending(submesh, fbxMaterial);
            if (fbxMaterial.Length > 0)
                Draft.MaterialEntry(fbxMaterial).Extract = true;
            Draft.Prune();
            Changed();
        }

        // ------------------------------------------------------------
        // Materials and textures
        // ------------------------------------------------------------
        public string FbxFolder => Path.Contains('/') ? Path[..Path.LastIndexOf('/')] : AssetIndex.RootFolder;

        public string DefaultMaterialFolder => ModelImportSettings.ResolveFolder(FbxFolder, Draft.MaterialFolder) ?? FbxFolder;
        public string DefaultTextureFolder => ModelImportSettings.ResolveFolder(FbxFolder, Draft.TextureFolder) ?? FbxFolder;

        public void SetDefaultFolder(bool textures, string assetsFolder)
        {
            string relative = ModelImportSettings.RelativeFolder(FbxFolder, assetsFolder);
            if (textures)
                Draft.TextureFolder = relative;
            else
                Draft.MaterialFolder = relative;
            Changed();
        }

        public bool IsOverridden(bool texture, string name) =>
            (texture ? Draft.Textures : Draft.Materials).TryGetValue(name, out ModelExtractEntry? entry) && entry.Folder.Length > 0;

        // The folder (Assets/...) one material or texture goes to; null clears the override.
        public void SetFolder(bool texture, string name, string? assetsFolder)
        {
            ModelExtractEntry entry = texture ? Draft.TextureEntry(name) : Draft.MaterialEntry(name);
            string def = texture ? DefaultTextureFolder : DefaultMaterialFolder;
            entry.Folder = assetsFolder is null || string.Equals(assetsFolder, def, StringComparison.OrdinalIgnoreCase)
                ? string.Empty : ModelImportSettings.RelativeFolder(FbxFolder, assetsFolder);
            Draft.Prune();
            Changed();
        }

        public void SetExtract(bool texture, string name, bool on)
        {
            (texture ? Draft.TextureEntry(name) : Draft.MaterialEntry(name)).Extract = on;
            Draft.Prune();
            Changed();
        }

        public bool IsTicked(bool texture, string name) =>
            !(texture ? Draft.Textures : Draft.Materials).TryGetValue(name, out ModelExtractEntry? entry) || entry.Extract;

        public void SetExtractOnSave(bool on)
        {
            Draft.ExtractOnSave = on;
            Changed();
        }

        private string FolderOf(bool texture, string name)
        {
            string def = texture ? DefaultTextureFolder : DefaultMaterialFolder;
            if ((texture ? Draft.Textures : Draft.Materials).TryGetValue(name, out ModelExtractEntry? entry) && entry.Folder.Length > 0)
                return ModelImportSettings.ResolveFolder(FbxFolder, entry.Folder) ?? def;
            return def;
        }

        private static string? LivePath(string guid) =>
            guid.Length > 0 && ProjectService.Assets is { } assets && assets.PathOf(guid) is string path && !EngineAssets.IsEnginePath(path) ? path : null;

        public string MaterialFileName(string name) => SafeName($"{Name}_{name}") + MaterialAsset.Extension;

        // Where a material's .xcm is (once extracted) or will be written.
        public string MaterialDestination(string name) =>
            Draft.Materials.TryGetValue(name, out ModelExtractEntry? entry) && LivePath(entry.Asset) is string live
                ? live : FolderOf(false, name) + "/" + MaterialFileName(name);

        public ModelExtractStatus MaterialStatus(string name) =>
            Draft.Materials.TryGetValue(name, out ModelExtractEntry? entry) && LivePath(entry.Asset) is not null ? ModelExtractStatus.Extracted
            : IsTicked(false, name) ? ModelExtractStatus.ToExtract : ModelExtractStatus.Skipped;

        // A project image with the texture's file name (outside the FBX's own extraction), or null.
        public string? ProjectTexture(string fileName)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            foreach (AssetEntry entry in assets.Index.Entries)
                if (!entry.IsFolder && string.Equals(entry.Name, fileName, StringComparison.OrdinalIgnoreCase))
                    return entry.RelPath;
            return null;
        }

        public string TextureDestination(FbxContents.Texture texture) =>
            Draft.Textures.TryGetValue(texture.Name, out ModelExtractEntry? entry) && LivePath(entry.Asset) is string live ? live
            : texture.EmbeddedSize == 0 && ProjectTexture(texture.Name) is string existing ? existing
            : FolderOf(true, texture.Name) + "/" + SafeName(texture.Name);

        public ModelExtractStatus TextureStatus(FbxContents.Texture texture)
        {
            if (Draft.Textures.TryGetValue(texture.Name, out ModelExtractEntry? entry) && LivePath(entry.Asset) is not null)
                return ModelExtractStatus.Extracted;
            if (texture.EmbeddedSize == 0)
                return ProjectTexture(texture.Name) is not null ? ModelExtractStatus.InProject : ModelExtractStatus.Missing;
            return IsTicked(true, texture.Name) ? ModelExtractStatus.Embedded : ModelExtractStatus.Skipped;
        }

        public int MaterialsToExtract => Contents.Materials.Count(m => MaterialStatus(m.Name) == ModelExtractStatus.ToExtract);
        public int TexturesToExtract => Contents.TextureFiles.Count(t => TextureStatus(t) == ModelExtractStatus.Embedded);
        public int ExtractCount => MaterialsToExtract + TexturesToExtract;

        // Writes every ticked embedded texture, then every ticked material, into their folders; links textures already in
        // the project; resolves the submeshes waiting for an FBX material. Existing files at a destination are kept and
        // linked, never overwritten. Returns (materials, textures) written or linked.
        public (int Materials, int Textures) Extract()
        {
            if (ProjectService.Assets is not { } assets || Error is not null)
                return (0, 0);
            int texturesDone = 0, materialsDone = 0;
            List<(FbxContents.Texture Texture, string Path)> written = new();
            foreach (FbxContents.Texture texture in Contents.TextureFiles)
            {
                ModelExtractStatus status = TextureStatus(texture);
                if (status == ModelExtractStatus.InProject && ProjectTexture(texture.Name) is string existing)
                {
                    written.Add((texture, existing));
                    continue;
                }
                if (status != ModelExtractStatus.Embedded)
                    continue;
                string target = TextureDestination(texture);
                try
                {
                    string full = assets.FullPath(target);
                    if (!File.Exists(full))
                    {
                        byte[]? bytes = FbxReader.ReadEmbeddedTexture(assets.FullPath(Path), texture.Index, Saved.SourceZUp ? FbxReader.FlagSourceZUp : 0);
                        if (bytes is null)
                        {
                            Debug.LogWarning($"[Models] {texture.Name} has no embedded data to extract");
                            continue;
                        }
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
                        File.WriteAllBytes(full, bytes);
                    }
                    written.Add((texture, target));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Debug.LogError($"[Models] Could not extract {texture.Name} to {target}: {e.Message}");
                }
            }
            if (written.Count > 0)
                assets.Refresh();
            foreach ((FbxContents.Texture texture, string target) in written)
                if (assets.GuidOf(target) is string guid)
                {
                    Draft.TextureEntry(texture.Name).Asset = guid;
                    texturesDone++;
                }

            foreach (FbxContents.Material source in Contents.Materials)
            {
                if (MaterialStatus(source.Name) != ModelExtractStatus.ToExtract)
                    continue;
                string target = MaterialDestination(source.Name);
                string? guid = File.Exists(assets.FullPath(target)) ? assets.GuidOf(target) : null;
                if (guid is null)
                {
                    MaterialAsset material = new()
                    {
                        Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() },
                        Shader = EngineAssets.LitShader,
                    };
                    material.Params["Color"] = source.BaseColor.Select(c => MathF.Round(c, 4)).ToArray();
                    if (AlbedoOf(source) is string albedo)
                        material.Textures["Albedo"] = albedo;
                    string folder = target[..target.LastIndexOf('/')];
                    if (assets.CreateAsset(folder, target[(target.LastIndexOf('/') + 1)..], material.ToJSON()) is null)
                        continue;
                    guid = material.Meta["guid"]!.GetValue<string>();
                }
                Draft.MaterialEntry(source.Name).Asset = guid;
                materialsDone++;
            }
            foreach (AssetItem item in SubmeshItems.ToList())
            {
                string? pending = Draft.PendingOf(item.Guid);
                if (pending is not null && Draft.Materials.TryGetValue(pending, out ModelExtractEntry? entry) && entry.Asset.Length > 0)
                    Draft.SetMaterial(item.Guid, entry.Asset);
            }
            Draft.Prune();
            Changed();
            Debug.Log($"[Models] Extracted {materialsDone} material(s), {texturesDone} texture(s) from {Path}");
            return (materialsDone, texturesDone);
        }

        // The texture GUID a material's colour map becomes: the extracted or linked texture, else a project image named
        // like it.
        private string? AlbedoOf(FbxContents.Material source)
        {
            string name = FbxContents.FileNameOf(source.ColorTexture);
            if (name.Length == 0)
                return null;
            if (Draft.Textures.TryGetValue(name, out ModelExtractEntry? entry) && LivePath(entry.Asset) is not null)
                return entry.Asset;
            return ProjectService.Assets is { } assets && ProjectTexture(name) is string path ? assets.GuidOf(path) : null;
        }

        public void Apply()
        {
            Tags.Apply();
            if (Draft.ExtractOnSave && ExtractCount > 0)
                Extract();
            SaveSettings();
        }

        // Writes the draft without extracting anything.
        public void SaveSettings()
        {
            if (Draft.SameAs(Saved) || ProjectService.Assets is not { } assets)
                return;
            try
            {
                AssetMeta meta = AssetMetaStore.Read(assets.FullPath(Path));
                JsonObject import = meta.ImportSettings;
                Draft.WriteTo(import);
                if (assets.SetImportSettings(Path, import))
                {
                    bool axisChanged = Saved.UpAxis != Draft.UpAxis;
                    Saved = Draft.Clone();
                    Debug.Log($"[Models] Applied the import settings of {Path} ({MeshesOn} of {MeshNames.Count()} meshes, {MappedSubmeshes} submesh material(s))");
                    if (axisChanged)
                        ReadContents();
                    AssetDrafts.Saved(Path, this);
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Models] Could not save the import settings of {Path}: {e.Message}");
            }
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
            Changed();
        }

        public void Reload()
        {
            if (ProjectService.Assets is not { } assets || Error is not null)
                return;
            try
            {
                bool wasZUp = Saved.SourceZUp;
                Saved = ModelImportSettings.FromJSON(AssetMetaStore.Read(assets.FullPath(Path)).ImportSettings);
                Draft = Saved.Clone();
                _metaTime = MetaTime(assets);
                if (wasZUp != Saved.SourceZUp)
                    ReadContents();
                Changed();
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Models] Could not read the import settings of {Path}: {e.Message}");
            }
        }

        public void Reimport()
        {
            if (ProjectService.Assets is { } assets)
                assets.RequestBuild(Path);
        }

        // Reads the build error and the chunk files written again after a build, and the saved settings again when the
        // meta changed elsewhere (another view saved) while this draft has no edits.
        public void RefreshBuildInfo()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            long metaTime = MetaTime(assets);
            if (metaTime != _metaTime)
            {
                _metaTime = metaTime;
                if (!HasPendingChanges && Error is null)
                {
                    try
                    {
                        Saved = ModelImportSettings.FromJSON(AssetMetaStore.Read(assets.FullPath(Path)).ImportSettings);
                        Draft = Saved.Clone();
                        Changed();
                        UndoDrafts.Settle(this);
                    }
                    catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            if (_buildVersion == assets.BuildVersion)
                return;
            _buildVersion = assets.BuildVersion;
            Guid = assets.GuidOf(Path) ?? string.Empty;
            BuildError = Guid.Length == 0 ? null : assets.Pipeline.ManifestOf(Guid)?.Error;
            Outputs.Clear();
            if (Guid.Length == 0)
                return;
            foreach (string extension in OutputExtensions)
                if (assets.Pipeline.FindFile(Guid, extension) is string file && File.Exists(file))
                    Outputs.Add((extension, new FileInfo(file).Length));
        }

        private long MetaTime(AssetDatabase assets)
        {
            string meta = assets.FullPath(Path) + AssetMeta.Extension;
            return File.Exists(meta) ? File.GetLastWriteTimeUtc(meta).Ticks : 0;
        }

        private static string SafeName(string name)
        {
            char[] invalid = System.IO.Path.GetInvalidFileNameChars();
            return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        }

        private void Load()
        {
            if (ProjectService.Assets is not { } assets)
            {
                Error = "No project is open";
                return;
            }
            Guid = assets.GuidOf(Path) ?? string.Empty;
            try
            {
                Saved = ModelImportSettings.FromJSON(AssetMetaStore.Read(assets.FullPath(Path)).ImportSettings);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Error = $"Could not read the meta of {Path}: {e.Message}";
                return;
            }
            Draft = Saved.Clone();
            _metaTime = MetaTime(assets);
            ReadContents();
            RefreshBuildInfo();
        }

        private void ReadContents()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            try
            {
                Contents = FbxReader.ReadContents(assets.FullPath(Path), Saved.SourceZUp ? FbxReader.FlagSourceZUp : 0);
                Error = null;
            }
            catch (Exception e) when (e is InvalidDataException or DllNotFoundException or EntryPointNotFoundException or IOException)
            {
                Error = e.Message;
            }
        }

        public void Dispose() => AssetDrafts.Remove(this);
    }
}
