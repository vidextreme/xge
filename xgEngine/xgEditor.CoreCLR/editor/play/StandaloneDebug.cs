// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;
using xg.imui;
using Debug = xg.Debug;

namespace xgEditor.CoreCLR
{
    // Debug Standalone: a standalone game that waits for a C# debugger before its scripts start (xg.DebuggerWait). Shown
    // as a background task while it waits; cancelling the task stops the game.
    public static class StandaloneDebug
    {
        private static readonly TimeSpan _attachTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan _quitTimeout = TimeSpan.FromSeconds(5);

        private sealed class Session(Process process, string waitFile, BackgroundTask task)
        {
            public Process Process { get; } = process;
            public string WaitFile { get; } = waitFile;
            public BackgroundTask Task { get; } = task;
            public CancellationTokenSource Cancel { get; } = new();
        }

        private static readonly List<Session> _sessions = new();

        // The variable is for the games started here: the editor's own copy of the scripts never waits.
        public static void Initialize() => Environment.SetEnvironmentVariable(StandaloneLauncher.DebuggerWaitVariable, null);

        // For the test hook: what the x on the task's card does.
        internal static void CancelAll()
        {
            foreach (Session session in _sessions)
                session.Task.Cancel();
        }

        public static void Launch()
        {
            if (StandaloneLauncher.Launch(true, out string waitFile) is not { } process)
                return;
            Session? session = null;
            BackgroundTask task = BackgroundTasks.Add("Debug Standalone", Icon.PlayWindow, () => Stop(session!), "Waiting for a debugger");
            session = new Session(process, waitFile, task);
            task.Start();
            task.Report(-1.0f, $"Waiting for a debugger, process {process.Id}");
            _sessions.Add(session);

            string manual = $"attach a C# debugger to {Path.GetFileName(Environment.ProcessPath)}, process {process.Id} (in Visual Studio: Debug > Attach to Process)";
            if (ProjectService.Current is not { } project || ScriptEditor.Current != ScriptEditorKind.VisualStudio)
            {
                Debug.Log($"[Play] The game is waiting: {manual}");
                return;
            }
            string solution = project.SlnxPath;
            int id = process.Id;
            CancellationToken cancel = session.Cancel.Token;
            Task.Run(() =>
            {
                VisualStudioDebugger.Outcome outcome = VisualStudioDebugger.Attach(solution, id, _attachTimeout, cancel, out string error);
                if (outcome == VisualStudioDebugger.Outcome.Attached)
                    Debug.Log($"[Play] Visual Studio is debugging process {id}");
                else if (cancel.IsCancellationRequested)
                    return;
                else if (outcome == VisualStudioDebugger.Outcome.NotOpen)
                    Debug.Log($"[Play] Visual Studio doesn't have {Path.GetFileName(solution)} open, so {manual}");
                else
                    Debug.LogWarning($"[Play] Visual Studio could not attach ({error}); {manual}");
            });
        }

        public static void Update()
        {
            for (int i = _sessions.Count - 1; i >= 0; i--)
            {
                Session session = _sessions[i];
                bool exited = StandaloneLauncher.HasExited(session.Process);
                if (!exited && File.Exists(session.WaitFile))
                    continue;
                session.Cancel.Cancel();
                BackgroundTasks.Complete(session.Task);
                _sessions.RemoveAt(i);
                if (exited)
                    Debug.Log(session.Task.State == BackgroundTaskState.Canceling ? "[Play] Debug Standalone canceled" : "[Play] The game closed before a debugger was attached");
            }
        }

        private static void Stop(Session session)
        {
            session.Cancel.Cancel();
            Task.Run(() =>
            {
                try
                {
                    File.WriteAllText(session.WaitFile, "quit");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Play] {e.Message}");
                }
                try
                {
                    if (!session.Process.WaitForExit(_quitTimeout))
                        session.Process.Kill();
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Debug.LogWarning($"[Play] Could not stop the game: {e.Message}");
                }
            });
        }
    }
}
