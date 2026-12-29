// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One .xcg being edited: the saved graph and the draft, its tags, and the Step assets changed from here (Apply to
    // Asset), which are saved and reverted with it. Call Changed after every edit of the draft. No UI.
    public sealed class ChoreoGraphDriver : IAssetDriver
    {
        private readonly Dictionary<string, (ChoreoStepAsset Asset, long Stamp)?> _steps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _stepDrafts = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _pushed = new();
        private string _savedContent = string.Empty;
        private string _content = string.Empty;
        private int _contentVersion = -1;
        private int _pushedVersion = -1;
        private int _pushedGeneration = -1;
        private string _pushedGuid = string.Empty;
        private long _stepsChecked;

        public ChoreoGraphDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        private static readonly List<ChoreoGraphDriver> _shared = new();
        private int _users;

        // The driver of a graph for a window: the one another window has, or a new one. Every Acquire needs a Release.
        public static ChoreoGraphDriver Acquire(string path)
        {
            ChoreoGraphDriver? driver = _shared.Find(d => string.Equals(d.Path, path, StringComparison.OrdinalIgnoreCase));
            if (driver is null)
                _shared.Add(driver = new ChoreoGraphDriver(path));
            driver._users++;
            return driver;
        }

        public void Release()
        {
            if (--_users > 0)
                return;
            _shared.Remove(this);
            Dispose();
        }

        // Another window shows it too.
        public bool IsShared => _users > 1;

        public string Path { get; private set; }
        public string? Error { get; private set; }
        public ChoreoGraphAsset Asset { get; private set; } = new();
        public ChoreoGraphData Graph => Asset.Data;
        public TagDraft Tags { get; }
        public int Version { get; private set; }

        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        // The asset's GUID text; empty before the file was indexed.
        public string Guid => ProjectService.Assets?.GuidOf(Path) ?? Asset.Meta?["guid"]?.GetValue<string>() ?? string.Empty;
        public bool HasPendingChanges => Error is null && (Content != _savedContent || Tags.IsDirty || _stepDrafts.Count > 0);

        private string Content
        {
            get
            {
                if (_contentVersion != Version)
                {
                    _content = Asset.ContentJSON();
                    _contentVersion = Version;
                }
                return _content;
            }
        }

        public void Changed() => Version++;

        public void Load()
        {
            Error = null;
            _stepDrafts.Clear();
            _steps.Clear();
            Changed();
            if (ProjectService.Assets is not { } assets)
            {
                Error = "No project is open.";
                return;
            }
            try
            {
                Asset = ChoreoGraphAsset.Read(assets.FullPath(Path));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = $"This Choreo Graph can't be read: {e.Message}";
                Asset = new ChoreoGraphAsset();
            }
            _savedContent = Content;
        }

        public void Reload() => Load();

        // ------------------------------------------------------------
        // Step assets
        // ------------------------------------------------------------

        // A Step asset by its GUID as this graph sees it: with the changes made here, else as its own editor or the file has it.
        public ChoreoStepData? StepAsset(string guid)
        {
            if (_stepDrafts.TryGetValue(guid, out string? draft))
                return ChoreoStepAsset.Parse(draft).Data;
            if (ProjectService.Assets is not { } assets)
                return null;
            foreach (IAssetDriver open in AssetDrafts.All)
                if (open is ChoreoStepDriver { Error: null, HasPendingChanges: true } step && string.Equals(step.Guid, guid, StringComparison.OrdinalIgnoreCase))
                    return step.Asset.Data;
            return ReadStep(assets, guid)?.Data;
        }

        private ChoreoStepAsset? ReadStep(AssetDatabase assets, string guid)
        {
            if (Environment.TickCount64 - _stepsChecked > 500)
            {
                _stepsChecked = Environment.TickCount64;
                foreach ((string known, (ChoreoStepAsset, long Stamp)? entry) in _steps.ToArray())
                    if (entry is null || assets.PathOf(known) is not { } at || Stamp(assets.FullPath(at)) != entry.Value.Stamp)
                    {
                        _steps.Remove(known);
                        _pushed.Remove(known);
                    }
            }
            if (_steps.TryGetValue(guid, out (ChoreoStepAsset Asset, long Stamp)? cached))
                return cached?.Asset;
            try
            {
                if (assets.PathOf(guid) is { } path && ChoreoStepAsset.IsStep(path))
                {
                    string full = assets.FullPath(path);
                    ChoreoStepAsset asset = ChoreoStepAsset.Read(full);
                    _steps[guid] = (asset, Stamp(full));
                    return asset;
                }
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Choreo] The Step asset {guid} can't be read: {e.Message}");
            }
            _steps[guid] = null;
            return null;
        }

        private static long Stamp(string full) => File.Exists(full) ? File.GetLastWriteTimeUtc(full).Ticks : 0;

        public static string StepName(string guid) => ProjectService.Assets?.PathOf(guid) is { } path ? System.IO.Path.GetFileNameWithoutExtension(path) : "Missing Step Asset";

        // Changes a Step asset from this graph. Saved with it.
        public void EditStep(string guid, Action<ChoreoStepData> edit)
        {
            if (ProjectService.Assets is not { } assets || ReadStep(assets, guid) is not { } saved)
                return;
            ChoreoStepAsset asset = _stepDrafts.TryGetValue(guid, out string? draft) ? ChoreoStepAsset.Parse(draft) : saved.Clone();
            edit(asset.Data);
            SetStepDraft(guid, asset.ContentJSON(), saved);
            Changed();
        }

        private void SetStepDraft(string guid, string content, ChoreoStepAsset saved)
        {
            if (content == saved.ContentJSON())
                _stepDrafts.Remove(guid);
            else
                _stepDrafts[guid] = content;
            _pushed.Remove(guid);
        }

        // ------------------------------------------------------------
        // Undo
        // ------------------------------------------------------------

        // Everything undo goes back to: the graph, its tags and the Step assets changed here.
        public string State()
        {
            JsonObject state = new() { ["graph"] = Content, ["tags"] = new JsonArray(Tags.Get().Order(StringComparer.OrdinalIgnoreCase).Select(t => (JsonNode?)t).ToArray()) };
            if (_stepDrafts.Count > 0)
                state["steps"] = new JsonObject(_stepDrafts.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));
            return state.ToJsonString();
        }

        public static (ChoreoGraphAsset Graph, string[] Tags, Dictionary<string, string> Steps) ReadState(string state)
        {
            JsonObject json = JsonNode.Parse(state)!.AsObject();
            return (ChoreoGraphAsset.Parse(json["graph"]!.GetValue<string>()), json["tags"]!.AsArray().Select(t => t!.GetValue<string>()).ToArray(),
                (json["steps"] as JsonObject)?.ToDictionary(s => s.Key, s => s.Value!.GetValue<string>()) ?? new Dictionary<string, string>());
        }

        string IUndoDraft.UndoName => Name;

        string? IUndoDraft.CaptureUndo() => Error is null ? State() : null;

        void IUndoDraft.RestoreUndo(string state) => RestoreState(state);

        string? IUndoDraft.DescribeUndo(string before, string after) => ChoreoUndo.Describe(Name, before, after);

        public void RestoreState(string state)
        {
            (ChoreoGraphAsset graph, string[] tags, Dictionary<string, string> steps) = ReadState(state);
            graph.Meta = Asset.Meta;
            string before = Content;
            Asset = graph;
            foreach (string tag in Tags.Get().Except(tags, StringComparer.OrdinalIgnoreCase).ToArray())
                Tags.Remove(tag);
            foreach (string tag in tags)
                Tags.Add(tag);
            foreach (string guid in _stepDrafts.Keys.Union(steps.Keys).ToArray())
            {
                _stepDrafts.Remove(guid);
                _pushed.Remove(guid);
                if (steps.TryGetValue(guid, out string? content) && ProjectService.Assets is { } assets && ReadStep(assets, guid) is { } saved)
                    SetStepDraft(guid, content, saved);
            }
            Changed();
            if (Content != before)
                Restored?.Invoke();
        }

        // Undo or redo changed the graph.
        public event Action? Restored;

        // ------------------------------------------------------------
        // Saving
        // ------------------------------------------------------------

        public void Apply()
        {
            SaveSteps();
            Tags.Apply();
            if (Content != _savedContent)
                SaveTo(Path, false);
        }

        public void Revert()
        {
            ChoreoGraphAsset saved = ChoreoGraphAsset.Parse(_savedContent);
            saved.Meta = Asset.Meta;
            Asset = saved;
            Tags.Revert();
            foreach (string guid in _stepDrafts.Keys)
                _pushed.Remove(guid);
            _stepDrafts.Clear();
            Changed();
            Restored?.Invoke();
        }

        public bool SaveAs(string path)
        {
            string[] tags = Tags.Get().ToArray();
            SaveSteps();
            if (!SaveTo(path, true))
                return false;
            Tags.Revert();
            Path = path;
            foreach (string tag in tags)
                Tags.Add(tag);
            Tags.Apply();
            return true;
        }

        private void SaveSteps()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            foreach ((string guid, string content) in _stepDrafts.ToArray())
            {
                if (assets.PathOf(guid) is not { } path)
                    continue;
                try
                {
                    ChoreoStepAsset asset = ChoreoStepAsset.Parse(content);
                    asset.Meta = ChoreoStepAsset.Read(assets.FullPath(path)).Meta;
                    asset.Write(assets.FullPath(path));
                    assets.RequestBuild(path);
                    _stepDrafts.Remove(guid);
                    _steps.Remove(guid);
                    AssetDrafts.Saved(path, this);
                    Debug.Log($"[Choreo] Saved {path}");
                }
                catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
                {
                    Debug.LogError($"[Choreo] Could not save {path}: {e.Message}");
                }
            }
        }

        private bool SaveTo(string path, bool copy)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            if (Error is not null)
            {
                Debug.LogError($"[Choreo] {path} was not saved, because {Path} couldn't be read: {Error}");
                return false;
            }
            string full = assets.FullPath(path);
            ChoreoGraphAsset written = Asset.Clone();
            written.Meta = (copy ? null : CurrentMeta(full)) ?? written.Meta ?? new JsonObject();
            if (copy || written.Meta["guid"] is null)
                written.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() };
            try
            {
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Choreo] Could not save {path}: {e.Message}");
                return false;
            }
            assets.RequestBuild(path);
            Asset.Meta = written.Meta.DeepClone().AsObject();
            _savedContent = Content;
            Debug.Log($"[Choreo] Saved {path}");
            AssetDrafts.Saved(path, this);
            return true;
        }

        private static JsonObject? CurrentMeta(string full)
        {
            if (!File.Exists(full))
                return null;
            try
            {
                return ChoreoGraphAsset.Read(full).Meta;
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------
        // Playing the edited graph
        // ------------------------------------------------------------

        // Hands the graph and its Step assets as they are edited to where they play. Returns whether anything was new.
        public bool Push()
        {
            if (Error is not null || Guid.Length == 0)
                return false;
            bool all = _pushedGeneration != ChoreoScripts.Generation || _pushedGuid != Guid;
            if (all)
            {
                if (_pushedGuid.Length > 0 && _pushedGuid != Guid)
                    ChoreoScripts.SetEdited(_pushedGuid, null);
                _pushed.Clear();
                _pushedGeneration = ChoreoScripts.Generation;
                _pushedGuid = Guid;
            }
            bool any = all || _pushedVersion != Version;
            if (any)
            {
                _pushedVersion = Version;
                ChoreoScripts.SetEdited(Guid, ChoreoGraphAsset.RuntimeJSON(Graph, Name));
            }
            foreach (string guid in Asset.StepAssets())
                if (StepAsset(guid) is { } step && _pushed.Add(guid))
                {
                    ChoreoScripts.SetEdited(guid, step.ToJSON().ToJsonString());
                    any = true;
                }
            return any;
        }

        public void Dispose()
        {
            AssetDrafts.Remove(this);
            if (_pushedGuid.Length == 0 || _pushedGeneration != ChoreoScripts.Generation)
                return;
            ChoreoScripts.SetEdited(_pushedGuid, null);
            foreach (string guid in _pushed)
                ChoreoScripts.SetEdited(guid, null);
        }
    }

    // One .xct being edited: a Step type with its values.
    public sealed class ChoreoStepDriver : IAssetDriver
    {
        private string _saved = string.Empty;

        public ChoreoStepDriver(string path)
        {
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            AssetDrafts.Add(this);
        }

        public string Path { get; private set; }
        public string? Error { get; private set; }
        public ChoreoStepAsset Asset { get; private set; } = new();
        public TagDraft Tags { get; }
        public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
        public string Guid => ProjectService.Assets?.GuidOf(Path) ?? string.Empty;
        public bool HasPendingChanges => Error is null && (Asset.ContentJSON() != _saved || Tags.IsDirty);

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
                Asset = ChoreoStepAsset.Read(assets.FullPath(Path));
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = $"This Step asset can't be read: {e.Message}";
                Asset = new ChoreoStepAsset();
            }
            _saved = Asset.ContentJSON();
        }

        public void Reload() => Load();

        public void Restore(string content)
        {
            JsonObject? meta = Asset.Meta;
            Asset = ChoreoStepAsset.Parse(content);
            Asset.Meta = meta;
        }

        string IUndoDraft.UndoName => Name;

        string? IUndoDraft.CaptureUndo() => Error is null ? UndoState.Write(Asset.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state) => Restore(UndoState.Read(state, Tags).ToJsonString());

        public void Revert()
        {
            Tags.Revert();
            Restore(_saved);
        }

        public void Apply()
        {
            Tags.Apply();
            if (Error is not null || ProjectService.Assets is not { } assets || Asset.ContentJSON() == _saved)
                return;
            try
            {
                string full = assets.FullPath(Path);
                if (File.Exists(full))
                    Asset.Meta = ChoreoStepAsset.Read(full).Meta;
                Asset.Write(full);
                assets.RequestBuild(Path);
                _saved = Asset.ContentJSON();
                Debug.Log($"[Choreo] Saved {Path}");
                AssetDrafts.Saved(Path, this);
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Choreo] Could not save {Path}: {e.Message}");
            }
        }

        public bool SaveAs(string path)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            string[] tags = Tags.Get().ToArray();
            ChoreoStepAsset copy = Asset.Clone();
            copy.Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray(tags.Select(t => (JsonNode?)t).ToArray()) };
            try
            {
                copy.Write(assets.FullPath(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Choreo] Could not save {path}: {e.Message}");
                return false;
            }
            assets.RequestBuild(path);
            Tags.Revert();
            Path = path;
            Asset = copy;
            _saved = Asset.ContentJSON();
            Debug.Log($"[Choreo] Saved {path}");
            return true;
        }

        public void Dispose() => AssetDrafts.Remove(this);
    }
}
