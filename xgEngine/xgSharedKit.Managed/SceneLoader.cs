// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Buffers.Binary;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg
{
    // Opens a built scene (Library/Data/Scenes/<guid>.xdn, or the player's data folder) in the calling module: creates
    // its actors with their parents, transforms and components, and applies the saved field and data values. The game
    // module opens the Start Scene this way when the player starts (GameScriptHost.Init). Composition overrides aren't
    // applied yet.
    public static class SceneLoader
    {
        public const string Extension = "xdn";
        public const int LayoutVersion = 1;

        private static readonly uint _item = Tag("ITEM");
        private static readonly uint _header = Tag("SCHD");
        private static readonly uint _actors = Tag("SCAC");

        public static bool Load(ResourceGUID scene)
        {
            ScriptThread.CheckMain("SceneLoader.Load");
            byte[]? bytes = Resources.ReadFile(scene, Extension);
            if (bytes is null)
            {
                Debug.LogError($"[Scenes] Scene {scene} isn't built ({scene}.{Extension} is in no data folder)");
                return false;
            }
            if (Resources.ValidateChunkFile(bytes) != ChunkFileStatus.Valid || !TryFirstItem(bytes, out ResourceGUID item)
                || !Resources.FindChunk(bytes, item, _header, out ulong headerOffset, out ulong headerSize) || headerSize < 16
                || !Resources.FindChunk(bytes, item, _actors, out ulong offset, out ulong size))
            {
                Debug.LogError($"[Scenes] Scene {scene} has unreadable data");
                return false;
            }
            ReadOnlySpan<byte> header = bytes.AsSpan((int)headerOffset, (int)headerSize);
            int version = BinaryPrimitives.ReadInt32LittleEndian(header);
            if (version < 1 || version > LayoutVersion)
            {
                Debug.LogError($"[Scenes] Scene {scene} has layout {version}; this runtime reads up to {LayoutVersion}");
                return false;
            }
            int skippedOverrides = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            JsonArray? actors;
            try
            {
                actors = JsonNode.Parse(bytes.AsSpan((int)offset, (int)size)) as JsonArray;
            }
            catch (JsonException e)
            {
                Debug.LogError($"[Scenes] Scene {scene} has unreadable actors: {e.Message}");
                return false;
            }
            (int actorCount, int componentCount) = Create(actors ?? new JsonArray());
            Debug.Log($"[Scenes] Loaded {scene}: {actorCount} actor(s), {componentCount} component(s)");
            if (skippedOverrides > 0)
                Debug.LogWarning($"[Scenes] Scene {scene}: {skippedOverrides} Composition Actor override(s) not applied (not supported at runtime yet)");
            return true;
        }

        private static (int Actors, int Components) Create(JsonArray actors)
        {
            List<ActorID?> created = new();
            List<(Actor Actor, string Name, JsonObject Json)> actorsMade = new();
            List<string> skipped = new();
            int components = 0;
            foreach (JsonNode? node in actors)
            {
                if (node is not JsonObject json)
                {
                    created.Add(null);
                    continue;
                }
                string name = json["name"] is JsonValue nameValue && nameValue.TryGetValue(out string? text) && text.Length > 0 ? text : "Actor";
                Actor actor = Actor.Create(name);
                created.Add(actor.ID);
                int parent = json["parent"] is JsonValue parentValue && parentValue.TryGetValue(out int index) ? index : -1;
                if (parent >= 0 && parent < created.Count - 1 && created[parent] is ActorID parentId)
                    ActorTree.SetParent(actor.ID, parentId, false);
                if (json["transform"] is JsonObject transform)
                    actor.AddTransform().Local = ReadTransform(transform);
                actorsMade.Add((actor, name, json));
            }
            foreach ((Actor actor, string name, JsonObject json) in actorsMade)
                foreach (JsonNode? entry in json["components"] as JsonArray ?? new JsonArray())
                {
                    if (entry is not JsonObject component)
                        continue;
                    ActorRef.MapIds(component["fields"], value => value.TryGetValue(out string? text) && text.StartsWith('#')
                        && int.TryParse(text.AsSpan(1), out int index) && index >= 0 && index < created.Count && created[index] is ActorID target
                        ? JsonValue.Create((ulong)target) : null);
                    if (AddComponent(actor, name, component, skipped))
                        components++;
                }
            foreach (string item in skipped)
                Debug.LogWarning($"[Scenes] Not loaded: {item}");
            return (created.Count(c => c is not null), components);
        }

        private static bool AddComponent(Actor actor, string actorName, JsonObject saved, List<string> skipped)
        {
            string key = saved["type"] is JsonValue typeValue && typeValue.TryGetValue(out string? text) ? text : string.Empty;
            Type? type = key.Length == 0 ? null : ActorRegistry.FindOwnType(key, false);
            if (type is null)
            {
                skipped.Add($"{actorName}: {key} (type not found)");
                return false;
            }
            object component;
            try
            {
                component = actor.AddComponent(type);
            }
            catch (Exception e)
            {
                skipped.Add($"{actorName}: {key} ({(e as TargetInvocationException)?.InnerException?.Message ?? e.Message})");
                return false;
            }
            foreach (string field in ReloadState.ApplyFields(component, saved["fields"] as JsonObject))
                skipped.Add($"{actorName}: {field}");
            if (component is ComponentDataSet set && saved["data"] is JsonArray data)
            {
                for (int i = 0; i < data.Count && i < set.DataCount; i++)
                {
                    if (set.GetData(i) is not object element)
                        continue;
                    foreach (string field in ReloadState.ApplyFields(element, data[i] as JsonObject))
                        skipped.Add($"{actorName}: {field}");
                    set.SetData(i, element);
                }
            }
            return true;
        }

        private static TransformData ReadTransform(JsonObject json)
        {
            float[] position = Floats(json["position"], 0.0f, 0.0f, 0.0f);
            float[] rotation = Floats(json["rotation"], 0.0f, 0.0f, 0.0f, 1.0f);
            float[] scale = Floats(json["scale"], 1.0f, 1.0f, 1.0f);
            return new TransformData
            {
                PositionX = position[0], PositionY = position[1], PositionZ = position[2],
                RotationX = rotation[0], RotationY = rotation[1], RotationZ = rotation[2], RotationW = rotation[3],
                ScaleX = scale[0], ScaleY = scale[1], ScaleZ = scale[2],
            };
        }

        private static float[] Floats(JsonNode? node, params float[] fallback)
        {
            if (node is JsonArray array)
                for (int i = 0; i < Math.Min(array.Count, fallback.Length); i++)
                    if (array[i] is JsonNode number)
                        fallback[i] = JSONNumber.ReadSingle(number);
            return fallback;
        }

        internal static bool TryFirstItem(ReadOnlySpan<byte> data, out ResourceGUID item)
        {
            const int fileHeader = 32;
            const int chunkHeader = 24;
            int cursor = fileHeader;
            while (data.Length - cursor >= chunkHeader)
            {
                uint type = BinaryPrimitives.ReadUInt32LittleEndian(data[cursor..]);
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(data[(cursor + 8)..]);
                int payload = cursor + chunkHeader;
                if (size > (ulong)(data.Length - payload))
                    break;
                if (type == _item && size >= 16)
                {
                    item = new ResourceGUID(BinaryPrimitives.ReadUInt64LittleEndian(data[payload..]), BinaryPrimitives.ReadUInt64LittleEndian(data[(payload + 8)..]));
                    return true;
                }
                int length = (int)size;
                cursor = payload + length + (8 - length % 8) % 8;
            }
            item = default;
            return false;
        }

        private static uint Tag(string name) => (uint)(name[0] | (name[1] << 8) | (name[2] << 16) | (name[3] << 24));
    }
}
