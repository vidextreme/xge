// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;
using xg.editor;
using xg.imui;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // What a running build does, in order.
    public enum GameBuildStep
    {
        Scripts,
        Engine,
        Textures,
        Data,
        Settings,
        Finish,
    }

    // Builds the open project with a build profile into a folder that runs without .NET and without the editor: GameBuildPlan
    // checks the project, GameScriptPublisher compiles the scripts and GamePackager writes the folder. Builds into different
    // folders can run side by side (BuildBatch), when their plans were all made before the first one started.
    // NativeAOT builds only for the system it runs on. Started by the Build Profiles panel, the File menu and
    // xge --build-game [folder] [--build-profile <name>].
    public static class GameBuilder
    {
        // Frames to let the editor settle before a --build-game build.
        private const int SettleFrames = 30;
        private const int ShutdownMilliseconds = 5000;

        public static readonly string[] StepLabels = { "Compiling the scripts", "Copying the engine", "Building the textures", "Copying the data", "Writing settings and licences", "Finishing" };

        private static readonly List<GameBuild> _builds = new();
        private static bool? _request;
        private static int _frames;

        // Main thread.
        internal static IReadOnlyList<GameBuild> Builds => _builds;
        public static bool IsBuilding => _builds.Count > 0;
        public static string BuildingNames => string.Join(", ", _builds.Select(b => b.Name));
        public static string Platform => $"{BuildProfile.SystemName(BuildProfile.CurrentSystem)} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";

        internal static GameBuild? BuildOf(BuildProfile profile) => _builds.Find(b => b.Plan.Profile.Guid == profile.Guid);

        public static void CancelAll()
        {
            foreach (GameBuild build in _builds)
                build.Cancel();
        }

        // Stops the running builds with the editor.
        public static void Shutdown()
        {
            CancelAll();
            Task.WaitAll(_builds.Select(b => b.Worker).OfType<Task>().ToArray(), ShutdownMilliseconds);
        }

        // The program a game starts with.
        public static string ProgramOf(string folder) => Path.Combine(folder, ProjectService.Current?.Name + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));

        // Starts a built game, with a console window of its own when it has one.
        public static void Run(string folder)
        {
            string file = ProgramOf(folder);
            try
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = OperatingSystem.IsWindows(), WorkingDirectory = folder })?.Dispose();
                Debug.Log($"[Game] Started {file}");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Debug.LogError($"[Game] Could not start {file}: {e.Message}");
            }
        }

        // Per frame (main thread): shows the progress, and runs the --build-game request once the project is open and its
        // assets are built. Then it quits with 0, or 1 when it failed.
        public static void Update()
        {
            foreach (GameBuild build in _builds)
                if (build.Task.State != BackgroundTaskState.Canceling)
                    build.Task.Report(build.Progress, build.StepLabel);
            _request ??= ScriptRuntime.BuildGame;
            if (_request == false || ++_frames < SettleFrames || ProjectService.IsBuilding || ProjectService.Assets is { PendingBuilds: > 0 })
                return;
            _request = false;
            if (!StartRequest())
                ScriptRuntime.RequestQuit(1);
        }

        private static bool StartRequest()
        {
            if (BuildProfiles.Current is not { } store)
            {
                Debug.LogError("[Game] No project is open (xge --project <folder> --build-game)");
                return false;
            }
            string name = ScriptRuntime.BuildProfile;
            BuildProfileStore.Entry? entry = name.Length > 0 ? store.Find(name) : store.Active;
            if (entry is null)
            {
                Debug.LogError($"[Game] There is no build profile {name}. The project has: {string.Join(", ", store.Entries.Select(e => e.Profile.Name))}");
                return false;
            }
            string folder = ScriptRuntime.BuildGamePath;
            return Start(entry.Profile, folder.Length > 0 ? folder : store.FolderOf(entry), record => ScriptRuntime.RequestQuit(record is { Built: true } ? 0 : 1));
        }

        // Checks the project and starts the build. finished runs on the main thread and gets what the build came to, or null
        // when it was canceled. Returns false, with the reason in the Console, when it can't start.
        public static bool Start(BuildProfile profile, string folder, Action<BuildRecord?> finished)
        {
            if (IsBuilding)
            {
                Debug.LogWarning("[Game] A game build is already running");
                return false;
            }
            if (ProjectService.Current is not { } project)
            {
                Debug.LogWarning("[Game] Open a project first");
                return false;
            }
            GameBuildReport report = new(profile.Name);
            if (GameBuildPlan.Create(project, profile, folder, report) is not { } plan)
                return false;
            Start(plan, report, finished);
            return true;
        }

        // Starts a checked build, also next to others.
        internal static void Start(GameBuildPlan plan, GameBuildReport report, Action<BuildRecord?> finished)
        {
            Debug.Log($"[Game] Building {plan.Project.Name} ({plan.Profile.Name}) into {plan.Folder}");
            GameBuild build = new(plan, BuildProfiles.HistoryOf(plan.Profile).FirstOrDefault(r => r.Built)?.ScriptSeconds ?? 0.0);
            _builds.Add(build);
            build.Worker = Task.Run(() =>
            {
                BuildRecord? record = Build(build, report);
                Jobs.Schedule(() =>
                {
                    BackgroundTasks.Complete(build.Task);
                    _builds.Remove(build);
                    BuildChecks.Forget();
                    if (record is not null)
                    {
                        foreach (BuildFileInfo file in record.LargestFiles.Where(f => f.From.Length > 0))
                            file.From = ProjectService.Assets?.PathOf(file.From) ?? string.Empty;
                        BuildProfiles.AddRecord(plan.Project, plan.Profile, record);
                    }
                    finished(record);
                }, JobQueue.Main);
            });
        }

        // Worker thread. Null when it was canceled.
        private static BuildRecord? Build(GameBuild build, GameBuildReport report)
        {
            long started = Stopwatch.GetTimestamp();
            GameBuildPlan plan = build.Plan;
            BuildRecord record = new()
            {
                Profile = plan.Profile.Name,
                Version = plan.Profile.Version,
                BuildNumber = plan.Profile.BuildNumber,
                Development = plan.Profile.Development,
                Folder = plan.Folder,
            };
            SemaphoreSlim scripts = GameScriptPublisher.LockOf(plan);
            bool locked = false;
            void Step(GameBuildStep step)
            {
                build.Begin(step);
                if (step == GameBuildStep.Textures)
                    Unlock();
            }
            void Unlock()
            {
                if (locked)
                    scripts.Release();
                locked = false;
            }
            try
            {
                scripts.Wait(build.Token);
                locked = true;
                long compiling = Stopwatch.GetTimestamp();
                Step(GameBuildStep.Scripts);
                if (GameScriptPublisher.Publish(plan, report, build.Token))
                {
                    record.ScriptSeconds = Math.Round(Stopwatch.GetElapsedTime(compiling).TotalSeconds, 1);
                    record.Measure(GamePackager.Pack(plan, report, Step, build.Token));
                    record.Built = true;
                }
            }
            catch (OperationCanceledException)
            {
                report.Canceled();
                return null;
            }
            catch (Exception e)
            {
                report.Error(e.Message);
                if (e is not (IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception))
                    Debug.LogException(e);
            }
            finally
            {
                Unlock();
            }
            record.Time = DateTime.UtcNow;
            record.Seconds = Math.Round(Stopwatch.GetElapsedTime(started).TotalSeconds, 1);
            record.Problem = record.Built ? string.Empty : report.Problem ?? "The build failed";
            if (record.Built)
                Debug.LogSuccess($"[Game] {plan.Project.Name} ({record.Profile} {record.Version} #{record.BuildNumber}) built in {record.Seconds:F0} s, {record.Size / 1048576.0:F1} MB: {plan.Folder}");
            return record;
        }
    }
}
