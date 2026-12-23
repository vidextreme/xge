// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;

namespace xgEditor.CoreCLR
{
    internal enum BatchState
    {
        Queued,
        Building,
        Built,
        Failed,
        Canceled,
    }

    // Two builds that would write each other's folder. Entry is the one to change.
    internal sealed record FolderClash(string Text, BuildProfileStore.Entry Entry);

    // One profile of a batch, a copy with the settings it had at the start. Plan is null when its checks failed.
    internal sealed class BatchItem
    {
        public required BuildProfile Profile { get; init; }
        public required GameBuildReport Report { get; init; }
        public required GameBuildPlan? Plan { get; init; }
        public BatchState State { get; set; }
    }

    // Batch Build: builds the checked profiles for this system, or the selected ones, side by side. Every plan is made before the first build starts,
    // since making one can write the data that builds copy. A build that can't start, fails or is canceled doesn't stop the
    // others.
    internal static class BuildBatch
    {
        private static readonly List<BatchItem> _items = new();
        private static bool _canceled;

        // Compiling to native code takes several threads and a lot of memory.
        public static int AtOnce => Math.Clamp(Environment.ProcessorCount / 4, 1, 4);
        // Empty when none runs.
        public static IReadOnlyList<BatchItem> Items => _items;
        public static bool IsRunning => _items.Count > 0;
        // "1 of 3"
        public static string Done => $"{_items.Count(i => i.State > BatchState.Building)} of {_items.Count}";

        public static bool IsWaiting(BuildProfile profile) => _items.Any(i => i.State == BatchState.Queued && i.Profile.Guid == profile.Guid);

        // The checked profiles that can be built here.
        public static List<BuildProfileStore.Entry> Checked(BuildProfileStore store) =>
            store.Entries.Where(e => e.Profile.System == BuildProfile.CurrentSystem && store.IsChecked(e)).ToList();

        // Why it can't start, or null.
        public static string? Problem(BuildProfileStore store, IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            if (GameBuilder.IsBuilding)
                return $"{GameBuilder.BuildingNames} is being built";
            if (entries.Count == 0)
                return "Check the profiles to build";
            if (ProjectService.IsBuilding)
                return "The scripts are being built";
            return Clashes(store, entries).FirstOrDefault()?.Text;
        }

        // The profiles that build into the same folder, or into one inside another's.
        public static List<FolderClash> Clashes(BuildProfileStore store, IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            List<FolderClash> clashes = new();
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            List<(string Folder, List<BuildProfileStore.Entry> Entries)> folders = entries.Where(e => store.FolderOf(e).Trim().Length > 0)
                .GroupBy(e => FullFolder(store.FolderOf(e)), StringComparer.FromComparison(comparison)).Select(g => (g.Key, g.ToList())).ToList();
            foreach ((string _, List<BuildProfileStore.Entry> same) in folders.Where(f => f.Entries.Count > 1))
                clashes.Add(new FolderClash($"{string.Join(", ", same.SkipLast(1).Select(e => e.Profile.Name))} and {same[^1].Profile.Name} build into the same folder", same[^1]));
            foreach ((string folder, List<BuildProfileStore.Entry> inner) in folders)
                foreach ((string other, List<BuildProfileStore.Entry> outer) in folders)
                    if (folder != other && folder.StartsWith(other, comparison))
                        clashes.Add(new FolderClash($"{inner[0].Profile.Name} builds into a folder inside {outer[0].Profile.Name}'s", inner[0]));
            return clashes;
        }

        public static void Start()
        {
            if (BuildProfiles.Current is { } store)
                Start(Checked(store));
        }

        public static void Start(IReadOnlyList<BuildProfileStore.Entry> entries)
        {
            if (ProjectService.Current is not { } project || BuildProfiles.Current is not { } store || IsRunning)
                return;
            if (Problem(store, entries) is { } problem)
            {
                Debug.LogWarning($"[Game] Batch Build: {problem}");
                return;
            }
            if (entries.Any(e => e.HasChanges && !BuildProfiles.Save(e)))
                return;
            Debug.Log($"[Game] Batch Build: {string.Join(", ", entries.Select(e => e.Profile.Name))}, up to {AtOnce} at once");
            _canceled = false;
            foreach (BuildProfileStore.Entry entry in entries)
            {
                BuildProfile profile = entry.Profile.Clone();
                GameBuildReport report = new(profile.Name);
                GameBuildPlan? plan = GameBuildPlan.Create(project, profile, store.FolderOf(entry), report);
                _items.Add(new BatchItem { Profile = profile, Report = report, Plan = plan, State = plan is null ? BatchState.Failed : BatchState.Queued });
            }
            Next();
        }

        // Stops every build of the batch.
        public static void Cancel()
        {
            _canceled = IsRunning;
            foreach (BatchItem item in _items.Where(i => i.State == BatchState.Queued))
                item.State = BatchState.Canceled;
            GameBuilder.CancelAll();
            Next();
        }

        // Stops the build of one profile, running or queued.
        public static void Cancel(BuildProfile profile)
        {
            if (GameBuilder.BuildOf(profile) is { } build)
                build.Cancel();
            else if (_items.Find(i => i.State == BatchState.Queued && i.Profile.Guid == profile.Guid) is { } item)
            {
                item.State = BatchState.Canceled;
                Next();
            }
        }

        // Starts what there is room for, and ends the batch when nothing is left.
        private static void Next()
        {
            foreach (BatchItem item in _items.Where(i => i.State == BatchState.Queued).Take(Math.Max(AtOnce - GameBuilder.Builds.Count, 0)))
            {
                item.State = BatchState.Building;
                GameBuilder.Start(item.Plan!, item.Report, record => Finished(item, record));
            }
            if (!IsRunning || _items.Any(i => i.State <= BatchState.Building))
                return;
            List<string> others = _items.Where(i => i.State != BatchState.Built).Select(i => i.Profile.Name).ToList();
            string result = $"[Game] Batch Build{(_canceled ? " canceled" : string.Empty)}: {_items.Count - others.Count} of {_items.Count} built";
            _items.Clear();
            if (others.Count > 0)
                Debug.LogWarning($"{result}. Not built: {string.Join(", ", others)}");
            else
                Debug.LogSuccess(result);
        }

        private static void Finished(BatchItem item, BuildRecord? record)
        {
            item.State = record is null ? BatchState.Canceled : record.Built ? BatchState.Built : BatchState.Failed;
            if (record is { Built: true } && item.Profile.ShowFolder)
                FileManager.OpenFolder(record.Folder);
            Next();
            if (record is not null && !IsRunning)
                BuildProfilesPanel.OnBuilt(item.Profile.Guid);
        }

        // With a separator at the end, so one folder starts with another only when it is inside it.
        private static string FullFolder(string folder)
        {
            try
            {
                return Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder, ProjectService.Current!.Root)) + Path.DirectorySeparatorChar;
            }
            catch (ArgumentException)
            {
                return folder;
            }
        }
    }
}
