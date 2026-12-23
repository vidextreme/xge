// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;

namespace xgEditor.CoreCLR
{
    // The messages of one game build. The first error is what the build failed with.
    internal sealed class GameBuildReport
    {
        public string? Problem { get; private set; }

        public void Error(string problem)
        {
            Problem ??= problem;
            Debug.LogError("[Game] " + problem);
        }

        // More about the last error, for the Console only.
        public void Detail(string text) => Debug.LogError("[Game] " + text);

        public void Warning(string text) => Debug.LogWarning("[Game] " + text);

        public void Canceled()
        {
            Problem = "The build was canceled";
            Debug.Log("[Game] " + Problem);
        }
    }
}
