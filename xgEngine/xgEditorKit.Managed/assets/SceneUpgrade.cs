// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // Converts scenes, archetypes and prefabs made before moods held the environment and the reverb. A scene's
    // xg.SceneEnvironment becomes the scene's mood, named after it, and the shadow settings of its directional lights; an
    // xg.ReverbZone becomes a Mood Zone whose mood has only an Audio part (zones that sound the same share one). The rest of a
    // file stays as it is. Nothing is written here: Convert returns the new text and Moods holds the assets it needs, so
    // write those first.
    public sealed class SceneUpgrade
    {
        private const string EnvironmentType = "xg.SceneEnvironment";
        private const string ReverbZoneType = "xg.ReverbZone";
        private const string LightType = "xg.Light";
        private const string MoodZoneType = "xg.MoodZone, xgSharedKit.Managed";
        private const string CastShadows = "CastShadows";

        // The light's fields that the environment had, by the same names.
        private static readonly string[] _shadowFields = { "ShadowDistance", "ShadowStrength", "ShadowCascades", "ShadowCascadeSplits", "ShadowBias", "ShadowNormalBias" };

        private readonly Func<string, MoodAsset?> _moodOf;
        private readonly Func<string, bool> _isTaken;
        private readonly Dictionary<(string Folder, float Wet, float Decay), string> _echoes = new();
        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        // moodOf reads a mood by its GUID (null: there is none); isTaken tells whether a project-relative path exists.
        public SceneUpgrade(Func<string, MoodAsset?> moodOf, Func<string, bool> isTaken)
        {
            _moodOf = moodOf;
            _isTaken = isTaken;
        }

        // The moods to write, by project-relative path.
        public List<(string Path, MoodAsset Mood)> Moods { get; } = new();
        // What a person should look at.
        public List<string> Notes { get; } = new();
        // The largest Shadow Resolution of the environments, 0 without one. It is a project setting now.
        public int ShadowResolution { get; private set; }

        public static bool Handles(string path) => Path.GetExtension(path).ToLowerInvariant() is ".xcs" or ".xco" or ".xcf";

        public static bool IsOld(string text) =>
            text.Contains($"\"{EnvironmentType},", StringComparison.Ordinal) || text.Contains($"\"{ReverbZoneType},", StringComparison.Ordinal);

        // The new text of the file at a project-relative path, or null when nothing in it changes. New moods go in
        // <moodRoot>/Moods.
        public string? Convert(string path, string text, string moodRoot)
        {
            if (!IsOld(text))
                return null;
            JsonNode? root = JsonNode.Parse(text.TrimStart('\uFEFF'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("not a JSON object");
            string folder = moodRoot + "/Moods";
            Dictionary<string, string> used = new();
            bool changed = ConvertZones(document, Path.GetFileNameWithoutExtension(path), folder, used);
            if (Path.GetExtension(path).Equals(".xcs", StringComparison.OrdinalIgnoreCase))
                changed |= ConvertEnvironment(document, path, folder, used);
            else if (text.Contains($"\"{EnvironmentType},", StringComparison.Ordinal))
                Notes.Add($"{path}: its Scene Environment was left as it is; only a scene can have one. Remove it and give the scenes that use it a mood");
            if (!changed)
                return null;
            if (document[AssetMetaStore.EmbeddedKey]?["names"] is JsonObject names)
                foreach ((string guid, string mood) in used)
                    names[guid] = mood;
            return document.ToJsonString(JSONFile.Options) + "\r\n";
        }

        private bool ConvertEnvironment(JsonObject scene, string path, string folder, Dictionary<string, string> used)
        {
            if (scene["actors"] is not JsonArray actors)
                return false;
            List<JsonObject> all = actors.OfType<JsonObject>().ToList();
            Dictionary<string, JsonObject> byId = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonObject actor in all)
                byId[Text(actor["id"])] = actor;
            List<JsonObject> holders = all.Where(a => Components(a).Any(c => IsType(c, EnvironmentType))).ToList();
            if (holders.Count == 0)
                return false;
            JsonObject? holder = holders.Find(a => IsActive(a, byId));
            if (holder is not null)
            {
                JsonObject data = Components(holder).First(c => IsType(c, EnvironmentType))["data"] is JsonArray { Count: > 0 } list && list[0] is JsonObject first ? first : new JsonObject();
                GiveMood(scene, data, path, folder, used);
                GiveShadows(all, data, path);
            }
            if (holders.Count > 1 || holder is null)
                Notes.Add($"{path}: {(holder is null ? "its Scene Environment was off, so it" : "only the first active Scene Environment counted; the others")} went away without a mood");
            foreach (JsonObject actor in holders)
            {
                JsonArray components = actor["components"]!.AsArray();
                for (int i = components.Count - 1; i >= 0; i--)
                    if (components[i] is JsonObject component && IsType(component, EnvironmentType))
                        components.RemoveAt(i);
                if (IsLeftOver(scene, actor, all))
                {
                    actors.Remove(actor);
                    all.Remove(actor);
                }
            }
            return true;
        }

        private void GiveMood(JsonObject scene, JsonObject data, string path, string folder, Dictionary<string, string> used)
        {
            MoodAsset mood = new();
            JsonObject? settings = scene["settings"] as JsonObject;
            if (Text(settings?["mood"]) is { Length: > 0 } had)
            {
                if (_moodOf(had) is { } own)
                {
                    foreach ((string type, string setting, float[] value) in own.ActiveOverrides())
                        mood.Set(type, setting, value);
                    mood.Audio = own.Audio;
                }
                else
                    Notes.Add($"{path}: its mood {had} is missing, so the new one has only the environment");
            }
            void Add(string section, string setting, float[] value)
            {
                if (mood.Find(section)?.Find(setting) is null)
                    mood.Set(section, setting, value);
            }
            float exposure = Number(data, "Exposure", 1.0f);
            Add(xg.Moods.EnvironmentSection, "Ambient", Color(data, "Ambient", 0.55f, 0.62f, 0.75f));
            Add(xg.Moods.EnvironmentSection, "AmbientIntensity", new[] { MathF.Max(Number(data, "AmbientIntensity", 0.25f), 0.0f) });
            Add(xg.Moods.EnvironmentSection, "SkyColor", Color(data, "SkyColor", 0.45f, 0.6f, 0.8f));
            Add(xg.Moods.EnvironmentSection, "Fog", new[] { Has(data["Flags"], "Fog") ? 1.0f : 0.0f });
            Add(xg.Moods.EnvironmentSection, "FogColor", Color(data, "FogColor", 0.62f, 0.7f, 0.8f));
            Add(xg.Moods.EnvironmentSection, "FogStart", new[] { MathF.Max(Number(data, "FogStart", 10.0f), 0.0f) });
            Add(xg.Moods.EnvironmentSection, "FogDensity", new[] { MathF.Max(Number(data, "FogDensity", 0.02f), 0.0f) });
            Add(xg.Moods.EnvironmentSection, "Exposure", new[] { exposure > 0.0f ? exposure : 1.0f });
            if (Enum.TryParse(Text(Value(data["Tonemap"])), out TonemapCurve curve) && curve != TonemapCurve.Neutral)
                Add(xg.Moods.OutputSection, PipelineAsset.TonemapSetting, new[] { (float)curve });
            string guid = Create(mood, Path.GetFileNameWithoutExtension(path), folder, used);
            if (settings is null)
            {
                settings = new JsonObject();
                int before = scene.IndexOf("actors");
                scene.Insert(before, "settings", settings);
            }
            settings["mood"] = guid;
        }

        private void GiveShadows(List<JsonObject> actors, JsonObject data, string path)
        {
            bool shadows = data["Flags"] is null || Has(data["Flags"], "SunShadows");
            int suns = 0;
            foreach (JsonObject light in actors.SelectMany(Components).Where(c => IsType(c, LightType)))
            {
                if (light["data"] is not JsonArray { Count: > 0 } list || list[0] is not JsonObject values
                    || (values["Type"] is not null && Text(Value(values["Type"])) != "Directional") || !Has(values["Flags"], CastShadows))
                    continue;
                if (!shadows)
                {
                    string[] left = Flags(values["Flags"]).Where(f => f != CastShadows).ToArray();
                    values["Flags"]!["value"] = left.Length > 0 ? string.Join(", ", left) : "None";
                    continue;
                }
                suns++;
                foreach (string field in _shadowFields)
                    if (data[field] is { } value)
                        values[field] = value.DeepClone();
            }
            if (!shadows)
                return;
            int resolution = (int)Number(data, "ShadowResolution", GameSettingsFile.DefaultShadowResolution);
            ShadowResolution = Math.Max(ShadowResolution, resolution > 0 ? resolution : GameSettingsFile.DefaultShadowResolution);
            if (suns == 0)
                Notes.Add($"{path}: no directional light of its own casts shadows, so its shadow settings went away");
        }

        // Whether an actor that held the environment is empty now and nothing names it.
        private static bool IsLeftOver(JsonObject scene, JsonObject actor, List<JsonObject> all)
        {
            string id = Text(actor["id"]);
            if (Components(actor).Any() || actor["compositions"] is not null || actor["prefab"] is not null || id.Length == 0)
                return false;
            if (all.Any(a => string.Equals(Text(a["parent"]), id, StringComparison.OrdinalIgnoreCase)))
                return false;
            string text = scene.ToJsonString();
            int first = text.IndexOf(id, StringComparison.OrdinalIgnoreCase);
            return text.IndexOf(id, first + id.Length, StringComparison.OrdinalIgnoreCase) < 0;
        }

        private bool ConvertZones(JsonNode? node, string name, string folder, Dictionary<string, string> used)
        {
            bool changed = false;
            switch (node)
            {
                case JsonObject item:
                    if (IsType(item, ReverbZoneType))
                    {
                        ConvertZone(item, name, folder, used);
                        return true;
                    }
                    if (Text(item["name"]) is { Length: > 0 } own)
                        name = own;
                    foreach (JsonNode? child in item.Select(p => p.Value).ToList())
                        changed |= ConvertZones(child, name, folder, used);
                    break;
                case JsonArray array:
                    foreach (JsonNode? child in array.ToList())
                        changed |= ConvertZones(child, name, folder, used);
                    break;
            }
            return changed;
        }

        private void ConvertZone(JsonObject component, string name, string folder, Dictionary<string, string> used)
        {
            JsonObject old = component["data"] is JsonArray { Count: > 0 } list && list[0] is JsonObject first ? first : new JsonObject();
            float wet = Math.Clamp(Number(old, "Wet", MoodAsset.DefaultWet), 0.0f, 1.0f);
            float decay = Math.Clamp(Number(old, "Decay", MoodAsset.DefaultDecay), 0.1f, 20.0f);
            if (!_echoes.TryGetValue((folder, wet, decay), out string? guid))
            {
                guid = Create(new MoodAsset { Audio = true, Wet = wet, Decay = decay }, name, folder, used);
                _echoes[(folder, wet, decay)] = guid;
            }
            else
                used[guid] = Moods.First(m => Text(m.Mood.Meta?["guid"]) == guid).Path;
            JsonObject zone = new()
            {
                ["Mood"] = Typed("xg.AssetReference", new JsonObject
                {
                    ["Guid"] = new JsonObject { ["Hi"] = System.Convert.ToUInt64(guid[..16], 16), ["Lo"] = System.Convert.ToUInt64(guid[16..], 16) },
                }),
                ["Shape"] = Typed("xg.MoodZoneShape", Value(old["Shape"])?.DeepClone() ?? "Box"),
                ["Priority"] = old["Priority"]?.DeepClone() ?? Typed("System.Int32", 0),
                ["Weight"] = Typed("System.Single", 1),
            };
            zone["BlendDistance"] = old["BlendDistance"]?.DeepClone() ?? Typed("System.Single", 2);
            zone["Size"] = old["Size"]?.DeepClone() ?? Typed("xg.math.Vector3", new JsonObject { ["x"] = 10, ["y"] = 5, ["z"] = 10 });
            component["type"] = MoodZoneType;
            component["data"] = new JsonArray(zone);
        }

        private string Create(MoodAsset mood, string name, string folder, Dictionary<string, string> used)
        {
            name = string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim();
            string path = $"{folder}/{name}{MoodAsset.Extension}";
            for (int i = 2; !_names.Add(path) || _isTaken(path); i++)
                path = $"{folder}/{name} {i}{MoodAsset.Extension}";
            string guid = AssetMeta.NewGuid();
            mood.Meta = new JsonObject { ["guid"] = guid };
            Moods.Add((path, mood));
            used[guid] = path;
            return guid;
        }

        private static bool IsActive(JsonObject actor, Dictionary<string, JsonObject> byId)
        {
            HashSet<JsonObject> seen = new();
            for (JsonObject? at = actor; at is not null && seen.Add(at); byId.TryGetValue(Text(at["parent"]), out at))
                if (at["active"] is JsonValue active && active.TryGetValue(out bool on) && !on)
                    return false;
            return true;
        }

        private static IEnumerable<JsonObject> Components(JsonObject actor) => actor["components"] is JsonArray list ? list.OfType<JsonObject>() : Array.Empty<JsonObject>();

        private static bool IsType(JsonObject component, string type) => Text(component["type"]).Split(',')[0].Trim() == type;

        private static JsonObject Typed(string type, JsonNode value) => new() { ["type"] = type, ["value"] = value };

        // A saved field is { "type": ..., "value": ... }.
        private static JsonNode? Value(JsonNode? field) => (field as JsonObject)?["value"];

        private static string Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;

        private static string[] Flags(JsonNode? field) => Text(Value(field)).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        private static bool Has(JsonNode? field, string flag) => Flags(field).Contains(flag);

        private static float Number(JsonObject data, string field, float fallback) => Value(data[field]) is JsonValue value ? JSONNumber.ReadSingle(value) : fallback;

        private static float[] Color(JsonObject data, string field, float r, float g, float b)
        {
            if (Value(data[field]) is not JsonObject color)
                return new[] { r, g, b, 1.0f };
            float Channel(string name, float fallback) => color[name] is { } value ? JSONNumber.ReadSingle(value) : fallback;
            return new[] { Channel("r", r), Channel("g", g), Channel("b", b), Channel("a", 1.0f) };
        }
    }
}
