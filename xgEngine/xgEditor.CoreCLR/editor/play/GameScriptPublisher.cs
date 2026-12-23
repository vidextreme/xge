// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections.Concurrent;
using System.Diagnostics;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Compiles a project's scripts into one NativeAOT module (<Name>.Player.csproj), with a build profile's defines and kits.
    internal static class GameScriptPublisher
    {
        // Restoring packages writes files that every build shares: those of the script and kit projects.
        private static readonly SemaphoreSlim _restoring = new(1, 1);
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _folders = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        // Held from Publish until the module is copied: builds with the same defines and kits compile into the same folder.
        public static SemaphoreSlim LockOf(GameBuildPlan plan) => _folders.GetOrAdd(plan.ScriptsFolder, _ => new SemaphoreSlim(1, 1));

        public static bool Publish(GameBuildPlan plan, GameBuildReport report, CancellationToken cancel)
        {
            _restoring.Wait(cancel);
            try
            {
                if (!Run(plan, report, cancel, "restore", "-p:Configuration=Release", "-p:_IsPublishing=true"))
                    return false;
            }
            finally
            {
                _restoring.Release();
            }
            return Run(plan, report, cancel, "publish", "-c", "Release", "--no-restore");
        }

        private static bool Run(GameBuildPlan plan, GameBuildReport report, CancellationToken cancel, string command, params string[] options)
        {
            ProjectInfo project = plan.Project;
            ProcessStartInfo info = new("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = project.Root,
            };
            foreach (string argument in new[] { command, project.PlayerCsprojPath, "-nologo", "-v:quiet", "-clp:NoSummary", "-nodeReuse:false",
                $"-p:XgePlayerKey={plan.Profile.ScriptKey}", $"-p:XgeDefines={Escaped(BuildProfiles.DefinesOf(plan.Profile))}", $"-p:{KitProjects.ExcludedProperty}={Escaped(KitProjects.ExcludedValue(plan.Profile.ExcludedKits))}" }.Concat(options))
                info.ArgumentList.Add(argument);
            info.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            info.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
            if (OperatingSystem.IsWindows())
                info.Environment["PATH"] = info.Environment["PATH"] + ";" + InstallerFolder;
            List<string> lines = new();
            void Read(string? line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    return;
                lock (lines)
                    lines.Add(line.Trim());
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

        // Where NativeAOT finds vswhere.exe, which leads it to the Visual C++ linker.
        private static string InstallerFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer");

        // On the command line ; separates properties.
        private static string Escaped(string value) => value.Replace(";", "%3B");
    }
}
