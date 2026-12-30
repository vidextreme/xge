// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;

namespace xgEditor.CoreCLR
{
    // Watches a project's scripts (Assets/**/*.cs), manifest and kit folders (*.cs, *.xgk) for changes, from any thread; the editor polls
    // TakeSettled each frame and rebuilds once the files have been quiet for a moment.
    internal sealed class ScriptWatcher : IDisposable
    {
        private readonly List<FileSystemWatcher> _watchers = new();
        private readonly Dictionary<string, FileSystemWatcher[]> _kits = new(StringComparer.OrdinalIgnoreCase);
        private long _changedAt;

        public ScriptWatcher(ProjectInfo project)
        {
            if (Directory.Exists(project.AssetsPath))
                Add(new FileSystemWatcher(project.AssetsPath, "*.cs") { IncludeSubdirectories = true });
            Add(new FileSystemWatcher(project.Root, "*" + ProjectInfo.ManifestExtension));
        }

        // Keeps one watcher pair per kit folder: adds new folders and drops ones no longer listed.
        public void WatchKits(IReadOnlyList<string> folders)
        {
            HashSet<string> wanted = new(folders, StringComparer.OrdinalIgnoreCase);
            foreach (string gone in _kits.Keys.Where(k => !wanted.Contains(k)).ToList())
            {
                foreach (FileSystemWatcher watcher in _kits[gone])
                {
                    _watchers.Remove(watcher);
                    watcher.Dispose();
                }
                _kits.Remove(gone);
            }
            foreach (string folder in wanted.Where(f => !_kits.ContainsKey(f) && Directory.Exists(f)))
            {
                FileSystemWatcher scripts = Add(new FileSystemWatcher(folder, "*.cs") { IncludeSubdirectories = true });
                FileSystemWatcher files = Add(new FileSystemWatcher(folder, "*" + xg.editor.KitAssembly.Extension) { IncludeSubdirectories = true });
                _kits[folder] = new[] { scripts, files };
            }
        }

        // True once after the files changed and then stayed unchanged for quiet.
        public bool TakeSettled(TimeSpan quiet)
        {
            long changed = Interlocked.Read(ref _changedAt);
            if (changed == 0 || Stopwatch.GetElapsedTime(changed) < quiet)
                return false;
            return Interlocked.CompareExchange(ref _changedAt, 0, changed) == changed;
        }

        public void Dispose()
        {
            foreach (FileSystemWatcher watcher in _watchers)
                watcher.Dispose();
            _watchers.Clear();
            _kits.Clear();
        }

        private FileSystemWatcher Add(FileSystemWatcher watcher)
        {
            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            watcher.Changed += (_, _) => Mark();
            watcher.Created += (_, _) => Mark();
            watcher.Deleted += (_, _) => Mark();
            watcher.Renamed += (_, _) => Mark();
            watcher.EnableRaisingEvents = true;
            _watchers.Add(watcher);
            return watcher;
        }

        private void Mark() => Interlocked.Exchange(ref _changedAt, Stopwatch.GetTimestamp());
    }
}
