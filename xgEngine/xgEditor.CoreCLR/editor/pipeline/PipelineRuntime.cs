// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Applies the project's render pipelines (.xrp) to the renderer's feature registry: the pipelines that Project
    // Settings > Rendering assigns (a default plus optional Scene and Game ones), at the active quality tier. Each pipeline
    // feature becomes an instance owned by the editor. Instances other modules add from code keep their gap and views,
    // but the settings the active pipelines store for their key (PipelineAsset.Code; the Game pipeline wins over the
    // Scene one, which wins over the default) are written over the code's values whenever such an instance appears; the
    // code's values come back when a stored value is removed. A pipeline
    // with a draft (the Pipeline Editor's Auto Apply) runs the draft instead of the saved file. Rebuilds when the structure
    // changes (types, gaps, order, views, names, bindings, which settings are set, or a type unloading), otherwise only
    // rewrites changed setting values.
    public static class PipelineRuntime
    {
        public const string SettingsId = "Rendering";
        public const string DefaultKey = "defaultPipeline";
        public const string SceneKey = "scenePipeline";
        public const string GameKey = "gamePipeline";
        public const string TierKey = "tier";

        private sealed record AppliedFeature(string Pipeline, string Feature, ulong Handle, ulong Type);
        private sealed record Wanted(string Pipeline, PipelineFeatureAsset Feature, ulong Type, RenderViewKinds Views, int Order);

        private static readonly Dictionary<string, PipelineAsset> _drafts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (DateTime Stamp, PipelineAsset? Asset)> _files = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _reported = new(StringComparer.Ordinal);
        private static readonly List<AppliedFeature> _applied = new();
        // Per instance added from code that has stored settings: its own settings block before them, and what was written.
        private static readonly Dictionary<ulong, (byte[] Original, string Written)> _code = new();
        private static string _structure = string.Empty;
        private static string _values = string.Empty;
        private static string _settingsPath = string.Empty;
        private static DateTime _settingsStamp;
        private static long _lastSettingsCheck;
        private static string _default = string.Empty;
        private static string _scene = string.Empty;
        private static string _game = string.Empty;
        private static RenderQualityTier _tier = RenderQualityTier.High;

        // The tier the Pipeline Editor previews (not saved); null runs the project's tier.
        public static RenderQualityTier? EditorTier { get; set; }
        public static RenderQualityTier ProjectTier => _tier;
        public static RenderQualityTier Tier => EditorTier ?? _tier;
        public static string DefaultPipeline => _default;
        // Bumped whenever the applied instances are rebuilt.
        public static int Version { get; private set; }

        public static RenderQualityTier ParseTier(string text) => PipelineAsset.ParseTier(text) ?? RenderQualityTier.High;

        // Runs a draft of a pipeline (by GUID) in place of its file; null goes back to the file.
        public static void SetDraft(string guid, PipelineAsset? draft)
        {
            if (draft is null)
                _drafts.Remove(guid);
            else
                _drafts[guid] = draft;
        }

        // Drops a draft only when it is still this one (another view may run its own draft of the pipeline).
        public static void ClearDraft(string guid, PipelineAsset draft)
        {
            if (_drafts.TryGetValue(guid, out PipelineAsset? current) && ReferenceEquals(current, draft))
                _drafts.Remove(guid);
        }

        public static bool HasDraft(string guid) => _drafts.ContainsKey(guid);

        // The view kinds a pipeline is assigned to (0 = not active).
        public static RenderViewKinds KindsOf(string? guid)
        {
            if (string.IsNullOrEmpty(guid))
                return 0;
            RenderViewKinds kinds = 0;
            foreach ((RenderViewKinds kind, string assigned) in Assignments())
                if (string.Equals(assigned, guid, StringComparison.OrdinalIgnoreCase))
                    kinds |= kind;
            return kinds;
        }

        public static bool IsActive(string? guid) => KindsOf(guid) != 0;

        // The instance a pipeline feature runs as (0 = not running).
        public static ulong HandleOf(string? guid, string? feature) =>
            _applied.FirstOrDefault(a => string.Equals(a.Pipeline, guid, StringComparison.OrdinalIgnoreCase) && a.Feature == feature)?.Handle ?? 0;

        // Whether an instance was added by a pipeline (otherwise it was added from code).
        public static bool IsApplied(ulong handle) => handle != 0 && _applied.Any(a => a.Handle == handle);

        // Makes the next Update read Rendering.json again (after Project Settings writes it).
        public static void ReloadSettings() => _settingsStamp = default;

        public static string SettingsPath(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", SettingsId + ".json");

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets || SceneViews.HasRenderer() == 0)
            {
                if (_applied.Count > 0)
                    Clear();
                return;
            }
            CheckSettings(assets.Index.ProjectRoot);
            RenderQualityTier tier = Tier;
            if (RenderFeatures.QualityTier != tier)
                RenderFeatures.QualityTier = tier;

            List<Wanted> wanted = Collect(assets, tier);
            StringBuilder structure = new();
            StringBuilder values = new();
            foreach (Wanted item in wanted)
            {
                PipelineFeatureAsset feature = item.Feature;
                structure.Append(item.Pipeline).Append('|').Append(feature.Id).Append('|').Append(item.Type).Append('|').Append((int)feature.Gap)
                    .Append('|').Append((uint)item.Views).Append('|').Append(item.Order).Append('|').Append(feature.Name).Append('|');
                foreach ((string slot, string entry) in feature.Bindings)
                    structure.Append(slot).Append('=').Append(entry).Append(',');
                structure.Append('|');
                foreach (string name in SettingNames(feature, tier))
                {
                    structure.Append(name).Append(',');
                    values.Append(name).Append('=');
                    foreach (float value in feature.SettingAt(name, tier)!)
                        values.Append(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
                }
                structure.Append('\n');
                values.Append('\n');
            }
            bool lost = _applied.Any(a => a.Handle != 0 && RenderFeatures.GetState(a.Handle) == RenderFeatureState.Unknown);
            string structureText = structure.ToString();
            if (structureText != _structure || lost)
            {
                Rebuild(wanted, tier);
                _structure = structureText;
                _values = string.Empty;
            }
            string valuesText = values.ToString();
            if (valuesText != _values)
            {
                foreach (Wanted item in wanted)
                    WriteSettings(HandleOf(item.Pipeline, item.Feature.Id), item.Feature, tier);
                _values = valuesText;
            }
            ApplyCode(assets);
        }

        // The settings the active pipelines store for an instance key added from code (null: none).
        public static Dictionary<string, float[]>? StoredCodeSettings(string key)
        {
            if (ProjectService.Assets is not { } assets)
                return null;
            CollectCode(assets).TryGetValue(key, out Dictionary<string, float[]>? settings);
            return settings;
        }

        // Removes every instance the pipelines added.
        public static void Clear()
        {
            foreach (AppliedFeature applied in _applied)
                if (applied.Handle != 0)
                    RenderFeatures.Remove(applied.Handle);
            _applied.Clear();
            _code.Clear();
            _structure = string.Empty;
            _values = string.Empty;
            _files.Clear();
            Version++;
        }

        private static Dictionary<string, Dictionary<string, float[]>> CollectCode(AssetDatabase assets)
        {
            Dictionary<string, Dictionary<string, float[]>> stored = new(StringComparer.Ordinal);
            foreach (string guid in new[] { _default, _scene, _game }.Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (Load(assets, guid) is not PipelineAsset pipeline)
                    continue;
                foreach ((string key, Dictionary<string, float[]> settings) in pipeline.Code)
                {
                    if (!stored.TryGetValue(key, out Dictionary<string, float[]>? merged))
                        stored[key] = merged = new Dictionary<string, float[]>(StringComparer.Ordinal);
                    foreach ((string name, float[] values) in settings)
                        merged[name] = values;
                }
            }
            return stored;
        }

        private static void ApplyCode(AssetDatabase assets)
        {
            Dictionary<string, Dictionary<string, float[]>> stored = CollectCode(assets);
            if (stored.Count == 0 && _code.Count == 0)
                return;
            HashSet<ulong> seen = new();
            foreach (RenderFeatureInstanceInfo instance in RenderFeatures.GetInstances())
            {
                if (IsApplied(instance.Handle))
                    continue;
                seen.Add(instance.Handle);
                stored.TryGetValue(instance.Key, out Dictionary<string, float[]>? settings);
                string signature = settings is null ? string.Empty : Signature(settings);
                bool known = _code.TryGetValue(instance.Handle, out (byte[] Original, string Written) state);
                if (known ? state.Written == signature : signature.Length == 0)
                    continue;
                if (!known)
                    state = (RenderFeatures.GetSettingsData(instance.Handle), string.Empty);
                else if (state.Original.Length > 0)
                    RenderFeatures.SetSettingsData(instance.Handle, 0, state.Original);
                int written = 0;
                if (settings is not null)
                {
                    List<RenderFeatureSettingInfo> declared = RenderFeatures.GetSettingsOf(instance.Handle);
                    foreach ((string name, float[] values) in settings)
                        if (values.Length > 0 && declared.Any(s => s.Name == name) && RenderFeatures.SetSetting(instance.Handle, name, values))
                            written++;
                }
                Debug.Log(settings is null ? $"[Pipelines] {instance.Key} (added from code) is back to its code's settings"
                    : $"[Pipelines] Applied {written} stored setting(s) to {instance.Key} (added from code)");
                if (signature.Length == 0)
                    _code.Remove(instance.Handle);
                else
                    _code[instance.Handle] = (state.Original, signature);
            }
            foreach (ulong gone in _code.Keys.Where(h => !seen.Contains(h)).ToList())
                _code.Remove(gone);
        }

        private static string Signature(Dictionary<string, float[]> settings)
        {
            StringBuilder text = new();
            foreach ((string name, float[] values) in settings.OrderBy(s => s.Key, StringComparer.Ordinal))
            {
                text.Append(name).Append('=');
                foreach (float value in values)
                    text.Append(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
                text.Append(';');
            }
            return text.ToString();
        }

        private static IEnumerable<string> SettingNames(PipelineFeatureAsset feature, RenderQualityTier tier)
        {
            IEnumerable<string> names = feature.Settings.Keys;
            if (feature.Tiers.TryGetValue(tier, out PipelineTierAsset? overrides))
                names = names.Union(overrides.Settings.Keys);
            return names.OrderBy(n => n, StringComparer.Ordinal);
        }

        private static IEnumerable<(RenderViewKinds Kind, string Guid)> Assignments()
        {
            yield return (RenderViewKinds.Scene, _scene.Length > 0 ? _scene : _default);
            yield return (RenderViewKinds.Game, _game.Length > 0 ? _game : _default);
            yield return (RenderViewKinds.Preview | RenderViewKinds.Thumbnail, _default);
        }

        private static void CheckSettings(string projectRoot)
        {
            string path = SettingsPath(projectRoot);
            long now = Environment.TickCount64;
            if (path == _settingsPath && _settingsStamp != default && now - _lastSettingsCheck < 1000)
                return;
            _lastSettingsCheck = now;
            DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (path == _settingsPath && stamp == _settingsStamp)
                return;
            _settingsPath = path;
            _settingsStamp = stamp == default ? DateTime.MinValue : stamp;
            SettingsFile file = new(path);
            _default = file.GetString(DefaultKey);
            _scene = file.GetString(SceneKey);
            _game = file.GetString(GameKey);
            _tier = ParseTier(file.GetString(TierKey, "high"));
        }

        private static PipelineAsset? Load(AssetDatabase assets, string guid)
        {
            if (_drafts.TryGetValue(guid, out PipelineAsset? draft))
                return draft;
            if (assets.PathOf(guid) is not string path)
            {
                Report($"missing:{guid}", $"[Pipelines] The assigned pipeline {guid} doesn't exist");
                return null;
            }
            string full = assets.FullPath(path);
            DateTime stamp = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : default;
            if (_files.TryGetValue(path, out var cached) && cached.Stamp == stamp)
                return cached.Asset;
            PipelineAsset? asset = null;
            try
            {
                asset = PipelineAsset.Read(full);
            }
            catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Report($"read:{path}:{stamp.Ticks}", $"[Pipelines] {path} can't be read: {e.Message}");
            }
            _files[path] = (stamp, asset);
            return asset;
        }

        private static List<Wanted> Collect(AssetDatabase assets, RenderQualityTier tier)
        {
            List<Wanted> wanted = new();
            foreach (IGrouping<string, (RenderViewKinds Kind, string Guid)> group in Assignments().Where(a => a.Guid.Length > 0)
                .GroupBy(a => a.Guid, StringComparer.OrdinalIgnoreCase))
            {
                RenderViewKinds kinds = group.Aggregate((RenderViewKinds)0, (all, a) => all | a.Kind);
                if (Load(assets, group.Key) is not PipelineAsset pipeline)
                    continue;
                Dictionary<RenderGap, int> orders = new();
                foreach (PipelineFeatureAsset feature in pipeline.Features)
                {
                    int order = orders.TryGetValue(feature.Gap, out int next) ? next : 0;
                    orders[feature.Gap] = order + 1;
                    if (!feature.RunsAt(tier) || feature.Type.Length == 0)
                        continue;
                    RenderViewKinds views = (feature.Views == 0 ? RenderViewKinds.All : feature.Views) & kinds;
                    ulong type = RenderFeatures.FindType(feature.Type);
                    if (views == 0 || type == 0)
                        continue;
                    wanted.Add(new Wanted(group.Key, feature, type, views, order));
                }
            }
            return wanted;
        }

        private static void Rebuild(List<Wanted> wanted, RenderQualityTier tier)
        {
            foreach (AppliedFeature applied in _applied)
                if (applied.Handle != 0 && RenderFeatures.GetState(applied.Handle) != RenderFeatureState.Unknown)
                    RenderFeatures.Remove(applied.Handle);
            _applied.Clear();
            foreach (Wanted item in wanted)
            {
                RenderFeatureOptions options = new()
                {
                    Name = item.Feature.Name.Length > 0 ? item.Feature.Name : null,
                    Gap = item.Feature.Gap,
                    Views = item.Views,
                    Order = item.Order,
                    Bindings = item.Feature.Bindings.Count > 0 ? new Dictionary<string, string>(item.Feature.Bindings) : null,
                };
                ulong handle = RenderFeatures.Add(item.Feature.Type, options);
                _applied.Add(new AppliedFeature(item.Pipeline, item.Feature.Id, handle, item.Type));
            }
            Version++;
            int running = _applied.Count(a => a.Handle != 0);
            Debug.Log($"[Pipelines] Applied {running} feature(s) at tier {tier}" + (_applied.Count > running ? $", {_applied.Count - running} failed" : string.Empty));
        }

        private static void WriteSettings(ulong handle, PipelineFeatureAsset feature, RenderQualityTier tier)
        {
            if (handle == 0)
                return;
            List<RenderFeatureSettingInfo> declared = RenderFeatures.GetSettingsOf(handle);
            foreach (string name in SettingNames(feature, tier))
                if (declared.Any(s => s.Name == name) && feature.SettingAt(name, tier) is float[] values && values.Length > 0)
                    RenderFeatures.SetSetting(handle, name, values);
        }

        private static void Report(string key, string message)
        {
            if (_reported.Add(key))
                Debug.LogWarning(message);
        }
    }
}
