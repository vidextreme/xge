// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A prefab as something CompositionThumbnails can draw: its resolved actors as an archetype tree (same parents and
    // local poses), every actor with a Mesh Renderer as a Mesh Object drawing that model with its materials. A prefab
    // with no Mesh Renderer draws nothing and keeps its icon.
    public static class PrefabThumbnails
    {
        private const string MeshRendererType = "xg.MeshRenderer, xgSharedKit.Managed";
        private const int MaxSubmeshes = 8;

        public static int Renderables(PrefabResolved resolved) => resolved.Live.Count(a => MeshOf(a.Actor) is not null);

        public static ArchetypeAsset? ToArchetype(string guid)
        {
            if (PrefabCache.Get(guid) is null)
                return null;
            PrefabResolved resolved = PrefabResolver.Resolve(guid, PrefabCache.Library);
            return ToArchetype(resolved);
        }

        public static ArchetypeAsset ToArchetype(PrefabResolved resolved)
        {
            ArchetypeAsset asset = new();
            Dictionary<string, string> ids = new(StringComparer.OrdinalIgnoreCase);
            foreach (PrefabResolvedActor actor in resolved.Live.Where(a => a.Placeholder == PrefabPlaceholder.None))
                ids[actor.Path] = AssetMeta.NewGuid();
            foreach (PrefabResolvedActor actor in resolved.Live.Where(a => a.Placeholder == PrefabPlaceholder.None))
            {
                bool root = string.Equals(actor.Path, resolved.Root, StringComparison.OrdinalIgnoreCase);
                ArchetypeNodeAsset node = new()
                {
                    Id = ids[actor.Path],
                    Name = actor.Name,
                    Parent = !root && ids.TryGetValue(actor.Parent, out string? parent) ? parent : string.Empty,
                    Position = root ? new[] { 0.0f, 0.0f, 0.0f } : (float[])actor.Actor.Position.Clone(),
                    Rotation = (float[])actor.Actor.Rotation.Clone(),
                    Scale = (float[])actor.Actor.Scale.Clone(),
                };
                if (MeshOf(actor.Actor) is { } mesh)
                {
                    node.Kind = ArchetypeNodeKind.Mesh;
                    node.Model = mesh.Model;
                    node.Parts.AddRange(mesh.Parts);
                }
                asset.Objects.Add(node);
            }
            return asset;
        }

        // The model and parts a Mesh Renderer draws (one part for the whole model without submesh entries).
        private static (string Model, List<ArchetypePartAsset> Parts)? MeshOf(SceneActorAsset actor)
        {
            foreach (SceneComponentAsset component in actor.Components)
            {
                if (!string.Equals(ComponentTypeKeys.Current(component.Type), MeshRendererType, StringComparison.Ordinal) || component.Data.Count == 0)
                    continue;
                JsonObject data = component.Data[0];
                string model = Guid(Value(data["Model"])?["Guid"]);
                if (!AssetMeta.IsValidGuid(model))
                    continue;
                string material = Guid(Value(data["Material"])?["Guid"]);
                List<ArchetypePartAsset> parts = new();
                int count = Value(data["SubmeshCount"]) is JsonValue n && n.TryGetValue(out int c) ? c : 0;
                for (int i = 0; i < Math.Min(count, MaxSubmeshes); i++)
                {
                    if (Value(data["Submesh" + i]) is not JsonObject entry)
                        continue;
                    if (entry["Flags"]?.ToString().Contains("Hidden", StringComparison.Ordinal) == true)
                        continue;
                    string submesh = Guid(entry["Submesh"]);
                    string own = Guid(entry["Material"]?["Guid"]);
                    if (AssetMeta.IsValidGuid(submesh))
                        parts.Add(new ArchetypePartAsset { Submesh = submesh, Material = AssetMeta.IsValidGuid(own) ? own : AssetMeta.IsValidGuid(material) ? material : string.Empty });
                }
                if (parts.Count == 0)
                    parts.Add(new ArchetypePartAsset { Material = AssetMeta.IsValidGuid(material) ? material : string.Empty });
                return (model, parts);
            }
            return null;
        }

        private static JsonNode? Value(JsonNode? node) => node is JsonObject json && json.ContainsKey("value") ? json["value"] : node;

        private static string Guid(JsonNode? node)
        {
            if (node is not JsonObject json || json["Hi"] is not JsonValue hi || json["Lo"] is not JsonValue lo
                || !hi.TryGetValue(out ulong h) || !lo.TryGetValue(out ulong l) || (h == 0 && l == 0))
                return string.Empty;
            return $"{h:x16}{l:x16}";
        }

        // Asset GUIDs the thumbnail depends on (models and materials), for staleness.
        public static IEnumerable<string> ReferencedGuids(string guid) => ToArchetype(guid)?.ReferencedGuids() ?? Enumerable.Empty<string>();
    }
}
