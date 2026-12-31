// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The unsaved groups of one Dispatch Graph asset (.xgx), shared by everything that shows it. It lives as long as the
    // project, so edits stay when another graph is opened. The engine gets every edit at once; Save writes the file. Without
    // edits it follows the file.
    public sealed class DispatchGraphDriver : IUnsavedDraft
    {
        private static readonly Dictionary<string, DispatchGraphDriver> _open = new(StringComparer.OrdinalIgnoreCase);
        private static AssetDatabase? _assets;

        private DateTime _stamp;
        private string _savedText = string.Empty;
        private string _draftText = string.Empty;
        private string? _applied;

        private DispatchGraphDriver(string guid, string path)
        {
            Guid = guid;
            Path = path;
            Load();
            UnsavedChanges.Add(this);
        }

        // The draft of a graph by asset GUID; null when the project has no such graph.
        public static DispatchGraphDriver? Of(string? guid)
        {
            if (string.IsNullOrEmpty(guid) || ProjectService.Assets is not { } assets || assets.PathOf(guid) is not string path || !DispatchGraphAsset.IsDispatchGraph(path))
                return null;
            if (!ReferenceEquals(assets, _assets))
            {
                Clear();
                _assets = assets;
            }
            if (!_open.TryGetValue(guid, out DispatchGraphDriver? driver))
                _open[guid] = driver = new DispatchGraphDriver(guid, path);
            driver.Path = path;
            return driver;
        }

        public static DispatchGraphDriver? OfPath(string path) => Of(ProjectService.Assets?.GuidOf(path));

        // Follows files that changed or are gone, and gives the engine what it doesn't have yet.
        internal static void UpdateAll()
        {
            if (_assets is not null && !ReferenceEquals(ProjectService.Assets, _assets))
                Clear();
            foreach (DispatchGraphDriver driver in _open.Values.ToArray())
            {
                if (Of(driver.Guid) is null)
                {
                    driver.Close();
                    _open.Remove(driver.Guid);
                    continue;
                }
                driver.Follow();
                driver.Send();
            }
        }

        private static void Clear()
        {
            foreach (DispatchGraphDriver driver in _open.Values)
                driver.Close();
            _open.Clear();
            _assets = null;
        }

        public string Guid { get; }
        public string Path { get; private set; }
        public string Name => AssetNames.DisplayName(Path);
        public DispatchGraphAsset Asset { get; private set; } = new();
        public DispatchProjectSettings Draft => Asset.Groups;
        public bool HasPendingChanges => _draftText != _savedText;
        // Why the file can't be read, or why the engine can't use its groups; null when all is well.
        public string? Error => Unreadable is { } error ? $"{Path} can't be read, so it's left as it is: {error}" : Refused;
        public string? Unreadable { get; private set; }
        public string? Refused { get; private set; }
        // Why the file can't be changed (a DLL kit's), or null.
        public string? ReadOnly => ProjectService.Assets?.WriteBlocked(Path);
        public bool CanEdit => Unreadable is null && ReadOnly is null;
        public bool InUse => ResourceID.TryParse(Guid, out ResourceID id) && DispatchGraph.InUse.Graph.Equals(id.File);

        // After any edit of Draft: the engine gets it.
        public void Changed()
        {
            _draftText = Asset.ContentJSON();
            Send();
        }

        void IUnsavedDraft.Apply()
        {
            if (Save() is { } error)
                Debug.LogWarning($"[DispatchGraph] Not saved: {error}");
        }

        public string? Save()
        {
            if (ProjectService.Assets is not { } assets)
                return "No project is open";
            if (Unreadable is not null)
                return Error;
            if (ReadOnly is { } reason)
                return reason;
            if (!HasPendingChanges)
                return null;
            string full = assets.FullPath(Path);
            try
            {
                if (File.Exists(full))
                    Asset.Meta = DispatchGraphAsset.Read(full).Meta ?? Asset.Meta;
                Asset.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                return e.Message;
            }
            _stamp = StampOf(full);
            _savedText = _draftText = Asset.ContentJSON();
            UndoDrafts.Settle(this);
            assets.RequestBuild(Path);
            Debug.Log($"[DispatchGraph] Saved {Path} ({Draft.Groups.Count} groups)");
            return null;
        }

        public void Revert() => Load();

        private void Follow()
        {
            string full = ProjectService.Assets!.FullPath(Path);
            DateTime stamp = StampOf(full);
            if (stamp == _stamp)
                return;
            if (HasPendingChanges)
            {
                _stamp = stamp;
                Debug.LogWarning($"[DispatchGraph] {Path} changed on disk; your unsaved edits are kept");
                return;
            }
            Load();
            UndoDrafts.Settle(this);
        }

        private void Load()
        {
            string full = ProjectService.Assets?.FullPath(Path) ?? Path;
            _stamp = StampOf(full);
            try
            {
                Asset = DispatchGraphAsset.Read(full);
                Unreadable = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Unreadable = e.Message;
                Debug.LogError($"[DispatchGraph] {Path} can't be read: {e.Message}");
            }
            _savedText = _draftText = Asset.ContentJSON();
            Send();
        }

        // Not for a group that only moved in the panel. A graph the engine refuses leaves every function in Default.
        private void Send()
        {
            if (Unreadable is not null || !ResourceID.TryParse(Guid, out ResourceID id))
                return;
            string now = Name + Draft.ToConfigTable().ToJsonString();
            if (now == _applied)
                return;
            _applied = now;
            string? was = Refused;
            Refused = Draft.Problem();
            if (!DispatchGraph.SetDraft(id.File, Name, Refused is null ? Draft.ToEngine() : new List<DispatchGroupSetting>(), out string error))
                Refused ??= error;
            if (Refused is not null && Refused != was)
                Debug.LogError($"[DispatchGraph] {Name} can't be used, so every function runs in Default with it: {Refused}");
        }

        private void Close()
        {
            UnsavedChanges.Remove(this);
            if (ResourceID.TryParse(Guid, out ResourceID id))
                DispatchGraph.DropDraft(id.File);
        }

        string IUndoDraft.UndoName => Name;
        string IUndoDraft.UndoKind => "Dispatch";

        string? IUndoDraft.CaptureUndo() => CanEdit ? _draftText : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            Asset.Groups = DispatchProjectSettings.FromJSON(JsonNode.Parse(state)!.AsObject());
            Changed();
        }

        string? IUndoDraft.DescribeUndo(string before, string after)
        {
            DispatchProjectSettings was = DispatchProjectSettings.FromJSON(JsonNode.Parse(before)!.AsObject()), now = DispatchProjectSettings.FromJSON(JsonNode.Parse(after)!.AsObject());
            string[] added = now.Groups.Select(g => g.Name).Except(was.Groups.Select(g => g.Name)).ToArray();
            string[] removed = was.Groups.Select(g => g.Name).Except(now.Groups.Select(g => g.Name)).ToArray();
            if (added.Length == 1 && removed.Length == 1)
                return $"Rename Group {removed[0]} to {added[0]}";
            if (added.Length + removed.Length > 0)
                return added.Length == 1 && removed.Length == 0 ? $"Add Group {added[0]}" : removed.Length == 1 && added.Length == 0 ? $"Remove Group {removed[0]}" : null;
            List<string> moved = new();
            foreach (DispatchProjectGroup group in now.Groups)
            {
                DispatchProjectGroup old = was.Find(group.Name)!;
                if (group.Flow != old.Flow)
                    return $"Move {group.Name} to {DispatchProjectSettings.Label(group.Flow)}";
                if (group.Parallel != old.Parallel)
                    return $"{(group.Parallel ? "Set" : "Clear")} Parallel of {group.Name}";
                if (group.Enabled != old.Enabled)
                    return $"Turn {group.Name} {(group.Enabled ? "On" : "Off")}";
                if (group.After.Except(old.After).FirstOrDefault() is { } linked)
                    return $"Link {linked} to {group.Name}";
                if (old.After.Except(group.After).FirstOrDefault() is { } cut)
                    return $"Remove Link {cut} to {group.Name}";
                if (group.Icon != old.Icon)
                    return $"Change Icon of {group.Name}";
                if (group.X != old.X || group.Y != old.Y)
                    moved.Add(group.Name);
            }
            return moved.Count switch { 0 => null, 1 => $"Move {moved[0]}", _ => "Move Groups" };
        }

        private static DateTime StampOf(string path) => File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
    }

    // The project's default Dispatch Graph (ProjectSettings/Dispatch.json) and the scenes' own ones.
    public static class DispatchGraphs
    {
        private const long CheckMilliseconds = 500;

        private static string _file = string.Empty;
        private static DateTime _stamp;
        private static long _lastCheck;
        private static DispatchSceneGraph[] _sent = Array.Empty<DispatchSceneGraph>();
        private static readonly Dictionary<string, (DateTime Modified, string[] Groups)> _groupsOf = new(StringComparer.OrdinalIgnoreCase);

        // The default graph by asset GUID (empty: none).
        public static string Default { get; private set; } = string.Empty;

        // The graph the engine runs now by asset GUID (empty: none).
        public static string InUse => DispatchGraph.InUse.Graph is { IsZero: false } graph ? graph.ToString() : string.Empty;

        // Who asked for the graph in use: "Project Default" or a scene's name.
        public static string InUseBy => DispatchGraph.InUse.Scene is uint id and not 0 ? SceneNamed(id)?.Name ?? "a scene loaded by a game script" : "Project Default";

        // Whether another graph of the project has this group, as saved.
        public static bool InOtherGraph(string group, string? path)
        {
            if (ProjectService.Assets is not { } assets)
                return false;
            foreach (AssetEntry entry in assets.Index.Entries)
            {
                if (entry.Kind != AssetKind.DispatchGraph || entry.RelPath.Equals(path, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!_groupsOf.TryGetValue(entry.FullPath, out (DateTime Modified, string[] Groups) known) || known.Modified != entry.Modified)
                    _groupsOf[entry.FullPath] = known = (entry.Modified, SavedGroups(entry.FullPath));
                if (known.Groups.Contains(group))
                    return true;
            }
            return false;
        }

        private static string[] SavedGroups(string path)
        {
            try
            {
                return DispatchGraphAsset.Read(path).Groups.Groups.Select(g => g.Name).ToArray();
            }
            catch (Exception)
            {
                return Array.Empty<string>();
            }
        }

        public static void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string path = DispatchProjectSettings.PathIn(assets.Index.ProjectRoot);
            long now = Environment.TickCount64;
            if (path == _file && now - _lastCheck < CheckMilliseconds)
                return;
            _lastCheck = now;
            DateTime stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
            if (path != _file || stamp != _stamp)
            {
                (_file, _stamp) = (path, stamp);
                Read();
            }
            DispatchGraphDriver.Of(InUse);
            DispatchGraphDriver.UpdateAll();
        }

        // Writes the project's default graph at once, as an undo step.
        public static void SetDefault(string guid)
        {
            if (ProjectService.Assets is not { } assets || guid == Default)
                return;
            string path = DispatchProjectSettings.PathIn(assets.Index.ProjectRoot);
            SettingsFile file = new(path);
            if (file.Error is { } error)
            {
                Debug.LogError($"[DispatchGraph] Dispatch.json can't be read, so it's left as it is: {error}");
                return;
            }
            string label = guid.Length > 0 ? $"Set Default Dispatch Graph to {AssetBrowser.NameOf(guid)}" : "Clear Default Dispatch Graph";
            AssetUndo.File(label, path, () =>
            {
                if (guid.Length > 0)
                    file.Set(DispatchProjectSettings.GraphKey, guid);
                else
                    file.Draft.Remove(DispatchProjectSettings.GraphKey);
                file.Apply();
            }, Read);
            Read();
        }

        // The graph a scene's settings end up with: its own, or the project's in brackets.
        public static string NoneLabel => Default.Length > 0 ? $"None ({AssetBrowser.NameOf(Default)})" : "None";

        // Why the scene's own graph isn't in use, or null.
        public static string? WaitingReason(EditorScene scene)
        {
            DispatchGraphUse use = DispatchGraph.InUse;
            if (scene.Settings.DispatchGraph.Length == 0 || use.Scene == scene.Id)
                return null;
            if (SceneNamed(use.Scene) is not { } used)
                return use.Scene != 0 ? "a scene loaded by a game script decides" : null;
            if (scene.Settings.Behavior == SceneBehavior.RetainCurrent)
                return $"{used.Name} decides, and this scene is set to Retain Current";
            return used.Settings.Priority > scene.Settings.Priority ? $"{used.Name} has a higher Priority" : $"{used.Name} was loaded later";
        }

        internal static void SendScenes(IReadOnlyList<EditorScene> scenes)
        {
            DispatchSceneGraph[] graphs = scenes.Where(s => s.Settings.DispatchGraph.Length > 0).Select(s =>
            {
                DispatchSceneGraph graph = s.Settings.ToRuntimeGraph();
                graph.Scene = s.Id;
                return graph;
            }).ToArray();
            if (System.Runtime.InteropServices.MemoryMarshal.AsBytes(graphs.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(_sent.AsSpan())))
                return;
            _sent = graphs;
            foreach (EditorScene scene in scenes)
                DispatchGraphDriver.Of(scene.Settings.DispatchGraph);
            DispatchGraph.SetScenes(graphs);
        }

        private static EditorScene? SceneNamed(uint id) => id == 0 ? null : SceneManager.Scenes.FirstOrDefault(s => s.Id == id);

        private static void Read()
        {
            SettingsFile file = new(_file);
            if (file.Error is { } error)
                Debug.LogError($"[DispatchGraph] Dispatch.json can't be read: {error}");
            string guid = file.GetString(DispatchProjectSettings.GraphKey);
            Default = AssetMeta.IsValidGuid(guid) ? guid : string.Empty;
            DispatchGraphDriver.Of(Default);
            DispatchGraph.SetProjectGraph(ResourceID.TryParse(Default, out ResourceID id) ? id.File : default);
        }
    }
}
