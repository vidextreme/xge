// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg;

namespace xgEditor.CoreCLR
{
    // Compiles a project's scripts into one NativeAOT module (<Name>.Player.csproj).
    internal static class GameScriptPublisher
    {
        public static bool Publish(ProjectInfo project, GameBuildReport report, BackgroundTask task, CancellationToken cancel)
        {
            ProcessStartInfo info = new("dotnet", $"publish \"{project.PlayerCsprojPath}\" -c Release -nologo -v:quiet -clp:NoSummary -nodeReuse:false")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = project.Root,
            };
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            List<string> lines = new();
            void Read(string? line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    return;
                lock (lines)
                    lines.Add(line.Trim());
                task.Report(-1.0f, line.Trim());
            }
            using Process process = Process.Start(info)!;
            process.OutputDataReceived += (_, e) => Read(e.Data);
            process.ErrorDataReceived += (_, e) => Read(e.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            while (!process.WaitForExit(100))
            {
                if (!cancel.IsCancellationRequested)
                    continue;
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                cancel.ThrowIfCancellationRequested();
            }
            process.WaitForExit();
            List<string> output;
            lock (lines)
                output = lines.Distinct().ToList();
            foreach (string warning in output.Where(l => l.Contains("warning ", StringComparison.Ordinal)))
                report.Warning(warning);
            if (process.ExitCode == 0)
                return true;
            List<string> errors = output.Where(l => l.Contains("error ", StringComparison.Ordinal) || l.Contains("error:", StringComparison.Ordinal)).ToList();
            if (errors.Any(l => l.Contains("NU1102", StringComparison.Ordinal)))
                report.Error("The package feed lacks this .NET runtime version. Configure the engine with -DXGE_AOT_RUNTIME=<a version it has>, or set the environment variable XGE_AOT_RUNTIME");
            report.Error($"The scripts didn't compile with NativeAOT ({Path.GetFileName(project.PlayerCsprojPath)})");
            foreach (string error in errors.Count > 0 ? errors : output.TakeLast(10))
                report.Detail(error);
            return false;
        }
    }
}
