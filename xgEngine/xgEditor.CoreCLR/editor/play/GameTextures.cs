// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Collections.Concurrent;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // The textures a build profile wants other than the editor's: they are built into Library/BuildData/<texture key>/, so
    // the editor's own data stays as it is and the next build only makes what changed.
    internal static class GameTextures
    {
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> _folders = new(StringComparer.OrdinalIgnoreCase);

        // Worker thread. Returns the built file of each texture by GUID. Builds with the same texture choices take turns.
        public static IReadOnlyDictionary<string, string> Build(GameBuildPlan plan, GameBuildReport report, CancellationToken cancel)
        {
            Dictionary<string, string> files = new(StringComparer.OrdinalIgnoreCase);
            if (plan.Textures.Count == 0 || plan.Profile.TextureKey is not { } key)
                return files;
            string folder = Path.Combine(plan.Project.LibraryPath, "BuildData", key);
            SemaphoreSlim turn = _folders.GetOrAdd(folder, _ => new SemaphoreSlim(1, 1));
            turn.Wait(cancel);
            try
            {
                AssetPipeline pipeline = new(folder);
                TextureAssets.Register(pipeline, AssetDatabase.DecodeImage);
                pipeline.RemoveOrphans(plan.Textures.Select(t => t.Guid).ToHashSet(StringComparer.OrdinalIgnoreCase));
                AssetBuildResult[] results = new AssetBuildResult[plan.Textures.Count];
                ParallelOptions options = new() { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount / 4, 1) };
                Parallel.For(0, results.Length, options, i => results[i] = pipeline.Build(plan.Textures[i] with { Cancel = cancel }));
                cancel.ThrowIfCancellationRequested();
                for (int i = 0; i < results.Length; i++)
                {
                    AssetBuildRequest texture = plan.Textures[i];
                    if (results[i].Error is null && pipeline.FindFile(texture.Guid, TextureAssets.ProcessedExtension) is { } file)
                        files[texture.Guid] = file;
                    else
                        report.Warning($"{Path.GetFileName(texture.SourcePath)} couldn't be built with the profile's texture settings, so the game has the editor's version: {results[i].Error}");
                }
                return files;
            }
            finally
            {
                turn.Release();
            }
        }
    }
}
