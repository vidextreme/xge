// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;
using xg.imui;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Builds the open project into a folder that runs without .NET and without the editor, one build at a time:
    // GameBuildPlan checks the project, GameScriptPublisher compiles the scripts and GamePackager writes the folder.
    // NativeAOT builds only for the system it runs on. Started by xge --build-game <folder> and by File > Build Game...
    public static class GameBuilder
    {
        // Frames to let the editor settle before a --build-game build.
        private const int SettleFrames = 30;

        public sealed record Result(bool Built, string Message, string Folder);

        private static BackgroundTask? _task;
        private static CancellationTokenSource? _cancel;
        private static string? _request;
        private static int _frames;
        private static int _building;

        public static bool IsBuilding => Volatile.Read(ref _building) != 0;
        // What the last build came to; null before the first one and while one runs. Main thread.
        public static Result? LastResult { get; private set; }
        // What the running build is doing.
        public static string Stage => _task?.Stage ?? string.Empty;
        public static string Platform => $"{(OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux")} {System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}";

        public static void ClearResult() => LastResult = null;

        public static void Cancel() => _cancel?.Cancel();

        // Starts a built game.
        public static void Run(string folder)
        {
            string? name = ProjectService.Current?.Name;
            string file = Path.Combine(folder, name + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
            try
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = folder })?.Dispose();
                Debug.Log($"[Game] Started {file}");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Debug.LogError($"[Game] Could not start {file}: {e.Message}");
            }
        }

        // Per frame (main thread): runs the --build-game request once the project is open and its assets are built, then
        // quits with 0, or 1 when it failed.
        public static void Update()
        {
            _request ??= ScriptRuntime.BuildGamePath;
            if (_request.Length == 0 || ++_frames < SettleFrames || ProjectService.IsBuilding || ProjectService.Assets is { PendingBuilds: > 0 })
                return;
            string folder = _request;
            _request = string.Empty;
            if (!Start(folder, built => ScriptRuntime.RequestQuit(built ? 0 : 1)))
                ScriptRuntime.RequestQuit(1);
        }

        // Checks the project and starts the build; finished runs on the main thread. Returns false, with the reason in the
        // Console, when it can't start.
        public static bool Start(string folder, Action<bool> finished)
        {
            if (IsBuilding)
            {
                Debug.LogWarning("[Game] A game build is already running");
                return false;
            }
            LastResult = null;
            GameBuildReport report = new();
            if (GameBuildPlan.Create(folder, report) is not { } plan)
            {
                LastResult = new Result(false, report.Problem ?? "The game can't be built", folder);
                return false;
            }
            Volatile.Write(ref _building, 1);
            Debug.Log($"[Game] Building {plan.Project.Name} into {folder}");
            CancellationTokenSource cancel = new();
            BackgroundTask task = BackgroundTasks.Add($"Build {plan.Project.Name}", Icon.Play, cancel.Cancel, "Building the game");
            task.Start();
            _task = task;
            _cancel = cancel;
            Task.Run(() =>
            {
                string? built = null;
                try
                {
                    built = Build(plan, report, task, cancel.Token);
                }
                catch (OperationCanceledException)
                {
                    report.Canceled();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    report.Error(e.Message);
                }
                Jobs.Schedule(() =>
                {
                    BackgroundTasks.Complete(task);
                    _task = null;
                    _cancel = null;
                    cancel.Dispose();
                    LastResult = new Result(built is not null, built ?? report.Problem ?? "The build failed", folder);
                    Volatile.Write(ref _building, 0);
                    finished(built is not null);
                }, JobQueue.Main);
            });
            return true;
        }

        // Worker thread. What was built, or null when the scripts didn't compile.
        private static string? Build(GameBuildPlan plan, GameBuildReport report, BackgroundTask task, CancellationToken cancel)
        {
            Stopwatch clock = Stopwatch.StartNew();
            task.Report(-1.0f, "Compiling the scripts");
            if (!GameScriptPublisher.Publish(plan.Project, report, task, cancel))
                return null;
            task.Report(-1.0f, "Copying files");
            GamePackager.Pack(plan, report, cancel);
            long size = Directory.EnumerateFiles(plan.Folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            string built = $"{plan.Project.Name} built in {clock.Elapsed.TotalSeconds:F0} s, {size / 1048576.0:F1} MB";
            Debug.LogSuccess($"[Game] {built}: {plan.Folder}");
            return built;
        }
    }
}
