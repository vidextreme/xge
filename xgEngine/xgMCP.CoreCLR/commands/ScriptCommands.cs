// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using xg;
using xg.mcp;
using xgEditor.CoreCLR;

namespace xgMCP.CoreCLR
{
    // scripts_build, and the jobs that follow a build until the new scripts are loaded.
    internal static partial class ScriptCommands
    {
        private const int MaxJobs = 16;
        private const int MaxDiagnostics = 100;
        private const int SettleFrames = 3;

        private enum Phase
        {
            WaitingForBuild,
            Building,
            Loading,
            Done,
            Failed,
            Canceled,
        }

        private sealed class Job
        {
            public required long Id;
            public required MCPCaller Caller;
            public required bool Force;
            public Phase Phase;
            public Task<bool>? Build;
            public long LogStart;
            public int Frames;
            public bool CancelRequested;
            public string Message = string.Empty;
            public readonly List<JsonNode> Diagnostics = new();
            public int Errors;
            public int Warnings;
        }

        private static readonly Dictionary<long, Job> _jobs = new();
        private static CommandHost? _host;

        public static void Register(CommandHost host)
        {
            _host = host;
            _jobs.Clear();
            host.Add(new MCPTool("scripts_build",
                "Builds the project's scripts and loads them into the editor. Returns a job; job_status gives the compiler errors and warnings, or confirms that the new scripts are loaded. Does nothing when the scripts are up to date, unless force is true.",
                CommandKind.ScriptBuild, MCPTool.Arguments(("force", "boolean", "Build even when nothing changed (default false).")),
                Start) { Preview = arguments => $"Build the scripts of {Project().Name} and load them into the editor." });
        }

        private static ProjectInfo Project() => ProjectService.Current ?? throw new MCPException("No project is open.");

        private static JsonNode Start(MCPArguments arguments)
        {
            ProjectInfo project = Project();
            bool force = arguments.Flag("force");
            if (!force && !ProjectService.IsBuilding && _jobs.Values.All(j => j.Phase >= Phase.Done) && ProjectService.ScriptsStaleReason(project) is null
                && !File.Exists(project.BuildFailedMarkerPath))
                return new JsonObject { ["state"] = "UpToDate", ["message"] = "The scripts are already built and loaded." };
            Job job = new() { Id = _host!.NewId(), Caller = arguments.Caller!, Force = force, LogStart = LastLog() };
            _jobs[job.Id] = job;
            foreach (long old in _jobs.Values.Where(j => j.Phase >= Phase.Done).Select(j => j.Id).Order().Take(Math.Max(0, _jobs.Count - MaxJobs)).ToArray())
                _jobs.Remove(old);
            return new JsonObject { ["job"] = job.Id, ["state"] = job.Phase.ToString(), ["next"] = "Call job_status with this job until it is Done or Failed." };
        }

        public static void Update()
        {
            foreach (Job job in _jobs.Values)
                if (job.Phase < Phase.Done)
                    Advance(job);
        }

        private static void Advance(Job job)
        {
            ProjectInfo project = Project();
            switch (job.Phase)
            {
                case Phase.WaitingForBuild:
                    if (job.CancelRequested)
                    {
                        End(job, Phase.Canceled, "Canceled before it started.");
                        return;
                    }
                    if (ProjectService.IsBuilding || Running(project))
                        return;
                    bool stale = ProjectService.ScriptsStaleReason(project) is not null || File.Exists(project.BuildFailedMarkerPath);
                    if (!job.Force && !stale)
                    {
                        job.Phase = Phase.Loading;
                        return;
                    }
                    job.LogStart = LastLog();
                    job.Build = ProjectService.BuildScripts();
                    job.Phase = Phase.Building;
                    return;
                case Phase.Building:
                    if (job.CancelRequested)
                        BackgroundTasks.Find(TaskTitle(project))?.Cancel();
                    if (!job.Build!.IsCompleted || Running(project))
                        return;
                    if (job.Build.IsCompletedSuccessfully && job.Build.Result)
                    {
                        job.Phase = Phase.Loading;
                        return;
                    }
                    Collect(job);
                    End(job, job.CancelRequested && job.Errors == 0 ? Phase.Canceled : Phase.Failed, job.Errors > 0 ? "The build failed. The scripts loaded before keep running." : "The build didn't finish. See console_read.");
                    return;
                case Phase.Loading:
                    if (++job.Frames <= SettleFrames)
                        return;
                    Collect(job);
                    if (PlayMode.IsActive)
                        End(job, Phase.Done, "Built. The new scripts load when play stops.");
                    else if (ProjectService.HasScripts && job.Message.Length == 0)
                        End(job, Phase.Done, "Built and loaded.");
                    else
                        End(job, Phase.Failed, job.Message.Length > 0 ? job.Message : "Built, but the scripts couldn't be loaded. See console_read.");
                    return;
            }
        }

        private static void End(Job job, Phase phase, string message)
        {
            job.Phase = phase;
            job.Message = message;
            job.Build = null;
        }

        private static string TaskTitle(ProjectInfo project) => $"Build {project.Name} scripts";

        private static bool Running(ProjectInfo project) => BackgroundTasks.Find(TaskTitle(project)) is not null;

        private static long LastLog()
        {
            EditorLog.Drain();
            return EditorLog.Entries.Count > 0 ? EditorLog.Entries[^1].Sequence : 0;
        }

        private static void Collect(Job job)
        {
            EditorLog.Drain();
            string root = Project().Root + Path.DirectorySeparatorChar;
            HashSet<string> seen = new(StringComparer.Ordinal);
            for (int i = EditorLog.Entries.Count - 1; i >= 0 && EditorLog.Entries[i].Sequence > job.LogStart; i--)
            {
                LogEntry entry = EditorLog.Entries[i];
                if (entry.Type is not (MessageType.Error or MessageType.Warning))
                    continue;
                Match match = Diagnostic().Match(entry.FirstLine);
                if (!match.Success)
                {
                    if (entry.Type == MessageType.Error && (entry.Message.StartsWith("[Scripts]", StringComparison.Ordinal) || entry.Message.StartsWith("[Project]", StringComparison.Ordinal))
                        && !entry.Message.Contains("script build failed"))
                        job.Message = entry.Message;
                    continue;
                }
                if (!seen.Add(entry.FirstLine))
                    continue;
                bool error = entry.Type == MessageType.Error;
                if (error)
                    job.Errors++;
                else
                    job.Warnings++;
                string file = match.Groups["file"].Value;
                job.Diagnostics.Add(new JsonObject
                {
                    ["severity"] = error ? "error" : "warning",
                    ["file"] = file.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? file[root.Length..].Replace('\\', '/') : file,
                    ["line"] = int.Parse(match.Groups["line"].Value),
                    ["code"] = match.Groups["code"].Value,
                    ["message"] = match.Groups["text"].Value,
                });
            }
            job.Diagnostics.Reverse();
        }

        // The state of a build job of this caller, or null when the id isn't one.
        public static JsonObject? Status(MCPCaller caller, long id, bool cancel)
        {
            if (!_jobs.TryGetValue(id, out Job? job) || job.Caller != caller)
                return null;
            if (cancel && job.Phase < Phase.Loading)
                job.CancelRequested = true;
            JsonObject result = new() { ["job"] = id, ["tool"] = "scripts_build", ["state"] = job.Phase.ToString() };
            if (job.Phase == Phase.Building && BackgroundTasks.Find(TaskTitle(Project())) is { } task)
                result["stage"] = $"{task.Stage} ({task.Elapsed.TotalSeconds:0} s)";
            if (job.Phase >= Phase.Done)
            {
                result["message"] = job.Message;
                result["errors"] = job.Errors;
                result["warnings"] = job.Warnings;
                IEnumerable<JsonNode> ordered = job.Diagnostics.OrderBy(d => (string?)d["severity"], StringComparer.Ordinal);
                foreach ((string key, JsonNode? value) in MCPPage.Of("diagnostics", ordered.ToList(), 0, MaxDiagnostics))
                    if (key == "diagnostics")
                        result[key] = value?.DeepClone();
            }
            return result;
        }

        [GeneratedRegex(@"^(?<file>.+?)\((?<line>\d+)(?:,\d+)?\): (?<code>\w+) (?<text>.*)$")]
        private static partial Regex Diagnostic();
    }
}
