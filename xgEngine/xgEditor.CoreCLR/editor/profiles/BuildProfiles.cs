// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The open project's build profiles, and what follows from the active one: the player's settings and the defines the
    // editor compiles the scripts with.
    public static class BuildProfiles
    {
        private const long RefreshMilliseconds = 1000;

        private static BuildProfileStore? _store;
        private static string _root = string.Empty;
        private static string? _defines;
        private static long _refreshed;
        private static readonly Dictionary<string, List<BuildRecord>> _histories = new();

        private static BuildProfileStore? _undoStore;
        private static readonly Dictionary<string, ProfileUndo> _undo = new(StringComparer.OrdinalIgnoreCase);
        private static ChoicesUndo? _choices;

        // The undo of one profile's unsaved settings.
        private sealed class ProfileUndo(BuildProfileStore store, string guid) : IUndoDraft
        {
            private BuildProfileStore.Entry? Entry => store.Entries.FirstOrDefault(e => string.Equals(e.Profile.Guid, guid, StringComparison.OrdinalIgnoreCase));

            public string UndoName => Entry?.Profile.Name ?? guid;
            public string UndoKind => "Build Profile";
            public string? CaptureUndo() => Entry?.Profile.ToJSON();

            public void RestoreUndo(string state)
            {
                if (Entry is { } entry)
                    store.Restore(entry, state);
            }
        }

        // The undo of the active profile, the checked ones and the folders.
        private sealed class ChoicesUndo(BuildProfileStore store) : IUndoDraft
        {
            public string UndoName => "Build Profiles";
            public string UndoKind => "Build";
            public string? CaptureUndo() => store.UserState;

            public void RestoreUndo(string state)
            {
                store.RestoreUser(state);
                _refreshed = 0;
            }

            public string? DescribeUndo(string before, string after)
            {
                JsonObject was = JsonNode.Parse(before)!.AsObject(), now = JsonNode.Parse(after)!.AsObject();
                return !JsonNode.DeepEquals(was["active"], now["active"]) ? $"Set {store.Active.Profile.Name} Active"
                    : !JsonNode.DeepEquals(was["folders"], now["folders"]) ? "Set Build Folder"
                    : "Choose Batch Build Profiles";
            }
        }

        private static void TrackUndo(BuildProfileStore store)
        {
            if (_undoStore != store)
            {
                foreach (ProfileUndo undo in _undo.Values)
                    UndoDrafts.Remove(undo);
                _undo.Clear();
                if (_choices is not null)
                    UndoDrafts.Remove(_choices);
                UndoDrafts.Add(_choices = new ChoicesUndo(store));
                _undoStore = store;
            }
            foreach (BuildProfileStore.Entry entry in store.Entries)
                if (!_undo.ContainsKey(entry.Profile.Guid))
                    UndoDrafts.Add(_undo[entry.Profile.Guid] = new ProfileUndo(store, entry.Profile.Guid));
            if (_undo.Count == store.Entries.Count)
                return;
            foreach (string gone in _undo.Keys.Except(store.Entries.Select(e => e.Profile.Guid), StringComparer.OrdinalIgnoreCase).ToList())
            {
                UndoDrafts.Remove(_undo[gone]);
                _undo.Remove(gone);
            }
        }

        private static void SettleUndo()
        {
            foreach (ProfileUndo undo in _undo.Values)
                UndoDrafts.Settle(undo);
        }

        // Adds a profile as an undo entry.
        public static BuildProfileStore.Entry Add(BuildProfileStore store, BuildProfile profile)
        {
            using IDisposable? group = AssetUndo.Group($"Add Build Profile {profile.Name}");
            BuildProfileStore.Entry entry = store.Add(profile);
            string text = profile.ToJSON(), name = profile.Name;
            AssetUndo.Record($"Add Build Profile {name}", $"Build Profile: {name}", () => TakeOut(store, profile.Guid, text), () => PutIn(store, name, text, text));
            return entry;
        }

        public static void Rename(BuildProfileStore store, BuildProfileStore.Entry entry, string name)
        {
            string before = entry.Profile.Name, guid = entry.Profile.Guid;
            using IDisposable? group = AssetUndo.Group($"Rename {before} to {name}");
            store.Rename(entry, name);
            AssetUndo.Record($"Rename {before} to {name}", $"Build Profile: {name}", () => store.Rename(Known(store, guid), before), () => store.Rename(Known(store, guid), name));
        }

        public static void Remove(BuildProfileStore store, BuildProfileStore.Entry entry)
        {
            string saved = entry.Saved.ToJSON(), text = entry.Profile.ToJSON(), name = entry.Profile.Name, guid = entry.Profile.Guid;
            using IDisposable? group = AssetUndo.Group($"Remove Build Profile {name}");
            if (store.Remove(entry))
                AssetUndo.Record($"Remove Build Profile {name}", $"Build Profile: {name}", () => PutIn(store, name, saved, text), () => TakeOut(store, guid, saved));
        }

        private static BuildProfileStore.Entry Known(BuildProfileStore store, string guid) =>
            store.Entries.FirstOrDefault(e => string.Equals(e.Profile.Guid, guid, StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidOperationException("the build profile is gone");

        private static void TakeOut(BuildProfileStore store, string guid, string saved)
        {
            BuildProfileStore.Entry entry = Known(store, guid);
            if (entry.Saved.ToJSON() != saved)
                throw new InvalidOperationException($"{entry.Profile.Name} was saved with other settings since, so it stays");
            if (BuildProfileCommands.IsBuilding(entry.Profile) || !store.Remove(entry))
                throw new InvalidOperationException($"{entry.Profile.Name} can't be removed now");
        }

        private static void PutIn(BuildProfileStore store, string name, string saved, string text)
        {
            if (store.NameProblem(name) is { } problem)
                throw new InvalidOperationException(problem);
            string choices = store.UserState;
            store.Restore(store.Add(BuildProfile.Parse(name, saved)), text);
            store.RestoreUser(choices);
        }

        public static BuildProfileStore? Current => ProjectService.Current is { } project ? For(project) : null;

        // Null without a project.
        public static BuildProfileStore.Entry? Active => Current?.Active;

        // The profile's file, for display.
        public static string DisplayPath(BuildProfile profile) => $"ProjectSettings/BuildProfiles/{profile.Name}{BuildProfile.Extension}";

        public static BuildProfileStore For(ProjectInfo project)
        {
            if (_store is null || _root != project.Root)
            {
                _root = project.Root;
                _store = new BuildProfileStore(project.Root, BuildProfile.CurrentSystem,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "XGE Games", project.Name));
                _histories.Clear();
                ReportErrors();
            }
            return _store;
        }

        // The defines the generated script projects have: the active profile's, as it was saved.
        internal static string EditorDefines(ProjectInfo project) => DefinesOf(For(project).Active.Saved);

        // Called when the scripts are about to be built, or are known to be current, with the project files as they are now.
        internal static void KeepDefines(ProjectInfo project) => _defines = EditorDefines(project);

        internal static string DefinesOf(BuildProfile profile) => string.Join(';', profile.ScriptDefines);

        // Per frame (main thread): follows files changed outside the editor, and builds the scripts again when the active
        // profile's defines are other than the ones they were built with.
        public static void Update()
        {
            if (ProjectService.Current is not { } project)
                return;
            TrackUndo(For(project));
            if (Environment.TickCount64 - _refreshed < RefreshMilliseconds)
                return;
            _refreshed = Environment.TickCount64;
            BuildProfileStore store = For(project);
            if (store.Refresh())
            {
                ReportErrors();
                SettleUndo();
            }
            if (_defines is null || _defines == DefinesOf(store.Active.Saved) || ProjectService.IsBuilding || GameBuilder.IsBuilding)
                return;
            if (ScriptRuntime.ProjectAutoBuild)
                _ = ProjectService.BuildScripts();
            else
            {
                ProjectFiles.Generate(project);
                KeepDefines(project);
            }
        }

        public static void SetActive(BuildProfileStore.Entry entry) => Try("choose the active profile", () =>
        {
            Current?.SetActive(entry);
            _refreshed = 0;
            Debug.Log($"[Game] Active build profile: {entry.Profile.Name}");
        });

        public static bool Save(BuildProfileStore.Entry entry) => Try($"save {entry.Profile.Name}", () =>
        {
            Current?.Save(entry);
            _refreshed = 0;
            Debug.Log($"[Game] Saved {DisplayPath(entry.Profile)}");
        });

        // Saves one change and leaves the profile's other edits unsaved.
        internal static bool SaveChange(BuildProfileStore.Entry entry, Action<BuildProfile> change) => Try($"save {entry.Profile.Name}", () =>
        {
            Current?.SaveChange(entry, change);
            SettleUndo();
            _refreshed = 0;
            Debug.Log($"[Game] Saved {DisplayPath(entry.Profile)}");
        });

        // Runs a change to the files; a failure is reported and returned as false.
        public static bool Try(string what, Action change)
        {
            try
            {
                change();
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Debug.LogError($"[Game] Could not {what}: {e.Message}");
                return false;
            }
        }

        // The render scale a game built with the profile starts with; 0 leaves it to the renderer.
        internal static float RenderScale(BuildProfile profile) =>
            profile.OwnText(BuildProfile.ResolutionKey) is { } own ? PipelineRuntime.ParseResolution(own) : PipelineRuntime.ProjectRenderScale;

        // The renderer module of the profile's games. Automatic is none when the editor has none.
        internal static string RendererOf(BuildProfile profile) =>
            profile.Renderer == BuildProfile.AutomaticRenderer && PlayerData.Renderer.Length == 0 ? string.Empty : profile.RendererModule;

        // ------------------------------------------------------------
        // Builds
        // ------------------------------------------------------------

        // Newest first. Read once; a finished build adds to it.
        public static IReadOnlyList<BuildRecord> HistoryOf(BuildProfile profile)
        {
            if (ProjectService.Current is not { } project)
                return Array.Empty<BuildRecord>();
            For(project);
            if (!_histories.TryGetValue(profile.Guid, out List<BuildRecord>? builds))
                _histories[profile.Guid] = builds = BuildHistory.Load(BuildHistory.PathOf(project.LibraryPath, profile.Guid));
            return builds;
        }

        internal static void AddRecord(ProjectInfo project, BuildProfile profile, BuildRecord record)
        {
            Try("record the build", () => BuildHistory.Add(BuildHistory.PathOf(project.LibraryPath, profile.Guid), record));
            _histories.Remove(profile.Guid);
        }

        private static void ReportErrors()
        {
            foreach (string error in _store!.Errors)
                Debug.LogError($"[Game] A build profile can't be read and is left as it is: {error}");
        }
    }
}
