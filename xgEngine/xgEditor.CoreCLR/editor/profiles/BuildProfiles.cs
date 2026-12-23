// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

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
            if (ProjectService.Current is not { } project || Environment.TickCount64 - _refreshed < RefreshMilliseconds)
                return;
            _refreshed = Environment.TickCount64;
            BuildProfileStore store = For(project);
            if (store.Refresh())
                ReportErrors();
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
