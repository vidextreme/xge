// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Feeds the engine's render pipelines (xg.RenderPipelines) from the project: the pipelines Project Settings > Rendering
    // assigns (a default plus optional Scene and Game ones), the quality tier (the Pipeline Editor's preview tier wins),
    // and the drafts the Pipeline Editor runs with Auto Apply, sent as the generated data they would build to. The engine
    // adds the features, writes their settings and applies the settings stored for instances added from code; without a
    // project it runs its forward.xgp.
    public static class PipelineRuntime
    {
        public const string SettingsId = "Rendering";
        public const string DefaultKey = "defaultPipeline";
        public const string SceneKey = "scenePipeline";
        public const string GameKey = "gamePipeline";
        public const string TierKey = "tier";
        public const string ResolutionKey = "resolution";
        public const string BudgetKey = "pipelineBudget";
        public const string LightShadowAtlasKey = "lightShadowAtlas";
        public const string ShadowResolutionKey = "shadowResolution";
        // The SoftShadows name in lowercase; missing = by quality tier.
        public const string SoftShadowsKey = "softShadows";
        // The AntiAliasing name in lowercase; missing = by quality tier.
        public const string AntiAliasingKey = "antiAliasing";
        public const string MoodKey = "defaultMood";
        public const string DensityTargetKey = "textureDensityTarget";
        public const int DefaultBudget = 512;
        public const int DefaultDensityTarget = 512;

        private sealed class DraftState
        {
            public PipelineAsset Asset = null!;
            public byte[] Sent = Array.Empty<byte>();
        }

        private static readonly Dictionary<string, DraftState> _drafts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _dropped = new(StringComparer.OrdinalIgnoreCase);
        private static readonly string[] _assigned = { string.Empty, string.Empty, string.Empty };
        private static string _settingsPath = string.Empty;
        private static DateTime _settingsStamp;
        private static long _lastSettingsCheck;
        private static string _default = string.Empty;
        private static string _scene = string.Empty;
        private static string _game = string.Empty;
        private static RenderQualityTier _tier = RenderQualityTier.High;
        private static float _renderScale;
        private static float _sentRenderScale;
        private static int _lightShadowAtlas = GameSettingsFile.DefaultLightShadowAtlas;
        private static int _sentLightShadowAtlas = GameSettingsFile.DefaultLightShadowAtlas;
        private static int _shadowResolution = GameSettingsFile.DefaultShadowResolution;
        private static int _sentShadowResolution = GameSettingsFile.DefaultShadowResolution;
        private static SoftShadows _softShadows;
        private static SoftShadows _sentSoftShadows;
        private static AntiAliasing _antiAliasing;
        private static AntiAliasing _sentAntiAliasing;
        private static string _mood = string.Empty;
        private static string _sentMood = string.Empty;
        private static uint _budget = DefaultBudget;
        private static uint? _sentBudget;
        private static int _densityTarget = DefaultDensityTarget;

        // The tier the Pipeline Editor previews (not saved); null runs the project's tier.
        public static RenderQualityTier? EditorTier { get; set; }
        public static RenderQualityTier ProjectTier => _tier;
        // The project's 3D resolution as a render scale; 0 leaves it to the renderer.
        public static float ProjectRenderScale => _renderScale;
        // The edge of the project's texture for point and spot light shadows; 0 = off.
        public static int ProjectLightShadowAtlas => _lightShadowAtlas;
        public static int ProjectShadowResolution => _shadowResolution;
        public static SoftShadows ProjectSoftShadows => _softShadows;
        public static AntiAliasing ProjectAntiAliasing => _antiAliasing;
        // Texels per metre the project's textures aim for (Density Analysis).
        public static int ProjectDensityTarget => _densityTarget;
        // The project's default mood by asset GUID (empty: none).
        public static string ProjectMood => _mood;
        public static RenderQualityTier Tier => EditorTier ?? _tier;
        public static string DefaultPipeline => _default;
        // The pipeline of the open scene in use (Scene Settings, empty: none); the Scene and Game views run it.
        public static string OpenScenePipeline { get; internal set; } = string.Empty;
        // The pipeline the Scene view runs (empty: the engine's forward.xgp).
        public static string ScenePipeline => OpenScenePipeline.Length > 0 ? OpenScenePipeline : _scene.Length > 0 ? _scene : _default;
        // The pipeline the Game view runs (empty: the engine's forward.xgp).
        public static string GamePipeline => OpenScenePipeline.Length > 0 ? OpenScenePipeline : ProjectGamePipeline;
        // The project's pipeline for the game; the standalone player runs it as its default.
        public static string ProjectGamePipeline => _game.Length > 0 ? _game : _default;
        // Changes whenever the engine rebuilds the pipelines' instances.
        public static int Version => (int)RenderPipelines.Version;

        // automatic, full or half.
        public static float ParseResolution(string text) => text switch { "full" => 1.0f, "half" => 0.5f, _ => 0.0f };

        public static RenderQualityTier ParseTier(string text) => PipelineAsset.ParseTier(text) ?? RenderQualityTier.High;

        // Runs a draft of a pipeline (by GUID) in place of its data; null goes back to the data once a build of the pipeline
        // that is queued or running has finished (the engine keeps the draft until the rebuilt data has loaded).
        public static void SetDraft(string guid, PipelineAsset? draft)
        {
            if (draft is null)
                DropDraft(guid);
            else if (_drafts.TryGetValue(guid, out DraftState? state))
                state.Asset = draft;
            else
            {
                _drafts[guid] = new DraftState { Asset = draft };
                _dropped.Remove(guid);
            }
        }

        // Drops a draft only when it is still this one (another view may run its own draft of the pipeline).
        public static void ClearDraft(string guid, PipelineAsset draft)
        {
            if (_drafts.TryGetValue(guid, out DraftState? current) && ReferenceEquals(current.Asset, draft))
                DropDraft(guid);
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
            ResourceID.TryParse(guid, out ResourceID id) && !string.IsNullOrEmpty(feature) ? RenderPipelines.FeatureOf(id.File, feature) : 0;

        // Whether an instance was added by a pipeline (otherwise it was added from code).
        public static bool IsApplied(ulong handle) => RenderPipelines.IsApplied(handle);

        // Makes the next Update read Rendering.json again (after Project Settings writes it).
        public static void ReloadSettings() => _settingsStamp = default;

        public static string SettingsPath(string projectRoot) => Path.Combine(projectRoot, "ProjectSettings", SettingsId + ".json");

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
            {
                if (_settingsPath.Length > 0)
                    Clear();
                return;
            }
            CheckSettings(assets.Index.ProjectRoot);
            RenderQualityTier tier = Tier;
            if (SceneViews.HasRenderer() != 0 && RenderFeatures.QualityTier != tier)
                RenderFeatures.QualityTier = tier;
            SendRenderScale(_renderScale);
            SendLightShadowAtlas(_lightShadowAtlas);
            SendShadowResolution(_shadowResolution);
            SendSoftShadows(_softShadows);
            SendAntiAliasing(_antiAliasing);
            SendMood(_mood);
            SendBudget(_budget);
            Assign(RenderPipelineSlot.Default, _default);
            Assign(RenderPipelineSlot.Scene, _scene);
            Assign(RenderPipelineSlot.Game, _game);
            foreach ((string guid, DraftState state) in _drafts)
            {
                if (!ResourceID.TryParse(guid, out ResourceID id))
                    continue;
                byte[] data = PipelineAssets.DataBytes(state.Asset, guid);
                if (data.AsSpan().SequenceEqual(state.Sent))
                    continue;
                if (RenderPipelines.SetDraft(id.File, data))
                    state.Sent = data;
                else
                    Debug.LogWarning($"[Pipelines] The engine refused the draft of {guid}");
            }
            _dropped.RemoveWhere(guid =>
            {
                if (assets.PathOf(guid) is string path && assets.IsBuilding(path))
                    return false;
                if (ResourceID.TryParse(guid, out ResourceID id))
                    RenderPipelines.SetDraft(id.File, ReadOnlySpan<byte>.Empty);
                return true;
            });
        }

        // Unassigns the project's pipelines and drops the drafts (the engine goes back to its forward.xgp).
        public static void Clear()
        {
            foreach (string guid in _drafts.Keys)
                _dropped.Add(guid);
            _drafts.Clear();
            foreach (string guid in _dropped)
                if (ResourceID.TryParse(guid, out ResourceID id))
                    RenderPipelines.SetDraft(id.File, ReadOnlySpan<byte>.Empty);
            _dropped.Clear();
            _default = _scene = _game = string.Empty;
            _renderScale = 0.0f;
            SendRenderScale(_renderScale);
            _lightShadowAtlas = GameSettingsFile.DefaultLightShadowAtlas;
            SendLightShadowAtlas(_lightShadowAtlas);
            _shadowResolution = GameSettingsFile.DefaultShadowResolution;
            SendShadowResolution(_shadowResolution);
            _softShadows = SoftShadows.ByQualityTier;
            SendSoftShadows(_softShadows);
            _antiAliasing = AntiAliasing.ByQualityTier;
            SendAntiAliasing(_antiAliasing);
            _mood = string.Empty;
            SendMood(_mood);
            _budget = DefaultBudget;
            _densityTarget = DefaultDensityTarget;
            SendBudget(_budget);
            Assign(RenderPipelineSlot.Default, string.Empty);
            Assign(RenderPipelineSlot.Scene, string.Empty);
            Assign(RenderPipelineSlot.Game, string.Empty);
            _settingsPath = string.Empty;
            _settingsStamp = default;
        }

        // Sent only when it changes, so a config's RenderScale stays while the project leaves it to the renderer.
        private static void SendRenderScale(float scale)
        {
            if (scale == _sentRenderScale)
                return;
            RenderFeatures.RenderScale = scale;
            _sentRenderScale = scale;
        }

        // Like the render scale: a config's size stays while the project keeps the default.
        private static void SendLightShadowAtlas(int size)
        {
            if (size == _sentLightShadowAtlas)
                return;
            RenderFeatures.SetLightShadowAtlas((uint)size);
            _sentLightShadowAtlas = size;
        }

        private static void SendShadowResolution(int size)
        {
            ShadowCascadeSplitsDrawer.ProjectResolution = size;
            if (size == _sentShadowResolution)
                return;
            RenderFeatures.SetShadowResolution((uint)size);
            _sentShadowResolution = size;
        }

        private static void SendSoftShadows(SoftShadows way)
        {
            if (way == _sentSoftShadows)
                return;
            RenderFeatures.SetSoftShadows(way);
            _sentSoftShadows = way;
        }

        private static void SendAntiAliasing(AntiAliasing way)
        {
            if (way == _sentAntiAliasing)
                return;
            RenderFeatures.SetAntiAliasing(way);
            _sentAntiAliasing = way;
        }

        private static void SendMood(string guid)
        {
            if (string.Equals(guid, _sentMood, StringComparison.OrdinalIgnoreCase))
                return;
            _sentMood = guid;
            ResourceGUID? mood = null;
            if (ResourceID.TryParse(guid, out ResourceID id))
                mood = id.File;
            else if (guid.Length > 0)
                Debug.LogWarning($"[Moods] The default mood \"{guid}\" isn't an asset GUID");
            Moods.SetProject(mood);
        }

        public static SoftShadows ParseSoftShadows(string text) =>
            Enum.TryParse(text, true, out SoftShadows way) && Enum.IsDefined(way) ? way : SoftShadows.ByQualityTier;

        public static AntiAliasing ParseAntiAliasing(string text) =>
            Enum.TryParse(text, true, out AntiAliasing way) && Enum.IsDefined(way) ? way : AntiAliasing.ByQualityTier;

        private static void SendBudget(uint budget)
        {
            if (_sentBudget == budget)
                return;
            RenderFeatures.SetPipelineBudget(budget);
            _sentBudget = budget;
        }

        private static void DropDraft(string guid)
        {
            if (_drafts.Remove(guid))
                _dropped.Add(guid);
        }

        private static void Assign(RenderPipelineSlot slot, string guid)
        {
            int index = (int)slot;
            if (string.Equals(_assigned[index], guid, StringComparison.OrdinalIgnoreCase))
                return;
            ResourceGUID? pipeline = null;
            if (guid.Length > 0)
            {
                if (ResourceID.TryParse(guid, out ResourceID id))
                    pipeline = id.File;
                else
                    Debug.LogWarning($"[Pipelines] The {slot} pipeline \"{guid}\" isn't an asset GUID");
            }
            if (RenderPipelines.Assign(slot, pipeline))
                _assigned[index] = guid;
        }

        private static IEnumerable<(RenderViewKinds Kind, string Guid)> Assignments()
        {
            yield return (RenderViewKinds.Scene, ScenePipeline);
            yield return (RenderViewKinds.Game, GamePipeline);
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
            _renderScale = ParseResolution(file.GetString(ResolutionKey));
            _lightShadowAtlas = Math.Max(file.GetInt(LightShadowAtlasKey, GameSettingsFile.DefaultLightShadowAtlas), 0);
            _shadowResolution = Math.Max(file.GetInt(ShadowResolutionKey, GameSettingsFile.DefaultShadowResolution), 256);
            _softShadows = ParseSoftShadows(file.GetString(SoftShadowsKey));
            _antiAliasing = ParseAntiAliasing(file.GetString(AntiAliasingKey));
            _mood = file.GetString(MoodKey);
            _budget = (uint)Math.Max(file.GetInt(BudgetKey, DefaultBudget), 0);
            _densityTarget = Math.Max(file.GetInt(DensityTargetKey, DefaultDensityTarget), 1);
        }
    }
}
