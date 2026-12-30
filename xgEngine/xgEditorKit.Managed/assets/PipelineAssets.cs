// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace xg.editor
{
    // What one quality tier changes on a feature: its own enabled state and setting values (unset = the feature's).
    public sealed class PipelineTierAsset
    {
        public bool? Enabled { get; set; }
        public Dictionary<string, float[]> Settings { get; } = new(StringComparer.Ordinal);

        public bool IsEmpty => Enabled is null && Settings.Count == 0;

        public PipelineTierAsset Clone()
        {
            PipelineTierAsset copy = new() { Enabled = Enabled };
            foreach ((string name, float[] values) in Settings)
                copy.Settings[name] = (float[])values.Clone();
            return copy;
        }
    }

    // One feature instance of a pipeline: a registered type, where it runs (gap, list order within the gap), the views
    // it runs for (0 = every kind its type allows), the lowest tier it runs at, its settings, slot bindings and per-tier
    // overrides. Settings the type doesn't declare are kept and ignored.
    public sealed class PipelineFeatureAsset
    {
        public string Id { get; set; } = string.Empty;
        public string Type { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Enabled { get; set; } = true;
        public RenderGap Gap { get; set; } = RenderGap.AfterOpaque;
        public RenderViewKinds Views { get; set; }
        public RenderQualityTier MinTier { get; set; } = RenderQualityTier.Low;
        public Dictionary<string, float[]> Settings { get; } = new(StringComparer.Ordinal);
        // Asset settings (RenderSettingType.Asset) by name: the asset's GUID, 32 hex digits. Stored with the other
        // settings as strings; tiers don't override them.
        public Dictionary<string, string> Assets { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Bindings { get; } = new(StringComparer.Ordinal);
        public Dictionary<RenderQualityTier, PipelineTierAsset> Tiers { get; } = new();

        public PipelineFeatureAsset Clone()
        {
            PipelineFeatureAsset copy = new() { Id = Id, Type = Type, Name = Name, Enabled = Enabled, Gap = Gap, Views = Views, MinTier = MinTier };
            foreach ((string name, float[] values) in Settings)
                copy.Settings[name] = (float[])values.Clone();
            foreach ((string name, string guid) in Assets)
                copy.Assets[name] = guid;
            foreach ((string slot, string entry) in Bindings)
                copy.Bindings[slot] = entry;
            foreach ((RenderQualityTier tier, PipelineTierAsset values) in Tiers)
                copy.Tiers[tier] = values.Clone();
            return copy;
        }

        // Whether the feature runs at a tier: enabled, at or above its minimum tier, and not turned off by the tier.
        public bool RunsAt(RenderQualityTier tier) =>
            tier >= MinTier && (Tiers.TryGetValue(tier, out PipelineTierAsset? values) && values.Enabled is bool enabled ? enabled : Enabled);

        // The value of a setting at a tier (the tier's override, else the feature's), or null when neither sets it.
        public float[]? SettingAt(string name, RenderQualityTier tier) =>
            Tiers.TryGetValue(tier, out PipelineTierAsset? values) && values.Settings.TryGetValue(name, out float[]? overridden) ? overridden
                : Settings.TryGetValue(name, out float[]? own) ? own : null;

        // "<type>" or "<type>/<name>", like the renderer's instance keys.
        public string Key => Name.Length > 0 ? Type + "/" + Name : Type;
    }

    public enum  PipelineBase
    {
        [Description("xg.Forward")]
        Forward,
        [Description("xg.Deferred")]
        Deferred,
    }

    // A render pipeline asset (.xrp): JSON with an embedded meta block, the base pipeline it fills ("xg.Forward") and
    // its feature instances in run order. Quality tiers are overrides inside each feature, so one asset covers every
    // tier. Unknown top-level keys are kept.
    public sealed class PipelineAsset
    {
        public const int CurrentVersion = 1;
        public const string Extension = ".xrp";
        public static readonly string DefaultBase = PipelineBase.Forward.GetDescription();
        public static readonly string DeferredBase = PipelineBase.Deferred.GetDescription();
        // The key of the base pipeline's locked output transform among the Code settings, and its one setting.
        public const string OutputTransformKey = "View.OutputTransform";
        public const string TonemapSetting = "Tonemap";

        public int Version { get; set; } = CurrentVersion;
        public JsonObject? Meta { get; set; }
        public string Base { get; set; } = DefaultBase;
        public List<PipelineFeatureAsset> Features { get; } = new();
        // Stored settings of instances that modules add from code (the pipeline doesn't add them), by instance key
        // ("<type>" or "<type>/<name>"). While the pipeline is active the editor writes them over the values the code
        // gave each matching instance, every time the instance is added.
        public SortedDictionary<string, Dictionary<string, float[]>> Code { get; } = new(StringComparer.Ordinal);
        // Stored Enabled states of instances added from code, by instance key. While the pipeline is active it holds each
        // matching instance at that state, over the code's own SetEnabled calls; the code's latest state comes back when
        // the value is reset or the pipeline stops being active. Saved as "enabled" in the key's "code" entry.
        public SortedDictionary<string, bool> CodeEnabled { get; } = new(StringComparer.Ordinal);
        // Values of Code that replace it at one quality tier, by key. Saved as "tiers" in the key's "code" entry.
        public SortedDictionary<string, SortedDictionary<RenderQualityTier, Dictionary<string, float[]>>> CodeTiers { get; } = new(StringComparer.Ordinal);
        // Every instance key with a stored setting or Enabled state, sorted.
        public IEnumerable<string> CodeKeys => Code.Keys.Union(CodeEnabled.Keys, StringComparer.Ordinal).Union(CodeTiers.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal);
        public JsonObject Extra { get; private set; } = new();

        public static bool IsPipeline(string path) => Path.GetExtension(path).Equals(Extension, StringComparison.OrdinalIgnoreCase);

        public static string NewId() => Convert.ToHexStringLower(Guid.NewGuid().ToByteArray().AsSpan(0, 8));

        public PipelineAsset Clone()
        {
            PipelineAsset copy = new() { Version = Version, Meta = Meta?.DeepClone().AsObject(), Base = Base, Extra = Extra.DeepClone().AsObject() };
            foreach (PipelineFeatureAsset feature in Features)
                copy.Features.Add(feature.Clone());
            foreach ((string key, Dictionary<string, float[]> settings) in Code)
                copy.Code[key] = settings.ToDictionary(s => s.Key, s => (float[])s.Value.Clone(), StringComparer.Ordinal);
            foreach ((string key, bool enabled) in CodeEnabled)
                copy.CodeEnabled[key] = enabled;
            foreach ((string key, SortedDictionary<RenderQualityTier, Dictionary<string, float[]>> tiers) in CodeTiers)
                foreach ((RenderQualityTier tier, Dictionary<string, float[]> settings) in tiers)
                    foreach ((string name, float[] values) in settings)
                        copy.SetCodeSetting(key, name, (float[])values.Clone(), tier);
            return copy;
        }

        // The stored value of a code instance's setting, or of its override at a tier; null when it isn't stored there.
        public float[]? CodeSetting(string key, string name, RenderQualityTier? tier = null) =>
            CodeSettings(key, tier) is { } settings && settings.TryGetValue(name, out float[]? values) ? values : null;

        public void SetCodeSetting(string key, string name, float[] values, RenderQualityTier? tier = null)
        {
            if (CodeSettings(key, tier) is not { } settings)
            {
                settings = new Dictionary<string, float[]>(StringComparer.Ordinal);
                if (tier is not RenderQualityTier level)
                    Code[key] = settings;
                else if (CodeTiers.TryGetValue(key, out SortedDictionary<RenderQualityTier, Dictionary<string, float[]>>? tiers))
                    tiers[level] = settings;
                else
                    CodeTiers[key] = new SortedDictionary<RenderQualityTier, Dictionary<string, float[]>> { [level] = settings };
            }
            settings[name] = values;
        }

        // Drops a stored value (the code's own value runs again). False when it wasn't stored.
        public bool ResetCodeSetting(string key, string name, RenderQualityTier? tier = null)
        {
            if (CodeSettings(key, tier) is not { } settings || !settings.Remove(name))
                return false;
            if (settings.Count > 0)
                return true;
            if (tier is not RenderQualityTier level)
                Code.Remove(key);
            else if (CodeTiers[key].Remove(level) && CodeTiers[key].Count == 0)
                CodeTiers.Remove(key);
            return true;
        }

        private Dictionary<string, float[]>? CodeSettings(string key, RenderQualityTier? tier) =>
            tier is not RenderQualityTier level ? Code.GetValueOrDefault(key)
                : CodeTiers.TryGetValue(key, out SortedDictionary<RenderQualityTier, Dictionary<string, float[]>>? tiers) ? tiers.GetValueOrDefault(level) : null;

        // The stored Enabled state of a code instance, or null (its code decides).
        public bool? CodeEnabledState(string key) => CodeEnabled.TryGetValue(key, out bool enabled) ? enabled : null;

        // Stores an Enabled state for a code instance, or drops it with null. False when nothing changed.
        public bool SetCodeEnabled(string key, bool? enabled)
        {
            if (enabled is bool on)
            {
                if (CodeEnabled.TryGetValue(key, out bool current) && current == on)
                    return false;
                CodeEnabled[key] = on;
                return true;
            }
            return CodeEnabled.Remove(key);
        }

        public PipelineFeatureAsset? Find(string? id) => string.IsNullOrEmpty(id) ? null : Features.FirstOrDefault(f => f.Id == id);

        // The type that publishes the exposure: the renderer runs it before everything else in its gap.
        public const string EyeAdaptationType = "xg.EyeAdaptation";

        // The features of a gap in run order.
        public IEnumerable<PipelineFeatureAsset> InGap(RenderGap gap) => Features.Where(f => f.Gap == gap).OrderBy(f => f.Type == EyeAdaptationType ? 0 : 1);

        // Moves a feature to a gap (at its end, or before another feature of that gap). False when nothing changed.
        public bool Move(string id, RenderGap gap, string? before = null)
        {
            if (Find(id) is not PipelineFeatureAsset feature || before == id)
                return false;
            Features.Remove(feature);
            feature.Gap = gap;
            int index;
            if (Find(before) is PipelineFeatureAsset target && target.Gap == gap)
                index = Features.IndexOf(target);
            else
            {
                int last = Features.FindLastIndex(f => f.Gap == gap);
                index = last >= 0 ? last + 1 : InsertionPoint(gap);
            }
            Features.Insert(index, feature);
            return true;
        }

        // Swaps a feature with the previous (step -1) or next (step 1) feature of its gap. False at either end.
        public bool Step(string id, int step)
        {
            if (Find(id) is not PipelineFeatureAsset feature)
                return false;
            List<PipelineFeatureAsset> gap = InGap(feature.Gap).ToList();
            int at = gap.IndexOf(feature);
            int to = at + step;
            if (to < 0 || to >= gap.Count || (feature.Type == EyeAdaptationType) != (gap[to].Type == EyeAdaptationType))
                return false;
            int a = Features.IndexOf(feature);
            int b = Features.IndexOf(gap[to]);
            (Features[a], Features[b]) = (Features[b], Features[a]);
            return true;
        }

        // Where a gap's first feature goes when the gap is empty: after every feature of an earlier gap.
        private int InsertionPoint(RenderGap gap)
        {
            int index = 0;
            for (int i = 0; i < Features.Count; i++)
                if (Features[i].Gap.RunOrder() < gap.RunOrder())
                    index = i + 1;
            return index;
        }

        // Problems that stop features from being added (types are the registered ones; null skips the type checks).
        public List<string> Problems(IReadOnlyList<RenderFeatureTypeInfo>? types)
        {
            List<string> problems = new();
            HashSet<string> keys = new(StringComparer.Ordinal);
            HashSet<string> ids = new(StringComparer.Ordinal);

            if (!Enums.IsDesciptionDefined<PipelineBase>(Base))
                problems.Add($"The base pipeline {Base} doesn't exist; its views run {DefaultBase}");
            foreach (PipelineFeatureAsset feature in Features)
            {
                string label = feature.Name.Length > 0 ? $"{feature.Type} \"{feature.Name}\"" : feature.Type;
                if (feature.Type.Length == 0)
                    problems.Add("A feature has no type");
                if (!ids.Add(feature.Id))
                    problems.Add($"{label}: its id {feature.Id} is used twice");
                if (!keys.Add(feature.Key))
                    problems.Add($"{label} is in the pipeline twice; give one a name");
                if (types is null || feature.Type.Length == 0)
                    continue;
                RenderFeatureTypeInfo? type = types.FirstOrDefault(t => t.Id == feature.Type);
                if (type is null)
                    problems.Add($"{label}: no such feature type is registered");
                else if (!type.Creatable)
                    problems.Add($"{label}: the type can only be added from code");
                else if (!type.AllowedGaps.Allows(feature.Gap))
                    problems.Add($"{label}: {GapLabel(feature.Gap)} isn't allowed for this type");
                if (type is null)
                    continue;
                foreach (string bound in feature.Bindings.Keys)
                    if (!type.Slots.Any(slot => slot.Name == bound))
                        problems.Add($"{label}: the type has no slot \"{bound}\"");
                foreach (RenderFeatureSlotInfo slot in type.Slots)
                    if (SlotProblem(feature, slot, types) is string problem)
                        problems.Add($"{label}: {problem}");
            }
            return problems;
        }

        public const string ViewColorEntry = "xg.View.Color";
        public const string ViewDepthEntry = "xg.View.Depth";
        public const string ExposureEntry = "xg.View.Exposure";
        public const string AmbientOcclusionEntry = "xg.View.AmbientOcclusion";
        // How far each pixel moved since the last frame: read only, from After Opaque on.
        public const string VelocityEntry = "xg.View.Velocity";
        public const string NewPrefix = "new:";

        // What an entry holds where a feature reads or writes it.
        public enum EntryFormat { HDR, LDR, Depth }

        // The entry a slot of the feature binds to: its binding, else the slot's default.
        public static string BindingOf(PipelineFeatureAsset feature, RenderFeatureSlotInfo slot) =>
            feature.Bindings.TryGetValue(slot.Name, out string? entry) && entry.Length > 0 ? entry : slot.Default;

        // The view colour is HDR before the output transform (up to Before Post) and sRGB after it.
        public static EntryFormat ColorFormatAt(RenderGap gap) => gap.RunOrder() <= RenderGap.BeforePost.RunOrder() ? EntryFormat.HDR : EntryFormat.LDR;

        public static bool Accepts(RenderFormatClass slot, EntryFormat entry) => slot switch
        {
            RenderFormatClass.Depth => entry == EntryFormat.Depth,
            RenderFormatClass.HDR => entry == EntryFormat.HDR,
            RenderFormatClass.LDR => entry == EntryFormat.LDR,
            RenderFormatClass.Color => entry != EntryFormat.Depth,
            _ => true,
        };

        // The entries a slot of the feature can bind at its position, in this order: the view's colour and depth (and
        // xg.View.Exposure and xg.View.Velocity for reads), then the entries enabled features before it publish (bound to "new:<entry>"),
        // each only when its format suits the slot. Write slots also get NewEntryFor.
        public List<string> EntriesFor(PipelineFeatureAsset feature, RenderFeatureSlotInfo slot, IReadOnlyList<RenderFeatureTypeInfo>? types)
        {
            List<string> entries = new();
            if (Accepts(slot.Format, ColorFormatAt(feature.Gap)))
                entries.Add(ViewColorEntry);
            if (Accepts(slot.Format, EntryFormat.Depth))
                entries.Add(ViewDepthEntry);
            if (slot.Access == RenderSlotAccess.Read && slot.Format != RenderFormatClass.Depth)
                entries.Add(ExposureEntry);
            if (slot.Access == RenderSlotAccess.Read && feature.Gap != RenderGap.BeforeLighting && Accepts(slot.Format, EntryFormat.HDR))
                entries.Add(VelocityEntry);
            foreach ((string entry, EntryFormat format) in PublishedBefore(feature, types))
                if (Accepts(slot.Format, format) && !entries.Contains(entry))
                    entries.Add(entry);
            if (slot.Access == RenderSlotAccess.Write)
                entries.Add(NewEntryFor(feature, slot));
            return entries;
        }

        // The "new:<entry>" a write slot offers: its default when that is one, else one named after the feature.
        public static string NewEntryFor(PipelineFeatureAsset feature, RenderFeatureSlotInfo slot)
        {
            if (slot.Default.StartsWith(NewPrefix, StringComparison.Ordinal))
                return slot.Default;
            string owner = feature.Name.Length > 0 ? feature.Name.Replace(" ", string.Empty) : feature.Type[(feature.Type.LastIndexOf('.') + 1)..];
            return NewPrefix + owner + "." + slot.Name;
        }

        // The entries enabled features before this one publish, with the format they hold.
        public List<(string Entry, EntryFormat Format)> PublishedBefore(PipelineFeatureAsset feature, IReadOnlyList<RenderFeatureTypeInfo>? types)
        {
            List<(string, EntryFormat)> published = new();
            if (types is null)
                return published;
            int place = Features.IndexOf(feature);
            for (int i = 0; i < Features.Count; i++)
            {
                PipelineFeatureAsset earlier = Features[i];
                bool runsFirst = earlier.Gap == feature.Gap && earlier.Type == EyeAdaptationType && feature.Type != EyeAdaptationType;
                if (i == place || (i > place && place >= 0 && !runsFirst))
                    continue;
                if (!earlier.Enabled || types.FirstOrDefault(t => t.Id == earlier.Type) is not RenderFeatureTypeInfo type)
                    continue;
                foreach (RenderFeatureSlotInfo slot in type.Slots)
                {
                    string entry = BindingOf(earlier, slot);
                    if (slot.Access == RenderSlotAccess.Write && entry.StartsWith(NewPrefix, StringComparison.Ordinal))
                        published.Add((entry[NewPrefix.Length..], slot.Format == RenderFormatClass.Depth ? EntryFormat.Depth : ColorFormatAt(earlier.Gap)));
                }
            }
            return published;
        }

        // Why a slot's binding can't work at the feature's position, or null when it can.
        public string? SlotProblem(PipelineFeatureAsset feature, RenderFeatureSlotInfo slot, IReadOnlyList<RenderFeatureTypeInfo>? types)
        {
            string entry = BindingOf(feature, slot);
            if (entry.Length == 0)
                return $"slot \"{slot.Name}\" has no entry";
            if (entry.StartsWith(NewPrefix, StringComparison.Ordinal))
            {
                string name = entry[NewPrefix.Length..];
                if (slot.Access != RenderSlotAccess.Write)
                    return $"slot \"{slot.Name}\" is {AccessLabel(slot.Access)}; only write slots make new entries ({entry})";
                if (name.Length == 0 || (name.StartsWith("xg.", StringComparison.Ordinal) && name is not (ExposureEntry or AmbientOcclusionEntry)))
                    return $"slot \"{slot.Name}\": {entry} isn't a name a feature can publish";
                return null;
            }
            if (entry == VelocityEntry && slot.Access != RenderSlotAccess.Read)
                return $"slot \"{slot.Name}\" is {AccessLabel(slot.Access)}; {entry} can only be read";
            if (entry == VelocityEntry && feature.Gap == RenderGap.BeforeLighting)
                return $"slot \"{slot.Name}\": {entry} isn't there yet at {GapLabel(feature.Gap)}";
            EntryFormat? format = entry switch
            {
                ViewColorEntry => ColorFormatAt(feature.Gap),
                ViewDepthEntry => EntryFormat.Depth,
                ExposureEntry => ColorFormatAt(feature.Gap),
                VelocityEntry => EntryFormat.HDR,
                _ => null,
            };
            if (format is null)
            {
                if (entry.StartsWith("xg.", StringComparison.Ordinal) && entry != AmbientOcclusionEntry)
                    return $"slot \"{slot.Name}\": {entry} isn't an entry features can use";
                foreach ((string published, EntryFormat publishedFormat) in PublishedBefore(feature, types))
                    if (published == entry)
                        format = publishedFormat;
                if (format is null)
                    return slot.Optional && slot.Access == RenderSlotAccess.Read ? null
                        : $"slot \"{slot.Name}\" binds {entry}, which no enabled feature before it publishes";
            }
            if (!Accepts(slot.Format, format!.Value))
                return slot.Format switch
                {
                    RenderFormatClass.HDR => $"slot \"{slot.Name}\" takes HDR colour, which {GapLabel(feature.Gap)} doesn't have (it's after the output transform)",
                    RenderFormatClass.LDR => $"slot \"{slot.Name}\" takes sRGB colour, which {GapLabel(feature.Gap)} doesn't have (it's before the output transform)",
                    RenderFormatClass.Depth => $"slot \"{slot.Name}\" takes depth, {entry} is colour",
                    _ => $"slot \"{slot.Name}\" takes colour, {entry} is depth",
                };
            return null;
        }

        private static string AccessLabel(RenderSlotAccess access) => access switch
        {
            RenderSlotAccess.Read => "read-only",
            RenderSlotAccess.Write => "write-only",
            _ => "read-write",
        };

        public static string GapLabel(RenderGap gap) => gap switch
        {
            RenderGap.AfterOpaque => "After Opaque",
            RenderGap.BeforePost => "Before Post",
            RenderGap.AfterPost => "After Post",
            RenderGap.BeforeLighting => "Before Lighting",
            _ => "Overlay",
        };

        public bool SameAs(PipelineAsset other) => ContentJSON() == other.ContentJSON();

        // The pipeline's JSON without the meta block.
        public string ContentJSON() => Document(false).ToJsonString(JSONFile.Options) + "\r\n";

        public string ToJSON() => Document(true).ToJsonString(JSONFile.Options) + "\r\n";

        public bool Write(string path) => JSONFile.WriteText(path, ToJSON());

        public static PipelineAsset Read(string path) => Parse(File.ReadAllText(path));

        public static PipelineAsset Parse(string json)
        {
            JsonNode? root = JsonNode.Parse(json.TrimStart('﻿'), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (root is not JsonObject document)
                throw new InvalidDataException("A pipeline is a JSON object");
            PipelineAsset asset = new()
            {
                Version = document["version"] is JsonValue version && version.TryGetValue(out int number) ? number : CurrentVersion,
                Meta = document[AssetMetaStore.EmbeddedKey]?.DeepClone() as JsonObject,
                Base = Text(document["base"]) is { Length: > 0 } baseName ? CurrentBase(baseName) : DefaultBase,
            };
            if (asset.Version > CurrentVersion)
                throw new InvalidDataException($"Pipeline version {asset.Version} is newer than {CurrentVersion}");
            if (document["features"] is JsonArray features)
                foreach (JsonNode? item in features)
                    if (item is JsonObject feature)
                        asset.Features.Add(ParseFeature(feature));
            if (document["code"] is JsonObject code)
            {
                foreach ((string key, JsonNode? value) in code)
                {
                    if (key.Length == 0)
                        continue;
                    Dictionary<string, float[]> settings = new(StringComparer.Ordinal);
                    ReadSettings(value, settings);
                    if (value is JsonObject entry && entry["enabled"] is JsonValue enabled && enabled.TryGetValue(out bool on))
                    {
                        settings.Remove("enabled");
                        asset.CodeEnabled[key] = on;
                    }
                    if (settings.Count > 0)
                        asset.Code[key] = settings;
                    if (value is JsonObject own && own["tiers"] is JsonObject tiers)
                        foreach ((string tierKey, JsonNode? block) in tiers)
                        {
                            Dictionary<string, float[]> values = new(StringComparer.Ordinal);
                            ReadSettings(block, values);
                            if (ParseTier(tierKey) is RenderQualityTier tier)
                                foreach ((string name, float[] stored) in values)
                                    asset.SetCodeSetting(key, name, stored, tier);
                        }
                }
            }
            foreach ((string key, JsonNode? value) in document)
                if (key is not ("version" or "base" or "features" or "code") && key != AssetMetaStore.EmbeddedKey)
                    asset.Extra[key] = value?.DeepClone();
            return asset;
        }

        private static PipelineFeatureAsset ParseFeature(JsonObject json)
        {
            PipelineFeatureAsset feature = new()
            {
                Id = Text(json["id"]) is { Length: > 0 } id ? id : NewId(),
                Type = Text(json["type"]),
                Name = Text(json["name"]),
                Enabled = json["enabled"] is not JsonValue enabled || !enabled.TryGetValue(out bool on) || on,
                Gap = ParseGap(Text(json["gap"])),
                Views = ParseViews(json["views"]),
                MinTier = ParseTier(Text(json["minTier"])) ?? RenderQualityTier.Low,
            };
            ReadSettings(json["settings"], feature.Settings, feature.Assets);
            if (json["bindings"] is JsonObject bindings)
                foreach ((string slot, JsonNode? entry) in bindings)
                    if (Text(entry) is { Length: > 0 } name)
                        feature.Bindings[slot] = name;
            if (json["tiers"] is JsonObject tiers)
            {
                foreach ((string key, JsonNode? value) in tiers)
                {
                    if (ParseTier(key) is not RenderQualityTier tier || value is not JsonObject block)
                        continue;
                    PipelineTierAsset values = new();
                    if (block["enabled"] is JsonValue tierEnabled && tierEnabled.TryGetValue(out bool tierOn))
                        values.Enabled = tierOn;
                    ReadSettings(block["settings"], values.Settings);
                    if (!values.IsEmpty)
                        feature.Tiers[tier] = values;
                }
            }
            return feature;
        }

        private static void ReadSettings(JsonNode? node, Dictionary<string, float[]> into, Dictionary<string, string>? assets = null)
        {
            if (node is not JsonObject settings)
                return;
            foreach ((string name, JsonNode? value) in settings)
            {
                if (value is JsonValue text && text.TryGetValue(out string? guid))
                {
                    if (assets is not null && IsGuid(guid))
                        assets[name] = guid.ToLowerInvariant();
                }
                else if (value is JsonArray array)
                    into[name] = array.Where(v => v is not null).Select(v => JSONNumber.ReadSingle(v!)).ToArray();
                else if (value is JsonValue single && single.TryGetValue(out bool flag))
                    into[name] = new[] { flag ? 1.0f : 0.0f };
                else if (value is not null and not JsonObject)
                    into[name] = new[] { JSONNumber.ReadSingle(value) };
            }
        }

        public static RenderGap ParseGap(string text) => text.ToLowerInvariant() switch
        {
            "beforepost" => RenderGap.BeforePost,
            "afterpost" => RenderGap.AfterPost,
            "overlay" => RenderGap.Overlay,
            "beforelighting" => RenderGap.BeforeLighting,
            _ => RenderGap.AfterOpaque,
        };

        public static RenderQualityTier? ParseTier(string text) => text.ToLowerInvariant() switch
        {
            "low" => RenderQualityTier.Low,
            "medium" => RenderQualityTier.Medium,
            "high" => RenderQualityTier.High,
            _ => null,
        };

        private static RenderViewKinds ParseViews(JsonNode? node)
        {
            RenderViewKinds views = 0;
            if (node is JsonArray array)
                foreach (JsonNode? item in array)
                    views |= Text(item).ToLowerInvariant() switch
                    {
                        "scene" => RenderViewKinds.Scene,
                        "game" => RenderViewKinds.Game,
                        "preview" => RenderViewKinds.Preview,
                        "thumbnail" => RenderViewKinds.Thumbnail,
                        _ => 0,
                    };
            return views;
        }

        private static string GapKey(RenderGap gap) => gap switch
        {
            RenderGap.BeforePost => "beforePost",
            RenderGap.AfterPost => "afterPost",
            RenderGap.Overlay => "overlay",
            RenderGap.BeforeLighting => "beforeLighting",
            _ => "afterOpaque",
        };

        private static string TierKey(RenderQualityTier tier) => tier switch
        {
            RenderQualityTier.Low => "low",
            RenderQualityTier.Medium => "medium",
            _ => "high",
        };

        private static JsonObject WriteSettings(Dictionary<string, float[]> settings, Dictionary<string, string>? assets = null)
        {
            JsonObject json = new();
            foreach ((string name, float[] values) in settings)
                json[name] = new JsonArray(values.Select(v => JSONNumber.Write(MathF.Round(v, 6))).ToArray());
            if (assets is not null)
                foreach ((string name, string guid) in assets)
                    json[name] = guid;
            return json;
        }

        // 32 hex digits.
        public static bool IsGuid(string? text) => text is { Length: 32 } && text.All(Uri.IsHexDigit);

        // Pipelines created before the base names were fixed say "Forward" or "Deferred".
        private static string CurrentBase(string name) => name switch
        {
            nameof(PipelineBase.Forward) => DefaultBase,
            nameof(PipelineBase.Deferred) => DeferredBase,
            _ => name,
        };

        private JsonObject Document(bool withMeta)
        {
            JsonObject document = new();
            if (withMeta)
                document[AssetMetaStore.EmbeddedKey] = Meta?.DeepClone() ?? new JsonObject();
            document["version"] = Version;
            document["base"] = Base;
            JsonArray features = new();
            foreach (PipelineFeatureAsset feature in Features)
            {
                JsonObject json = new()
                {
                    ["id"] = feature.Id,
                    ["type"] = feature.Type,
                };
                if (feature.Name.Length > 0)
                    json["name"] = feature.Name;
                json["enabled"] = feature.Enabled;
                json["gap"] = GapKey(feature.Gap);
                if (feature.Views != 0)
                {
                    JsonArray views = new();
                    foreach (RenderViewKinds kind in new[] { RenderViewKinds.Scene, RenderViewKinds.Game, RenderViewKinds.Preview, RenderViewKinds.Thumbnail })
                        if ((feature.Views & kind) != 0)
                            views.Add(kind.ToString().ToLowerInvariant());
                    json["views"] = views;
                }
                if (feature.MinTier != RenderQualityTier.Low)
                    json["minTier"] = TierKey(feature.MinTier);
                if (feature.Settings.Count > 0 || feature.Assets.Count > 0)
                    json["settings"] = WriteSettings(feature.Settings, feature.Assets);
                if (feature.Bindings.Count > 0)
                {
                    JsonObject bindings = new();
                    foreach ((string slot, string entry) in feature.Bindings)
                        bindings[slot] = entry;
                    json["bindings"] = bindings;
                }
                JsonObject tiers = new();
                foreach (RenderQualityTier tier in new[] { RenderQualityTier.Low, RenderQualityTier.Medium, RenderQualityTier.High })
                {
                    if (!feature.Tiers.TryGetValue(tier, out PipelineTierAsset? values) || values.IsEmpty)
                        continue;
                    JsonObject block = new();
                    if (values.Enabled is bool enabled)
                        block["enabled"] = enabled;
                    if (values.Settings.Count > 0)
                        block["settings"] = WriteSettings(values.Settings);
                    tiers[TierKey(tier)] = block;
                }
                if (tiers.Count > 0)
                    json["tiers"] = tiers;
                features.Add(json);
            }
            document["features"] = features;
            if (Code.Count > 0 || CodeEnabled.Count > 0 || CodeTiers.Count > 0)
            {
                JsonObject code = new();
                foreach (string key in CodeKeys)
                {
                    JsonObject entry = new();
                    if (CodeEnabled.TryGetValue(key, out bool enabled))
                        entry["enabled"] = enabled;
                    if (Code.TryGetValue(key, out Dictionary<string, float[]>? settings))
                        foreach ((string name, JsonNode? value) in WriteSettings(settings.OrderBy(s => s.Key, StringComparer.Ordinal).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal)).ToList())
                            entry[name] = value?.DeepClone();
                    if (CodeTiers.TryGetValue(key, out SortedDictionary<RenderQualityTier, Dictionary<string, float[]>>? stored))
                    {
                        JsonObject blocks = new();
                        foreach ((RenderQualityTier tier, Dictionary<string, float[]> values) in stored)
                            blocks[TierKey(tier)] = WriteSettings(values.OrderBy(s => s.Key, StringComparer.Ordinal).ToDictionary(s => s.Key, s => s.Value, StringComparer.Ordinal));
                        entry["tiers"] = blocks;
                    }
                    code[key] = entry;
                }
                document["code"] = code;
            }
            foreach ((string key, JsonNode? value) in Extra)
                document[key] = value?.DeepClone();
            return document;
        }

        private static string Text(JsonNode? node) =>
            node is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
    }

    // The generated data of a pipeline (Library/Data/Pipelines/<guid>.xdl), read by the engine (xgCore/RenderPipelines.*),
    // which adds the features to the renderer. One item with these chunks, little-endian, strings as offsets into PLST
    // (NoString for an empty one):
    //   PLHD  version, feature count, setting count, binding count, code count, base (6 x u32; the base is a PLST
    //         offset, NoString for the default xg.Forward)
    //   PLFT  48 bytes per feature: id, type, name, flags (bit 0 enabled), gap, views, minimum tier, tier states (3 bytes,
    //         low..high: 0 the feature's, 1 on, 2 off; 1 pad), first setting, setting count, first binding, binding count
    //   PLSV  28 bytes per setting value: name, tier (0 the feature's value, 1..3 a low..high override), component count,
    //         4 floats (an asset setting: its GUID, Hi then Lo as two little-endian 64-bit values)
    //   PLBD  8 bytes per binding: slot name, entry name
    //   PLCD  12 bytes per code instance entry: instance key, first setting, setting count
    //   PLCE  4 bytes per code instance entry, in PLCD order: its stored Enabled state (0 none, 1 on, 2 off); optional
    //   PLST  UTF-8 strings, each null-terminated
    public static class PipelineAssets
    {
        public const string ItemKind = "pipeline";
        public const string RawExtension = ".xrl";
        public const string ProcessedExtension = ".xdl";
        public const int LayoutVersion = 1;
        public const int FeatureRecordSize = 48;
        public const int SettingRecordSize = 28;
        public const int BindingRecordSize = 8;
        public const int CodeRecordSize = 12;
        public const uint NoString = uint.MaxValue;

        public static readonly uint RawKind = ChunkTag.Make("XRL ");
        public static readonly uint ProcessedKind = ChunkTag.Make("XDL ");
        public static readonly uint SourceChunk = ChunkTag.Make("SRCT");
        public static readonly uint HeaderChunk = ChunkTag.Make("PLHD");
        public static readonly uint FeaturesChunk = ChunkTag.Make("PLFT");
        public static readonly uint SettingsChunk = ChunkTag.Make("PLSV");
        public static readonly uint BindingsChunk = ChunkTag.Make("PLBD");
        public static readonly uint CodeChunk = ChunkTag.Make("PLCD");
        public static readonly uint CodeEnabledChunk = ChunkTag.Make("PLCE");
        public static readonly uint StringsChunk = ChunkTag.Make("PLST");

        public static void Register(AssetPipeline pipeline)
        {
            pipeline.Register(new Importer());
            pipeline.Register(new Processor());
        }

        // The whole generated file for a pipeline: what the build writes, and what the editor hands the engine for an
        // unsaved draft.
        public static byte[] DataBytes(PipelineAsset asset, string guid) => new ChunkFile
        {
            Kind = ProcessedKind,
            FileGuid = guid,
            Items = { new ChunkItem(guid, Chunks(asset)) },
        }.ToBytes();

        public static List<ChunkData> Chunks(PipelineAsset asset)
        {
            Dictionary<string, uint> offsets = new(StringComparer.Ordinal);
            using MemoryStream strings = new();
            uint StringOffset(string text)
            {
                if (text.Length == 0)
                    return NoString;
                if (offsets.TryGetValue(text, out uint offset))
                    return offset;
                offset = (uint)strings.Length;
                strings.Write(Encoding.UTF8.GetBytes(text));
                strings.WriteByte(0);
                offsets[text] = offset;
                return offset;
            }
            using MemoryStream settings = new();
            int settingCount = 0;
            void AddSetting(string name, int tier, float[] values)
            {
                Span<byte> record = stackalloc byte[SettingRecordSize];
                record.Clear();
                BitConverter.TryWriteBytes(record, StringOffset(name));
                BitConverter.TryWriteBytes(record[4..], tier);
                BitConverter.TryWriteBytes(record[8..], Math.Min(values.Length, 4));
                for (int c = 0; c < 4; c++)
                    BitConverter.TryWriteBytes(record[(12 + c * 4)..], c < values.Length ? values[c] : 0.0f);
                settings.Write(record);
                settingCount++;
            }
            void AddAssetSetting(string name, string guid)
            {
                if (!PipelineAsset.IsGuid(guid))
                    return;
                Span<byte> record = stackalloc byte[SettingRecordSize];
                record.Clear();
                BitConverter.TryWriteBytes(record, StringOffset(name));
                BitConverter.TryWriteBytes(record[8..], 4);
                BitConverter.TryWriteBytes(record[12..], Convert.ToUInt64(guid[..16], 16));
                BitConverter.TryWriteBytes(record[20..], Convert.ToUInt64(guid[16..], 16));
                settings.Write(record);
                settingCount++;
            }
            using MemoryStream bindings = new();
            int bindingCount = 0;
            Span<byte> binding = stackalloc byte[BindingRecordSize];
            byte[] features = new byte[asset.Features.Count * FeatureRecordSize];
            for (int i = 0; i < asset.Features.Count; i++)
            {
                PipelineFeatureAsset feature = asset.Features[i];
                Span<byte> record = features.AsSpan(i * FeatureRecordSize, FeatureRecordSize);
                BitConverter.TryWriteBytes(record, StringOffset(feature.Id));
                BitConverter.TryWriteBytes(record[4..], StringOffset(feature.Type));
                BitConverter.TryWriteBytes(record[8..], StringOffset(feature.Name));
                BitConverter.TryWriteBytes(record[12..], feature.Enabled ? 1u : 0u);
                BitConverter.TryWriteBytes(record[16..], (uint)feature.Gap);
                BitConverter.TryWriteBytes(record[20..], (uint)feature.Views);
                BitConverter.TryWriteBytes(record[24..], (uint)feature.MinTier);
                for (int t = 0; t < 3; t++)
                    record[28 + t] = feature.Tiers.TryGetValue((RenderQualityTier)t, out PipelineTierAsset? tier) && tier.Enabled is bool on ? (byte)(on ? 1 : 2) : (byte)0;
                int firstSetting = settingCount;
                foreach ((string name, float[] values) in feature.Settings)
                    AddSetting(name, 0, values);
                foreach ((string name, string guid) in feature.Assets)
                    AddAssetSetting(name, guid);
                for (int t = 0; t < 3; t++)
                    if (feature.Tiers.TryGetValue((RenderQualityTier)t, out PipelineTierAsset? tier))
                        foreach ((string name, float[] values) in tier.Settings)
                            AddSetting(name, t + 1, values);
                BitConverter.TryWriteBytes(record[32..], firstSetting);
                BitConverter.TryWriteBytes(record[36..], settingCount - firstSetting);
                BitConverter.TryWriteBytes(record[40..], bindingCount);
                BitConverter.TryWriteBytes(record[44..], feature.Bindings.Count);
                foreach ((string slot, string entry) in feature.Bindings)
                {
                    BitConverter.TryWriteBytes(binding, StringOffset(slot));
                    BitConverter.TryWriteBytes(binding[4..], StringOffset(entry));
                    bindings.Write(binding);
                    bindingCount++;
                }
            }
            List<string> codeKeys = asset.CodeKeys.ToList();
            byte[] code = new byte[codeKeys.Count * CodeRecordSize];
            byte[] codeEnabled = new byte[codeKeys.Count * 4];
            int codeIndex = 0;
            foreach (string key in codeKeys)
            {
                Dictionary<string, float[]>? values = asset.Code.GetValueOrDefault(key);
                BitConverter.TryWriteBytes(codeEnabled.AsSpan(codeIndex * 4), asset.CodeEnabledState(key) switch { true => 1, false => 2, null => 0 });
                Span<byte> record = code.AsSpan(codeIndex++ * CodeRecordSize, CodeRecordSize);
                BitConverter.TryWriteBytes(record, StringOffset(key));
                int firstSetting = settingCount;
                BitConverter.TryWriteBytes(record[4..], firstSetting);
                if (values is not null)
                    foreach ((string name, float[] value) in values.OrderBy(v => v.Key, StringComparer.Ordinal))
                        AddSetting(name, 0, value);
                if (asset.CodeTiers.TryGetValue(key, out SortedDictionary<RenderQualityTier, Dictionary<string, float[]>>? tiers))
                    foreach ((RenderQualityTier tier, Dictionary<string, float[]> settingsAt) in tiers)
                        foreach ((string name, float[] value) in settingsAt.OrderBy(v => v.Key, StringComparer.Ordinal))
                            AddSetting(name, (int)tier + 1, value);
                BitConverter.TryWriteBytes(record[8..], settingCount - firstSetting);
            }
            uint baseName = asset.Base == PipelineAsset.DefaultBase ? NoString : StringOffset(asset.Base);
            byte[] header = new byte[24];
            BitConverter.TryWriteBytes(header.AsSpan(0), LayoutVersion);
            BitConverter.TryWriteBytes(header.AsSpan(4), asset.Features.Count);
            BitConverter.TryWriteBytes(header.AsSpan(8), settingCount);
            BitConverter.TryWriteBytes(header.AsSpan(12), bindingCount);
            BitConverter.TryWriteBytes(header.AsSpan(16), codeKeys.Count);
            BitConverter.TryWriteBytes(header.AsSpan(20), baseName);
            return new List<ChunkData>
            {
                new(HeaderChunk, header), new(FeaturesChunk, features), new(SettingsChunk, settings.ToArray()), new(BindingsChunk, bindings.ToArray()),
                new(CodeChunk, code), new(CodeEnabledChunk, codeEnabled), new(StringsChunk, strings.ToArray()),
            };
        }

        private sealed class Importer : IAssetImporter
        {
            public string Id => "pipeline.xrp";
            public int Version => 2;
            public string DataFolder => "Pipelines";
            public string DataExtension => ProcessedExtension;

            public bool Accepts(string extension) => extension.Equals(PipelineAsset.Extension, StringComparison.OrdinalIgnoreCase);

            public string? HashSource(string sourcePath)
            {
                try
                {
                    PipelineAsset asset = PipelineAsset.Read(sourcePath);
                    return Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(asset.ContentJSON())));
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
                {
                    return null;
                }
            }

            public IReadOnlyList<AssetDataFile> Import(string sourcePath, JsonObject settings)
            {
                byte[] text = File.ReadAllBytes(sourcePath);
                try
                {
                    PipelineAsset.Parse(Encoding.UTF8.GetString(text));
                }
                catch (JsonException e)
                {
                    throw new InvalidDataException($"Invalid pipeline JSON: {e.Message}");
                }
                AssetDataItem item = new(ItemKind, string.Empty, new List<ChunkData> { new(SourceChunk, text) });
                return new[] { new AssetDataFile(RawExtension, RawKind, new List<AssetDataItem> { item }, Store: false) };
            }
        }

        private sealed class Processor : IAssetProcessor
        {
            public string Id => "pipeline.pack";
            public int Version => 4;

            public bool Accepts(string rawExtension) => rawExtension.Equals(RawExtension, StringComparison.OrdinalIgnoreCase);

            public AssetDataFile Process(AssetDataFile raw, JsonObject settings)
            {
                List<AssetDataItem> items = new();
                List<string> tags = new();
                foreach (AssetDataItem item in raw.Items)
                {
                    PipelineAsset asset = PipelineAsset.Parse(Encoding.UTF8.GetString(item.Chunks.First(c => c.Type == SourceChunk).Data));
                    items.Add(new AssetDataItem(item.Kind, item.Path, Chunks(asset)));
                    foreach (string type in asset.Features.Select(f => f.Type).Concat(asset.CodeKeys.Select(k => k.Split('/')[0])).Distinct())
                        tags.Add("@feature:" + type.ToLowerInvariant());
                }
                return new AssetDataFile(ProcessedExtension, ProcessedKind, items, Tags: tags);
            }
        }
    }
}
