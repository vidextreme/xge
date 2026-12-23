// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;

namespace xgEditor.CoreCLR
{
    // The messages of one game build. The first error is what the build failed with.
    internal sealed class GameBuildReport
    {
        private readonly string _prefix;

        // The messages name the profile, since several builds can run side by side.
        public GameBuildReport(string profile) => _prefix = $"[Game] {profile}: ";

        public string? Problem { get; private set; }

        public void Error(string problem)
        {
            Problem ??= problem;
            Debug.LogError(_prefix + problem);
        }

        // More about the last error, for the Console only.
        public void Detail(string text) => Debug.LogError(_prefix + text);

        public void Warning(string text) => Debug.LogWarning(_prefix + text);

        public void Canceled()
        {
            Problem = "The build was canceled";
            Debug.Log(_prefix + Problem);
        }
    }
}
