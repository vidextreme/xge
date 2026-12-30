// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The feature types registered by every module, read at most twice a second (editors ask every frame).
    public static class PipelineTypes
    {
        private static List<RenderFeatureTypeInfo> _types = new();
        private static List<RenderFeatureTypeInfo> _sections = new();
        private static long _read = -1_000_000;

        public static IReadOnlyList<RenderFeatureTypeInfo> All
        {
            get
            {
                Refresh();
                return _types;
            }
        }

        // The sections of a mood that belong to no feature (RenderFeatures.GetSections), by id.
        public static RenderFeatureTypeInfo? Section(string id)
        {
            Refresh();
            return _sections.FirstOrDefault(t => t.Id == id);
        }

        private static void Refresh()
        {
            long now = Environment.TickCount64;
            if (now - _read <= 500)
                return;
            _types = RenderFeatures.GetTypes();
            _sections = RenderFeatures.GetSections();
            _read = now;
        }

        public static RenderFeatureTypeInfo? Find(string id) => All.FirstOrDefault(t => t.Id == id);

        // The types assets can add (they have a Create callback), by display name.
        public static IEnumerable<RenderFeatureTypeInfo> Creatable => All.Where(t => t.Creatable).OrderBy(t => t.DisplayName, StringComparer.OrdinalIgnoreCase);

        public static bool Allows(RenderFeatureTypeInfo? type, RenderGap gap) =>
            type is null || type.AllowedGaps.Allows(gap);

        public static void Invalidate() => _read = -1_000_000;
    }

    // The data of one .xrp pipeline being edited: the saved asset and the draft. Edits change the draft (and bump
    // DraftVersion); Apply writes the file; Revert drops the draft. With AutoApply on (the default) and unsaved changes,
    // the draft runs in place of the file while the pipeline is active. No UI, so batch tools can drive it too.
    public sealed class PipelineToolDriver : IAssetDriver
    {
        private bool _autoApply = true;
        private string? _draftGuid;

        public PipelineToolDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; private set; }
        public string? Error { get; private set; }
        public PipelineAsset Saved { get; private set; } = new();
        public PipelineAsset Draft { get; private set; } = new();
        public int DraftVersion { get; private set; }

        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string? Guid => ProjectService.Assets?.GuidOf(Path);
        public bool HasPendingChanges => !Draft.SameAs(Saved) || Tags.IsDirty;

        // Unsaved edits to the asset's user tags.
        public TagDraft Tags { get; }
        public bool IsActive => PipelineRuntime.IsActive(Guid);

        // The renderer runs the draft while there are unsaved changes; off, it runs the saved file until Save.
        public bool AutoApply
        {
            get => _autoApply;
            set
            {
                _autoApply = value;
                SyncDraft();
            }
        }

        public void Load()
        {
            Error = null;
            if (ProjectService.Assets is not { } assets)
            {
                Error = "No project is open.";
                return;
            }
            try
            {
                Saved = PipelineAsset.Read(assets.FullPath(Path));
                Draft = Saved.Clone();
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = $"This pipeline can't be read: {e.Message}";
                Saved = new PipelineAsset();
                Draft = new PipelineAsset();
            }
            Changed();
        }

        public void Changed()
        {
            DraftVersion++;
            SyncDraft();
        }

        public PipelineFeatureAsset? Find(string? id) => Draft.Find(id);

        // A new feature of a registered type: at the end of its default gap, or right after the selected feature when
        // the type may go in that feature's gap. A second instance of a type gets a name so the two stay apart.
        public PipelineFeatureAsset Add(string typeId, string? after = null)
        {
            RenderFeatureTypeInfo? type = PipelineTypes.Find(typeId);
            PipelineFeatureAsset? anchor = Find(after);
            RenderGap gap = anchor is not null && PipelineTypes.Allows(type, anchor.Gap) ? anchor.Gap : type?.DefaultGap ?? RenderGap.AfterOpaque;
            PipelineFeatureAsset feature = new() { Id = PipelineAsset.NewId(), Type = typeId, Gap = gap };
            if (typeId == PipelineAsset.EyeAdaptationType)
                feature.Views = RenderViewKinds.Game;
            for (int i = 2; Draft.Features.Any(f => f.Key == feature.Key); i++)
                feature.Name = (type?.DisplayName ?? typeId) + " " + i;
            Draft.Features.Add(feature);
            Draft.Move(feature.Id, gap);
            if (anchor is not null && anchor.Gap == gap)
            {
                List<PipelineFeatureAsset> inGap = Draft.InGap(gap).ToList();
                int target = inGap.IndexOf(anchor) + 1;
                while (inGap.IndexOf(feature) > target && Draft.Step(feature.Id, -1))
                    inGap = Draft.InGap(gap).ToList();
            }
            Changed();
            return feature;
        }

        public void Remove(string id)
        {
            if (Draft.Features.RemoveAll(f => f.Id == id) > 0)
                Changed();
        }

        public bool Step(string id, int step)
        {
            if (!Draft.Step(id, step))
                return false;
            Changed();
            return true;
        }

        // Steps a feature within its gap, or past the end into the next gap its type allows (dragging uses it).
        public bool StepAcross(string id, int step)
        {
            if (Find(id) is not PipelineFeatureAsset feature)
                return false;
            if (Step(id, step))
                return true;
            RenderFeatureTypeInfo? type = PipelineTypes.Find(feature.Type);
            for (int at = feature.Gap.RunOrder() + step; at >= 0 && at < RenderGapOrder.Gaps.Count; at += step)
            {
                RenderGap target = RenderGapOrder.Gaps[at];
                if (!PipelineTypes.Allows(type, target))
                    continue;
                string? first = step > 0 ? Draft.InGap(target).FirstOrDefault()?.Id : null;
                return MoveTo(id, target, first);
            }
            return false;
        }

        // Moves a feature to the end of another gap (or before a feature of it); false when its type doesn't allow the gap.
        public bool MoveTo(string id, RenderGap gap, string? before = null)
        {
            if (Find(id) is not PipelineFeatureAsset feature || !PipelineTypes.Allows(PipelineTypes.Find(feature.Type), gap))
                return false;
            if (!Draft.Move(id, gap, before))
                return false;
            Changed();
            return true;
        }

        public void SetBase(string basePipeline)
        {
            if (Draft.Base == basePipeline)
                return;
            Draft.Base = basePipeline;
            Changed();
        }

        public void Edit(string id, Action<PipelineFeatureAsset> edit)
        {
            if (Find(id) is not PipelineFeatureAsset feature)
                return;
            edit(feature);
            Changed();
        }

        // Sets a setting on the feature (tier null) or as a tier override.
        public void SetSetting(string id, string name, float[] values, RenderQualityTier? tier = null) => Edit(id, feature =>
        {
            if (tier is RenderQualityTier level)
            {
                if (!feature.Tiers.TryGetValue(level, out PipelineTierAsset? overrides))
                    feature.Tiers[level] = overrides = new PipelineTierAsset();
                overrides.Settings[name] = values;
            }
            else
            {
                feature.Settings[name] = values;
            }
        });

        // Sets several settings as one change.
        public void SetSettings(string id, IReadOnlyDictionary<string, float[]> values, RenderQualityTier? tier = null) => Edit(id, feature =>
        {
            IDictionary<string, float[]> settings = feature.Settings;
            if (tier is RenderQualityTier level)
            {
                if (!feature.Tiers.TryGetValue(level, out PipelineTierAsset? overrides))
                    feature.Tiers[level] = overrides = new PipelineTierAsset();
                settings = overrides.Settings;
            }
            foreach ((string name, float[] value) in values)
                settings[name] = value;
        });

        public void ResetSettings(string id, IReadOnlyList<string> names, RenderQualityTier? tier = null) => Edit(id, feature =>
        {
            if (tier is not RenderQualityTier level)
            {
                foreach (string name in names)
                    feature.Settings.Remove(name);
            }
            else if (feature.Tiers.TryGetValue(level, out PipelineTierAsset? overrides))
            {
                foreach (string name in names)
                    overrides.Settings.Remove(name);
                if (overrides.IsEmpty)
                    feature.Tiers.Remove(level);
            }
        });

        // The draft's value at a tier (null: the feature's own); null when nothing sets it.
        public float[]? Setting(string id, string name, RenderQualityTier? tier) =>
            Find(id) is not { } feature ? null : tier is RenderQualityTier level ? feature.SettingAt(name, level) : feature.Settings.GetValueOrDefault(name);

        // Sets an asset setting to an asset GUID (32 hex digits); null or empty clears it.
        public void SetAsset(string id, string name, string? guid) => Edit(id, feature =>
        {
            if (string.IsNullOrEmpty(guid))
                feature.Assets.Remove(name);
            else
                feature.Assets[name] = guid.ToLowerInvariant();
        });

        // Drops a setting value (the type's default runs) or a tier override.
        public void ResetSetting(string id, string name, RenderQualityTier? tier = null) => Edit(id, feature =>
        {
            if (tier is RenderQualityTier level)
            {
                if (feature.Tiers.TryGetValue(level, out PipelineTierAsset? overrides))
                {
                    overrides.Settings.Remove(name);
                    if (overrides.IsEmpty)
                        feature.Tiers.Remove(level);
                }
            }
            else
            {
                feature.Settings.Remove(name);
            }
        });

        // Stores a setting of an instance added from code (by its instance key) in the pipeline, or its override at a tier.
        public void SetCodeSetting(string key, string name, float[] values, RenderQualityTier? tier = null)
        {
            Draft.SetCodeSetting(key, name, values, tier);
            Changed();
        }

        public void ResetCodeSetting(string key, string name, RenderQualityTier? tier = null)
        {
            if (Draft.ResetCodeSetting(key, name, tier))
                Changed();
        }

        // Holds an instance added from code on or off in the pipeline, or gives it back to its code with null.
        public void SetCodeEnabled(string key, bool? enabled)
        {
            if (Draft.SetCodeEnabled(key, enabled))
                Changed();
        }

        public void SetTierEnabled(string id, RenderQualityTier tier, bool? enabled) => Edit(id, feature =>
        {
            if (!feature.Tiers.TryGetValue(tier, out PipelineTierAsset? overrides))
                feature.Tiers[tier] = overrides = new PipelineTierAsset();
            overrides.Enabled = enabled;
            if (overrides.IsEmpty)
                feature.Tiers.Remove(tier);
        });

        public List<string> Problems() => Draft.Problems(PipelineTypes.All);

        public void Apply()
        {
            Tags.Apply();
            if (!Draft.SameAs(Saved))
                SaveTo(Path);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(Draft.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject? meta = Draft.Meta;
            Draft = PipelineAsset.Parse(UndoState.Read(state, Tags).ToJsonString());
            Draft.Meta = meta;
            Changed();
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
            Changed();
        }

        // Writes the draft to another asset path ("Assets/..."), which this driver then edits. The copy gets a new GUID.
        public bool SaveAs(string path)
        {
            if (!SaveTo(path, true))
                return false;
            Path = path;
            Tags.Apply();
            return true;
        }

        public void Reload() => Load();

        public void Dispose()
        {
            ReleaseDraft();
            AssetDrafts.Remove(this);
        }

        private void SyncDraft()
        {
            string? guid = Guid;
            if (_draftGuid is not null && (_draftGuid != guid || !_autoApply || !HasPendingChanges))
                ReleaseDraft();
            if (guid is not null && _autoApply && Error is null && HasPendingChanges)
            {
                PipelineRuntime.SetDraft(guid, Draft);
                _draftGuid = guid;
            }
        }

        private void ReleaseDraft()
        {
            if (_draftGuid is not null)
                PipelineRuntime.ClearDraft(_draftGuid, Draft);
            _draftGuid = null;
        }

        private bool SaveTo(string path, bool copy = false)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            if (Error is not null)
            {
                Debug.LogError($"[Pipelines] {path} was not saved, because {Path} couldn't be read: {Error}");
                return false;
            }
            string full = assets.FullPath(path);
            PipelineAsset written = Draft.Clone();
            written.Meta = CurrentMeta(full) ?? written.Meta?.DeepClone().AsObject() ?? new JsonObject();
            if (copy || written.Meta["guid"] is null)
                written.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = written.Meta["tags"]?.DeepClone() ?? new JsonArray() };
            try
            {
                written.Write(full);
                assets.RequestBuild(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Pipelines] Could not save {path}: {e.Message}");
                return false;
            }
            ReleaseDraft();
            Draft.Meta = written.Meta.DeepClone().AsObject();
            Saved = Draft.Clone();
            Changed();
            Debug.Log($"[Pipelines] Saved {path}");
            AssetDrafts.Saved(path, this);
            return true;
        }

        private static JsonObject? CurrentMeta(string full)
        {
            if (!File.Exists(full))
                return null;
            try
            {
                return PipelineAsset.Read(full).Meta;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return null;
            }
        }
    }
}
