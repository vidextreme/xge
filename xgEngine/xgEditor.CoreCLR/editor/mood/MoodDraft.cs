// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The unsaved values of one mood file (.xcl). Every Inspector showing the mood shares it: a zone, a scene and the mood
    // asset itself. It lives as long as the project, so edits stay when the selection changes; Apply writes and rebuilds
    // the file, Revert drops the edits. Without edits it follows the file.
    public sealed class MoodDraft : IUnsavedDraft
    {
        private static readonly Dictionary<string, MoodDraft> _open = new(StringComparer.OrdinalIgnoreCase);
        private static AssetDatabase? _assets;

        private DateTime _stamp;
        private Mood? _live;
        private readonly Dictionary<(string Type, string Setting), float[]> _shown = new();

        private MoodDraft(string guid, string path)
        {
            Guid = guid;
            Path = path;
            Tags = new TagDraft(() => Path);
            Load();
            UnsavedChanges.Add(this);
        }

        // The draft of a mood by asset GUID; null when the project has no such mood.
        public static MoodDraft? Of(string? guid)
        {
            if (string.IsNullOrEmpty(guid) || ProjectService.Assets is not { } assets || assets.PathOf(guid) is not string path || !MoodAsset.IsMood(path))
                return null;
            if (!ReferenceEquals(assets, _assets))
            {
                foreach (MoodDraft old in _open.Values)
                {
                    old.HideLive();
                    UnsavedChanges.Remove(old);
                }
                _open.Clear();
                _assets = assets;
            }
            if (!_open.TryGetValue(guid, out MoodDraft? draft))
                _open[guid] = draft = new MoodDraft(guid, path);
            draft.Path = path;
            if (!draft.HasPendingChanges && draft._stamp != StampOf(assets.FullPath(path)))
            {
                draft.Load();
                UndoDrafts.Settle(draft);
            }
            return draft;
        }

        public static MoodDraft? OfPath(string path) => Of(ProjectService.Assets?.GuidOf(path));

        public string Guid { get; }
        public string Path { get; private set; }
        public MoodAsset Saved { get; private set; } = new();
        public MoodAsset Draft { get; private set; } = new();
        public string? Error { get; private set; }
        // Why the file can't be changed (a DLL kit's), or null.
        public string? ReadOnly => ProjectService.Assets?.WriteBlocked(Path) ?? (EngineAssets.FullPathOf(Path) is not null ? "Built-in moods can't be changed; duplicate it" : null);

        public bool HasPendingChanges => Error is null && (!Draft.SameAs(Saved) || Tags.IsDirty);

        // Unsaved edits to the asset's user tags.
        public TagDraft Tags { get; }

        public void Apply()
        {
            if (Error is not null || ProjectService.Assets is not { } assets)
                return;
            Tags.Apply();
            if (Draft.SameAs(Saved))
                return;
            string full = assets.FullPath(Path);
            MoodAsset written = Draft.Clone();
            try
            {
                if (File.Exists(full))
                    written.Meta = MoodAsset.Read(full).Meta ?? written.Meta;
                written.Write(full);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Debug.LogError($"[Moods] Could not save {Path}: {e.Message}");
                return;
            }
            Saved = written.Clone();
            Draft = written.Clone();
            _stamp = StampOf(full);
            assets.RequestBuild(Path);
            Debug.Log($"[Moods] Saved {Path} ({written.OverrideCount} override(s), visuals {(written.Visuals ? "override" : "none")}, audio {(written.Audio ? "override" : "none")})");
        }

        // Shows unapplied edits in the views. After Apply they stay until play mode starts, so nothing flickers while the
        // file builds; the game only ever sees the files.
        public static void UpdateLive()
        {
            foreach (MoodDraft mood in _open.Values)
            {
                if (PlayMode.IsActive || mood.Error is not null)
                    mood.HideLive();
                else if (mood._live is not null || mood.HasPendingChanges)
                    mood.ShowLive();
            }
        }

        private void ShowLive()
        {
            bool first = _live is null;
            _live ??= Mood.Create();
            Dictionary<(string, string), float[]> wanted = new();
            foreach ((string type, string setting, float[] value) in Draft.ActiveOverrides())
                wanted[(type, setting)] = value;
            foreach ((string Type, string Setting) gone in _shown.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
            {
                _live.Remove(gone.Type, gone.Setting);
                _shown.Remove(gone);
            }
            foreach (((string Type, string Setting) key, float[] value) in wanted)
            {
                if (_shown.TryGetValue(key, out float[]? sent) && sent.AsSpan().SequenceEqual(value))
                    continue;
                float At(int i) => i < value.Length ? value[i] : 0.0f;
                _live.Set(key.Type, key.Setting, new xg.math.Vector4(At(0), At(1), At(2), At(3)));
                _shown[key] = (float[])value.Clone();
            }
            if (first && ResourceID.TryParse(Guid, out ResourceID id))
                Moods.SetDraft(id.File, _live);
        }

        private void HideLive()
        {
            if (_live is null)
                return;
            if (ResourceID.TryParse(Guid, out ResourceID id))
                Moods.SetDraft(id.File, null);
            _live.Dispose();
            _live = null;
            _shown.Clear();
        }

        // Drops every override of a feature type or section.
        public void DropAll(string type)
        {
            if (Draft.Find(type) is { } feature)
                Draft.Features.Remove(feature);
        }

        string IUndoDraft.UndoName => AssetNames.DisplayName(Path);

        string? IUndoDraft.CaptureUndo() => Error is null && ReadOnly is null ? UndoState.Write(Draft.ContentJSON(), Tags) : null;

        void IUndoDraft.RestoreUndo(string state)
        {
            JsonObject? meta = Draft.Meta;
            Draft = MoodAsset.Parse(UndoState.Read(state, Tags).ToJsonString());
            Draft.Meta = meta;
        }

        public void Revert()
        {
            Tags.Revert();
            Draft = Saved.Clone();
        }

        private static DateTime StampOf(string full) => File.GetLastWriteTimeUtc(full);

        private void Load()
        {
            string full = ProjectService.Assets?.FullPath(Path) ?? Path;
            _stamp = StampOf(full);
            try
            {
                Saved = MoodAsset.Read(full);
                Draft = Saved.Clone();
                Error = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {
                Error = e.Message;
            }
        }
    }

    // Hook XG_UI_TEST_MOOD=<mood path>,<step>,...: one step every 40 frames from frame 300, on the mood's shared draft. Steps:
    // set:<type>.<setting>=<x;y;z;w>, drop:<type>.<setting>, dropall:<type>, visuals:none|override, audio:none|override, tab:all|visuals|audio (in Inspectors of a scene or a mood), apply, revert,
    // duplicate:<name> (into the active scene's mood, through the Create dialog), users.
    internal static class MoodTest
    {
        private static readonly string[]? _steps = Environment.GetEnvironmentVariable("XG_UI_TEST_MOOD") is { Length: > 0 } hook ? hook.Split(',') : null;
        private static int _frame;

        // The tab every mood Inspector should change to, once.
        public static MoodPart? Tab { get; set; }

        public static void Update()
        {
            if (_steps is null || (++_frame - 300) % 40 != 0 || _frame < 300 || (_frame - 300) / 40 + 1 >= _steps.Length)
                return;
            string step = _steps[(_frame - 300) / 40 + 1];
            if (MoodDraft.OfPath(_steps[0]) is not { } mood)
            {
                Debug.LogWarning($"[Moods] Test: there is no mood {_steps[0]}");
                return;
            }
            string verb = step.Split(':')[0], rest = step.Length > verb.Length ? step[(verb.Length + 1)..] : string.Empty;
            string name = rest.Split('=')[0];
            string type = name.Contains('.') ? name[..name.LastIndexOf('.')] : name, setting = name[(name.LastIndexOf('.') + 1)..];
            switch (verb)
            {
                case "set":
                    mood.Draft.Set(type, setting, rest[(name.Length + 1)..].Split(';').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray());
                    break;
                case "drop": mood.Draft.Remove(type, setting); break;
                case "dropall": mood.DropAll(rest); break;
                case "visuals": mood.Draft.Visuals = rest != "none"; break;
                case "audio": mood.Draft.Audio = rest != "none"; break;
                case "tab": Tab = Enum.Parse<MoodPart>(rest, true); break;
                case "apply": mood.Apply(); break;
                case "revert": mood.Revert(); break;
                case "duplicate" when SceneManager.Active is { } scene:
                    AssetCreate.MoodFor("Assets", rest, mood.Draft, path => MoodCards.Assign(path, guid => SceneManager.EditSettings(scene, s => s.Mood = guid)));
                    CreateDialog.HookAnswer(true);
                    break;
                case "users": Debug.Log($"[Moods] Test users: {string.Join(", ", AssetUsers.Of(mood.Guid))}"); break;
            }
            Debug.Log($"[Moods] Test {step}: {mood.Draft.OverrideCount} override(s), visuals {mood.Draft.Visuals}, audio {mood.Draft.Audio} ({MoodCards.HeardNow()}), unapplied {mood.HasPendingChanges}, scene mood \"{SceneManager.Active?.Settings.Mood}\"");
        }
    }

    // The files that use a mood: scenes and prefabs as saved, and Project Settings.
    internal static class AssetUsers
    {
        private const long RefreshMilliseconds = 2000;
        private static readonly Dictionary<string, (DateTime Stamp, string Text)> _files = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, (long Read, List<string> Names)> _users = new(StringComparer.OrdinalIgnoreCase);

        public static IReadOnlyList<string> Of(string guid)
        {
            long now = Environment.TickCount64;
            if (_users.TryGetValue(guid, out var known) && now - known.Read < RefreshMilliseconds)
                return known.Names;
            List<string> names = new();
            if (string.Equals(PipelineRuntime.ProjectMood, guid, StringComparison.OrdinalIgnoreCase))
                names.Add("Project Settings");
            if (ProjectService.Assets is { } assets)
                foreach (AssetEntry entry in assets.Index.Entries)
                    if (entry.Kind is AssetKind.Scene or AssetKind.Prefab && TextOf(entry).Contains(guid, StringComparison.OrdinalIgnoreCase))
                        names.Add(AssetNames.DisplayName(entry.RelPath));
            _users[guid] = (now, names);
            return names;
        }

        private static string TextOf(AssetEntry entry)
        {
            if (_files.TryGetValue(entry.FullPath, out var known) && known.Stamp == entry.Modified)
                return known.Text;
            string text = string.Empty;
            try
            {
                text = string.Join(' ', System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(entry.FullPath), "[0-9a-fA-F]{32}").Select(m => m.Value).Distinct());
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return text;
            }
            _files[entry.FullPath] = (entry.Modified, text);
            return text;
        }
    }
}
