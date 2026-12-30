// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The project's Dispatch Graph being edited (ProjectSettings/Dispatch.json). The engine runs every edit at once; Save
    // writes the file.
    public sealed class DispatchGraphDriver : IUndoDraft
    {
        private SettingsFile? _file;
        private string _savedText = string.Empty;
        private string _draftText = string.Empty;
        private string? _applied;
        private DateTime _stamp;
        private long _lastCheck;

        private DispatchGraphDriver() => UndoDrafts.Add(this);

        public static DispatchGraphDriver Shared { get; } = new();

        public DispatchProjectSettings Draft { get; private set; } = new();
        public bool HasPendingChanges => _draftText != _savedText;
        // Why the file can't be read, or why the engine doesn't use its groups; null when all is well.
        public string? Error => _file?.Error is { } error ? $"Dispatch.json can't be read, so it's left as it is: {error}" : Refused;
        public string? Refused { get; private set; }

        public void Update()
        {
            if (ProjectService.Assets is not { } assets)
                return;
            string path = DispatchProjectSettings.PathIn(assets.Index.ProjectRoot);
            long now = Environment.TickCount64;
            bool opened = _file?.Path == path;
            if (opened && now - _lastCheck < 1000)
                return;
            _lastCheck = now;
            DateTime stamp = StampOf(path);
            if (opened && stamp == _stamp)
                return;
            _stamp = stamp;
            if (opened && HasPendingChanges)
            {
                Debug.LogWarning("[DispatchGraph] Dispatch.json changed on disk; your unsaved edits are kept");
                return;
            }
            _file = new SettingsFile(path);
            Load();
            UndoDrafts.Settle(this);
            if (_file.Error is { } error)
                Debug.LogError($"[DispatchGraph] Dispatch.json can't be read: {error}");
            else if (_file.Exists)
                Debug.Log($"[DispatchGraph] {Draft.Groups.Count} groups");
        }

        // After any edit of Draft: the engine gets it.
        public void Changed()
        {
            _draftText = TextOf(Draft);
            Apply();
        }

        public string? Save()
        {
            if (_file is null)
                return "No project is open";
            if (_file.Error is { } error)
                return $"Dispatch.json can't be read, so it's left as it is: {error}";
            Draft.WriteTo(_file.Draft);
            if (!_file.Apply())
                return _file.Error ?? "Dispatch.json can't be written";
            _stamp = StampOf(_file.Path);
            _savedText = _draftText = TextOf(Draft);
            UndoDrafts.Settle(this);
            DispatchProjectSettings.Active = DispatchProjectSettings.FromJSON(_file.Draft);
            Debug.Log($"[DispatchGraph] Saved {Draft.Groups.Count} groups");
            return null;
        }

        public void Revert()
        {
            if (_file is null)
                return;
            _file.Reload();
            _stamp = StampOf(_file.Path);
            Load();
        }

        private void Load()
        {
            Draft = DispatchProjectSettings.FromJSON(_file!.Draft);
            DispatchProjectSettings.Active = DispatchProjectSettings.FromJSON(_file.Draft);
            _savedText = _draftText = TextOf(Draft);
            Apply();
        }

        // Not for a group that only moved in the panel. A graph the engine refuses leaves every function in Default.
        private void Apply()
        {
            string now = Draft.ToConfigTable().ToJsonString();
            if (now == _applied)
                return;
            _applied = now;
            string? was = Refused;
            Refused = Draft.Problem();
            string error = string.Empty;
            if (Refused is null && !DispatchGraph.SetGroups(Draft.ToEngine(), out error))
                Refused = error;
            if (Refused is null)
                return;
            DispatchGraph.SetGroups(Array.Empty<DispatchGroupSetting>(), out _);
            if (Refused != was)
                Debug.LogError($"[DispatchGraph] The groups aren't used, and every function runs in Default: {Refused}");
        }

        string IUndoDraft.UndoName => "Dispatch Graph";
        string IUndoDraft.UndoKind => "Dispatch";

        string? IUndoDraft.CaptureUndo() => _file is null || _file.Error is not null ? null : TextOf(Draft);

        void IUndoDraft.RestoreUndo(string state)
        {
            Draft = DispatchProjectSettings.FromJSON(JsonNode.Parse(state)!.AsObject());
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

        private static string TextOf(DispatchProjectSettings settings)
        {
            JsonObject root = new();
            settings.WriteTo(root);
            return root.ToJsonString();
        }
    }
}
