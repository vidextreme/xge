// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.math;

namespace xgEditor.CoreCLR
{
    // What a material dropped at a point of the Scene view lands on: a MeshRenderer actor and the submesh under the
    // ray, found by testing the triangles of the model's raw geometry (Library .xrv) placed by each drawn part's
    // model-space matrix and the actor's world matrix. Submesh is null when the model's geometry isn't readable
    // (then the material covers the whole actor). Refused carries why a hit actor can't take it.
    internal readonly record struct SubmeshTarget(ActorID Actor, ResourceGUID? Submesh, string SubmeshName, string? Refused);

    internal static class SubmeshPick
    {
        private const long QueryRefreshMilliseconds = 500;

        private sealed class ModelGeometry
        {
            public ResourceHandle Handle;
            public string File = string.Empty;
            public long Time;
            public readonly Dictionary<ResourceGUID, (MeshAssets.RawPart Raw, string Name)> Parts = new();
        }

        private static readonly Dictionary<string, ModelGeometry> _models = new(StringComparer.OrdinalIgnoreCase);
        private static SceneQuery? _query;
        private static long _queryAt;

        public static SubmeshTarget? At(Vector3 origin, Vector3 direction, float maxDistance)
        {
            long now = Environment.TickCount64;
            if (_query is null || now - _queryAt >= QueryRefreshMilliseconds)
            {
                _query = new SceneQuery();
                _queryAt = now;
            }
            Vector3 d = direction.Normalized();
            SubmeshTarget? best = null;
            float bestDistance = float.MaxValue;
            foreach (SceneHit hit in _query.Raycast(origin, d, maxDistance, a => ActorEditorState.ShowHidden || !ActorEditorState.IsHiddenInHierarchy(a)))
            {
                if (hit.Distance > bestDistance)
                    break;
                if (!ComponentData.TryGet(hit.Actor, out MeshRendererData data))
                {
                    if (ArchetypeDriver.IsCompositionActor(hit.Actor) || HasArchetype(hit.Actor))
                    {
                        best ??= new SubmeshTarget(hit.Actor, null, string.Empty, "Archetype parts take materials in the Archetype Editor");
                        bestDistance = MathF.Min(bestDistance, hit.Distance);
                    }
                    continue;
                }
                string? refused = ActorEditorState.IsLockedInHierarchy(hit.Actor) ? $"{ActorTree.GetName(hit.Actor)} is locked" : null;
                if (Triangles(hit.Actor, data, origin, d) is { } part)
                {
                    if (part.Distance < bestDistance)
                    {
                        bestDistance = part.Distance;
                        best = new SubmeshTarget(hit.Actor, part.Submesh, part.Name, refused);
                    }
                    continue;
                }
                if (!Readable(data.Model.ToString()) && best is null)
                {
                    best = new SubmeshTarget(hit.Actor, null, string.Empty, refused);
                    bestDistance = hit.Distance;
                }
            }
            return best;
        }

        // Whether the ray meets a triangle the actor draws before maxDistance; null when its triangles aren't known.
        public static bool? Blocks(ActorID actor, Vector3 origin, Vector3 direction, float maxDistance)
        {
            if (!ComponentData.TryGet(actor, out MeshRendererData data) || HasArchetype(actor) || !Readable(data.Model.ToString()))
                return null;
            return Triangles(actor, data, origin, direction) is { } hit && hit.Distance < maxDistance;
        }

        // Drops the cached boxes and geometry (a drag ended).
        public static void Reset()
        {
            _query = null;
            foreach (ModelGeometry model in _models.Values)
                model.Handle.Dispose();
            _models.Clear();
        }

        private static bool HasArchetype(ActorID actor) => ComponentData.TryGet(actor, out ArchetypeDriverData _);

        private static bool Readable(string model) => Geometry(model) is { Parts.Count: > 0 };

        private static (float Distance, ResourceGUID Submesh, string Name)? Triangles(ActorID actor, in MeshRendererData data, Vector3 origin, Vector3 d)
        {
            if (Geometry(data.Model.ToString()) is not { Parts.Count: > 0 } model || !Resources.GetModel(model.Handle, out ModelInfo info))
                return null;
            float[] actorWorld = Matrix(Transform.Of(actor).LocalToWorld);
            (float Distance, ResourceGUID Submesh, string Name)? best = null;
            for (int i = 0; i < info.PartCount; i++)
            {
                if (!Resources.GetModelPart(model.Handle, i, out ModelPartInfo part) || !Resources.GetModelPartItem(model.Handle, i, out ResourceGUID item))
                    continue;
                if (!model.Parts.TryGetValue(item, out var raw))
                    continue;
                int entry = data.FindSubmesh(item);
                if (entry >= 0 && data.GetSubmesh(entry).Hidden)
                    continue;
                float[] partWorld = new float[16];
                unsafe
                {
                    for (int k = 0; k < 16; k++)
                        partWorld[k] = part.World[k];
                }
                float[] world = Multiply(partWorld, actorWorld);
                if (Nearest(raw.Raw, world, origin, d) is float t && (best is null || t < best.Value.Distance))
                    best = (t, item, raw.Name);
            }
            return best;
        }

        private static float? Nearest(MeshAssets.RawPart raw, float[] m, Vector3 origin, Vector3 d)
        {
            float[] p = raw.Positions;
            uint[] indices = raw.Indices;
            Vector3[] world = new Vector3[raw.VertexCount];
            for (int v = 0; v < world.Length; v++)
                world[v] = Point(m, p[v * 3], p[v * 3 + 1], p[v * 3 + 2]);
            float? nearest = null;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                if (indices[i] >= world.Length || indices[i + 1] >= world.Length || indices[i + 2] >= world.Length)
                    continue;
                if (PlacementMath.RayTriangle(origin, d, world[indices[i]], world[indices[i + 1]], world[indices[i + 2]]) is float t && (nearest is null || t < nearest))
                    nearest = t;
            }
            return nearest;
        }

        private static ModelGeometry? Geometry(string model)
        {
            if (model.Length == 0 || ProjectService.Assets is not { } assets)
                return null;
            if (!_models.TryGetValue(model, out ModelGeometry? geometry))
            {
                geometry = new ModelGeometry();
                uint type = Resources.FindType(Resources.ModelType);
                if (type != 0 && ResourceID.TryParse(model, out ResourceID id))
                    geometry.Handle = Resources.Acquire(type, id);
                _models[model] = geometry;
            }
            if (geometry.Handle.State != ResourceState.Ready)
                return geometry;
            if ((assets.Pipeline.FindFile(model, MeshAssets.RawMeshExtension) ?? EngineRawFile(model)) is not string file)
                return geometry;
            long time = File.Exists(file) ? File.GetLastWriteTimeUtc(file).Ticks : 0;
            if (file == geometry.File && time == geometry.Time)
                return geometry;
            geometry.File = file;
            geometry.Time = time;
            geometry.Parts.Clear();
            try
            {
                ChunkFile chunks = ChunkFile.Parse(File.ReadAllBytes(file));
                Dictionary<string, AssetItem> items = ModelSubmeshes.Of(model).GroupBy(i => i.Guid, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                foreach (ChunkItem item in chunks.Items)
                    if (items.TryGetValue(item.Guid, out AssetItem? meta) && ResourceID.TryParse(meta.Guid, out ResourceID itemId))
                        geometry.Parts[itemId.File] = (MeshAssets.ReadRawPart(new AssetDataItem(meta.Kind, meta.Path, item.Chunks)), meta.Path);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                geometry.Parts.Clear();
            }
            return geometry;
        }

        // A built-in model's raw geometry, built by xgEngineData into gameroot/engine/data/models.
        private static string? EngineRawFile(string model)
        {
            if (!EngineAssets.IsEngine(model) || !ResourceID.TryParse(model, out ResourceID id))
                return null;
            string file = Path.Combine(EngineAssets.Directory, "..", "data", "models", id.File.ToString().ToLowerInvariant() + MeshAssets.RawMeshExtension);
            return File.Exists(file) ? Path.GetFullPath(file) : null;
        }

        private static float[] Matrix(Matrix4x4 m) => new[]
        {
            m.m00, m.m01, m.m02, m.m03,
            m.m10, m.m11, m.m12, m.m13,
            m.m20, m.m21, m.m22, m.m23,
            m.m30, m.m31, m.m32, m.m33,
        };

        private static float[] Multiply(float[] a, float[] b)
        {
            float[] r = new float[16];
            for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                    r[row * 4 + col] = a[row * 4] * b[col] + a[row * 4 + 1] * b[4 + col] + a[row * 4 + 2] * b[8 + col] + a[row * 4 + 3] * b[12 + col];
            return r;
        }

        private static Vector3 Point(float[] m, float x, float y, float z) =>
            new(x * m[0] + y * m[4] + z * m[8] + m[12], x * m[1] + y * m[5] + z * m[9] + m[13], x * m[2] + y * m[6] + z * m[10] + m[14]);
    }
}
