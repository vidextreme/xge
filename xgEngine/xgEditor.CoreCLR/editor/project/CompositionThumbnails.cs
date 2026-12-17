// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // Rendered thumbnails of compositions, stored as Library/Data/<data folder>/<guid>.thumb.png next to the data they
    // come from: materials as a sphere drawn with the built material, archetypes (.xco) as their saved tree
    // (ArchetypeDrawList) framed by its bounds, models as every mesh with its mapped material. Built-in assets' thumbnails
    // go to Library/Thumbnails (the sweep would delete them from Library/Data). The pipeline's orphan sweep deletes them with their asset, and they're never in a build
    // manifest, so players don't ship them. A thumbnail is stale when it's missing or older than the composition's data
    // or the data it uses (shaders, textures, models, materials); stale ones are queued and rendered one at a time in a
    // hidden render view, then read back and written as PNG.
    public static unsafe class CompositionThumbnails
    {
        public const int Size = 128;
        public const string Suffix = ".thumb.png";
        private const int TimeoutFrames = 300;
        private const long CheckIntervalMilliseconds = 1000;

        private sealed class Job
        {
            public required string Guid;
            public ResourceHandle Handle;
            public int Frames;
            public int DrawnAt = -1;
            public ArchetypeAsset? Archetype;
            public ArchetypeDrawList? Draws;
        }

        private static readonly Queue<string> _queue = new();
        private static readonly HashSet<string> _queued = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (long CheckedAt, DateTime Version)> _checks = new(StringComparer.OrdinalIgnoreCase);
        // When a render failed (nothing to draw, timed out): not tried again until the data is newer.
        private static readonly Dictionary<string, DateTime> _failed = new(StringComparer.OrdinalIgnoreCase);
        private static Job? _job;
        private static ulong _view;

        // Raised on the main thread after a thumbnail was written (asset GUID, PNG path).
        public static event Action<string, string>? Written;

        public static bool Supports(AssetEntry entry) =>
            (entry.Kind == AssetKind.Material && MaterialAsset.IsMaterial(entry.RelPath)) || (entry.Kind == AssetKind.Archetype && ArchetypeAsset.IsArchetype(entry.RelPath))
            || IsModel(entry.RelPath) || (entry.Kind == AssetKind.Prefab && PrefabAsset.IsPrefab(entry.RelPath));

        private static bool IsModel(string path) => AssetIndex.KindOf(Path.GetExtension(path).TrimStart('.')) == AssetKind.Mesh
            && (EngineAssets.IsEnginePath(path) || ProjectService.Assets?.Pipeline.CanImport(path) == true);

        // The GUID of a project or built-in asset.
        public static string? GuidOf(AssetEntry entry) =>
            EngineAssets.IsEnginePath(entry.RelPath) ? EngineAssets.GuidOf(entry.RelPath) : ProjectService.Assets?.GuidOf(entry.RelPath);

        // The thumbnail file of a composition, or null without a project.
        public static string? PathFor(string guid)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            string? path = assets.PathOf(guid);
            if (EngineAssets.IsEnginePath(path))
                return Path.Combine(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(assets.Pipeline.Root))!, "Thumbnails", guid.ToLowerInvariant() + Suffix);
            string folder = path is not null && ArchetypeAsset.IsArchetype(path) ? "Archetypes" : path is not null && IsModel(path) ? "Models"
                : path is not null && PrefabAsset.IsPrefab(path) ? "Prefabs" : "Materials";
            return Path.Combine(assets.Pipeline.Root, folder, guid.ToLowerInvariant() + Suffix);
        }

        // The thumbnail's write time when it's usable (MinValue when there is none yet). Queues a render when it's
        // missing or stale (checked at most once a second per asset); an old thumbnail stays shown meanwhile.
        public static DateTime Version(AssetEntry entry)
        {
            if (GuidOf(entry) is not string guid || PathFor(guid) is not string path)
                return DateTime.MinValue;
            long now = Environment.TickCount64;
            if (_checks.TryGetValue(guid, out var check) && now - check.CheckedAt < CheckIntervalMilliseconds)
                return check.Version;
            DateTime version = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            DateTime tried = _failed.TryGetValue(guid, out DateTime failed) && failed > version ? failed : version;
            if (Newest(entry, guid) is DateTime newest && newest > tried)
                Request(guid);
            _checks[guid] = (now, version);
            return version;
        }

        // Queues a render of the composition's thumbnail.
        public static void Request(string guid)
        {
            if (_queued.Add(guid))
                _queue.Enqueue(guid);
        }

        // Drops the cached staleness checks (a thumbnail was written or deleted outside this class).
        public static void Forget(string guid) => _checks.Remove(guid);

        // Advances the current render (call once per editor frame, before the frame renders).
        public static void Update()
        {
            if (SceneViews.HasRenderer() == 0 || ProjectService.Assets is null)
                return;
            if (_job is null)
            {
                if (!_queue.TryDequeue(out string? guid))
                    return;
                _queued.Remove(guid);
                if (ProjectService.Assets.PathOf(guid) is string objectPath && ArchetypeAsset.IsArchetype(objectPath))
                {
                    try
                    {
                        _job = new Job { Guid = guid, Archetype = ArchetypeAsset.Read(ProjectService.Assets.FullPath(objectPath)), Draws = new ArchetypeDrawList() };
                    }
                    catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
                    {
                        Debug.LogWarning($"[Thumbnails] Could not read {objectPath}: {e.Message}");
                    }
                    return;
                }
                if (ProjectService.Assets.PathOf(guid) is string prefabPath && PrefabAsset.IsPrefab(prefabPath))
                {
                    if (PrefabThumbnails.ToArchetype(guid) is ArchetypeAsset prefab)
                        _job = new Job { Guid = guid, Archetype = prefab, Draws = new ArchetypeDrawList() };
                    else
                        _failed[guid] = DateTime.UtcNow;
                    return;
                }
                if (ProjectService.Assets.PathOf(guid) is string modelPath && IsModel(modelPath))
                {
                    _job = new Job { Guid = guid, Archetype = ModelArchetype(guid, modelPath), Draws = new ArchetypeDrawList() };
                    return;
                }
                uint type = Resources.FindType(Resources.MaterialType);
                if (type == 0 || !ResourceID.TryParse(guid, out ResourceID id))
                    return;
                _job = new Job { Guid = guid, Handle = Resources.Acquire(type, id) };
            }

            Job job = _job;
            job.Frames++;
            if (job.Archetype is not null && job.Draws is not null)
            {
                UpdateObject(job);
                return;
            }
            ResourceState state = job.Handle.State;
            if (state is ResourceState.Failed or ResourceState.Invalid || job.Frames > TimeoutFrames)
            {
                _failed[job.Guid] = DateTime.UtcNow;
                Debug.LogWarning($"[Thumbnails] Could not render {ProjectService.Assets.PathOf(job.Guid) ?? job.Guid} ({(job.Frames > TimeoutFrames ? "timed out" : state.ToString())})");
                Finish(job);
                return;
            }
            if (job.DrawnAt < 0)
            {
                ulong material = state == ResourceState.Ready ? Resources.ResolveMaterial(job.Handle) : 0;
                if (material == 0 || !EnsureView())
                    return;
                SetCamera(new Vector3(0.0f, 0.0f, 0.0f), 3.4f, 0.05f, 50.0f);
                SceneViews.MaterialDraw draw = default;
                draw.Mesh = PreviewShapes.Get(PreviewShape.Sphere);
                draw.Material = material;
                for (int i = 0; i < 16; i++)
                    draw.World[i] = i % 5 == 0 ? 1.0f : 0.0f;
                SceneViews.SetMaterialDraws(_view, &draw, draw.Mesh != 0 ? 1u : 0u);
                job.DrawnAt = job.Frames;
                return;
            }
            if (job.Frames < job.DrawnAt + 2)
                return;
            Write(job);
            Finish(job);
        }

        // An object: waits until its models and materials are loaded, frames its bounds, draws, then reads back.
        private static void UpdateObject(Job job)
        {
            if (job.DrawnAt < 0)
            {
                job.Draws!.Build(job.Archetype!, false);
                if (!job.Draws.Complete && job.Frames <= TimeoutFrames)
                    return;
                if (job.Draws.Draws.Count == 0 || !EnsureView())
                {
                    _failed[job.Guid] = DateTime.UtcNow;
                    if (job.Draws.Draws.Count == 0)
                        Debug.LogWarning($"[Thumbnails] {ProjectService.Assets?.PathOf(job.Guid) ?? job.Guid} draws nothing; it keeps its icon");
                    Finish(job);
                    return;
                }
                float radius = job.Draws.Radius;
                SetCamera(job.Draws.Center, radius / MathF.Sin(0.3f) * 1.05f, MathF.Max(radius * 0.01f, 0.01f), MathF.Max(radius * 40.0f, 50.0f));
                job.Draws.Submit(_view);
                job.DrawnAt = job.Frames;
                return;
            }
            if (job.Frames < job.DrawnAt + 2)
                return;
            Write(job);
            Finish(job);
        }

        // A model as an archetype: every submesh with its mapped material, or the whole model without submesh items.
        private static ArchetypeAsset ModelArchetype(string guid, string path)
        {
            AssetDatabase assets = ProjectService.Assets!;
            ArchetypeAsset asset = new();
            if (AssetMetaStore.TryRead(assets.FullPath(path), out AssetMeta? meta) && meta is not null)
            {
                asset = ArchetypeAsset.FromModel("Model", guid, meta.Items);
                foreach (ArchetypePartAsset part in asset.Objects.SelectMany(o => o.Parts))
                    if (meta.Items.FirstOrDefault(i => i.Guid == part.Submesh) is AssetItem item)
                        part.Material = ModelSubmeshes.MappedMaterial(guid, item);
            }
            if (asset.Objects.All(o => o.Parts.Count == 0))
            {
                asset.Objects.Clear();
                ArchetypeNodeAsset node = new() { Id = AssetMeta.NewGuid(), Name = "Model", Kind = ArchetypeNodeKind.Mesh, Model = guid };
                node.Parts.Add(new ArchetypePartAsset());
                asset.Objects.Add(node);
            }
            return asset;
        }

        // The write time of the newest data a thumbnail shows (its own and what it uses), or null before it's built.
        private static DateTime? Newest(AssetEntry entry, string guid)
        {
            if (EngineAssets.IsEnginePath(entry.RelPath))
                return entry.Modified.ToUniversalTime();
            AssetPipeline pipeline = ProjectService.Assets!.Pipeline;
            if (PrefabAsset.IsPrefab(entry.RelPath))
                return NewestPrefab(entry, guid, pipeline);
            bool archetype = ArchetypeAsset.IsArchetype(entry.RelPath);
            bool model = !archetype && IsModel(entry.RelPath);
            if (pipeline.FindFile(guid, archetype ? ArchetypeAssets.ProcessedExtension : model ? MeshAssets.ProcessedExtension : MaterialAssets.ProcessedExtension) is not string data)
                return null;
            DateTime newest = File.GetLastWriteTimeUtc(data);
            string[] uses = archetype ? new[] { MeshAssets.ProcessedExtension, MaterialAssets.ProcessedExtension }
                : model ? new[] { MaterialAssets.ProcessedExtension }
                : new[] { ShaderAssets.ProcessedExtension, TextureAssets.ProcessedExtension };
            try
            {
                IEnumerable<string> references = archetype ? ArchetypeAsset.Read(entry.FullPath).ReferencedGuids()
                    : model ? ModelArchetype(guid, entry.RelPath).Objects.SelectMany(o => o.Parts).Select(p => p.Material).Where(m => AssetMeta.IsValidGuid(m)).Distinct()
                    : MaterialAsset.Read(entry.FullPath).ReferencedGuids();
                foreach (string reference in references)
                {
                    string? file = uses.Select(extension => pipeline.FindFile(reference, extension)).FirstOrDefault(f => f is not null);
                    if (file is not null && File.GetLastWriteTimeUtc(file) > newest)
                        newest = File.GetLastWriteTimeUtc(file);
                }
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException)
            {
            }
            return newest;
        }

        // A prefab has no built data: its file, its bases' and nested prefabs' files, and the models and materials it draws.
        private static DateTime NewestPrefab(AssetEntry entry, string guid, AssetPipeline pipeline)
        {
            DateTime newest = File.GetLastWriteTimeUtc(entry.FullPath);
            if (PrefabCache.Get(guid) is PrefabAsset asset)
            {
                foreach (string dependency in asset.Dependencies())
                    if (PrefabCache.PathOf(dependency) is string path && ProjectService.Assets!.FullPath(path) is string full && File.Exists(full) && File.GetLastWriteTimeUtc(full) > newest)
                        newest = File.GetLastWriteTimeUtc(full);
                foreach (string reference in PrefabThumbnails.ReferencedGuids(guid))
                {
                    string? file = new[] { MeshAssets.ProcessedExtension, MaterialAssets.ProcessedExtension }.Select(extension => pipeline.FindFile(reference, extension)).FirstOrDefault(f => f is not null);
                    if (file is not null && File.GetLastWriteTimeUtc(file) > newest)
                        newest = File.GetLastWriteTimeUtc(file);
                }
            }
            return newest;
        }

        private static bool EnsureView()
        {
            if (_view != 0)
                return true;
            _view = SceneViews.Create(Size, Size);
            if (_view == 0)
                return false;
            SceneViews.SetFlags(_view, SceneViews.FlagHideTestScene | SceneViews.FlagHideSceneDraws);
            return true;
        }

        private static void SetCamera(Vector3 target, float distance, float near, float far)
        {
            const float yaw = 0.6f;
            const float pitch = 0.35f;
            SceneViews.Camera camera = default;
            camera.Eye = new Vector3(target.x + MathF.Sin(yaw) * MathF.Cos(pitch) * distance, target.y + MathF.Sin(pitch) * distance,
                target.z - MathF.Cos(yaw) * MathF.Cos(pitch) * distance);
            camera.Target = target;
            camera.Up = new Vector3(0.0f, 1.0f, 0.0f);
            camera.FovY = 0.6f;
            camera.NearZ = near;
            camera.FarZ = far;
            camera.ClearColor = new Color(0.0f, 0.0f, 0.0f, 0.0f);
            SceneViews.SetCamera(_view, &camera);
        }

        private static void Write(Job job)
        {
            if (PathFor(job.Guid) is not string path)
                return;
            byte[] pixels = new byte[Size * Size * 4];
            fixed (byte* p = pixels)
            {
                if (SceneViews.Read(_view, p, (ulong)pixels.Length) == 0)
                {
                    Debug.LogWarning($"[Thumbnails] Could not read back the thumbnail of {job.Guid}");
                    return;
                }
            }
            string temporary = path + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (!ImageFile.SavePNG(temporary, pixels, Size, Size))
                {
                    Debug.LogWarning($"[Thumbnails] Could not write {temporary}");
                    return;
                }
                File.Move(temporary, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Thumbnails] Could not write {path}: {e.Message}");
                return;
            }
            _checks.Remove(job.Guid);
            int opaque = 0;
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0)
                    opaque++;
            Debug.Log($"[Thumbnails] Wrote {Path.GetFileName(path)} for {ProjectService.Assets?.PathOf(job.Guid) ?? job.Guid}: {Size}x{Size}, {opaque} drawn pixel(s)");
            Written?.Invoke(job.Guid, path);
        }

        private static void Finish(Job job)
        {
            if (_view != 0)
                SceneViews.SetMaterialDraws(_view, null, 0);
            if (job.Handle.Value != 0)
                job.Handle.Dispose();
            job.Draws?.Dispose();
            _job = null;
        }
    }
}
