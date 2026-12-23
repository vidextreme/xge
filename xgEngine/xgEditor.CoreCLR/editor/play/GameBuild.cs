// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One running game build: how far it is, and the way to stop it. Used on the main thread; the worker thread reports its
    // steps with Begin.
    internal sealed class GameBuild
    {
        // The part of a build that goes to the scripts.
        private const float ScriptShare = 0.8f;

        // Stopwatch timestamps.
        private readonly long[] _started = new long[GameBuilder.StepLabels.Length];
        private readonly CancellationTokenSource _cancel = new();
        // Seconds the scripts took in the last build of this profile, or 0.
        private readonly double _expectedSeconds;
        // Below 0 while another build compiles the same scripts.
        private int _step = -1;

        public GameBuild(GameBuildPlan plan, double expectedSeconds)
        {
            Plan = plan;
            _expectedSeconds = expectedSeconds;
            Token = _cancel.Token;
            Task = BackgroundTasks.Add($"Build {Name}", xg.imui.Icon.Play, Cancel, "Building the game");
            Task.Start();
        }

        public GameBuildPlan Plan { get; }
        public BackgroundTask Task { get; }
        public Task? Worker { get; set; }
        public CancellationToken Token { get; }
        public string Name => Plan.Profile.Name;
        // Another build compiles the same scripts.
        public bool IsWaiting => Volatile.Read(ref _step) < 0;
        public string StepLabel => Volatile.Read(ref _step) is >= 0 and var step ? GameBuilder.StepLabels[step] : "Waiting for a build with the same scripts";

        // 0 to 1. The scripts' part goes by the time they took last time, and stands still in a first build.
        public float Progress
        {
            get
            {
                int step = Volatile.Read(ref _step);
                if (step > 0)
                    return ScriptShare + (1.0f - ScriptShare) * (step - 1) / (_started.Length - 1);
                return step == 0 && _expectedSeconds > 0.0 ? ScriptShare * (float)Math.Min(Stopwatch.GetElapsedTime(_started[0]).TotalSeconds / _expectedSeconds, 0.97) : 0.0f;
            }
        }

        // How long a step took so far; null when it hasn't started.
        public double? SecondsOf(GameBuildStep step, out bool running)
        {
            int current = Volatile.Read(ref _step), index = (int)step;
            running = index == current;
            if (index > current)
                return null;
            return Stopwatch.GetElapsedTime(_started[index], running ? Stopwatch.GetTimestamp() : _started[index + 1]).TotalSeconds;
        }

        // Worker thread.
        public void Begin(GameBuildStep step)
        {
            _started[(int)step] = Stopwatch.GetTimestamp();
            Volatile.Write(ref _step, (int)step);
        }

        public void Cancel() => _cancel.Cancel();
    }
}
