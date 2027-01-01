// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Diagnostics;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // A scene's content JSON, kept up to date actor by actor: the text is always what SceneManager.Capture(scene)
    // .ContentJSON() would give. Each actor keeps its captured text and a hash of the live values behind it, and is only
    // captured again when the hash differs. Refresh checks every actor. Latest checks only what is likely to have changed
    // (the selection, and everything when the actor tree, the scene's structure or the editor flags changed), and Scan
    // goes through the rest a slice per frame, so an edit made anywhere shows in Latest a moment later (a second or two for
    // 20,000 actors).
    internal sealed class SceneContent
    {
        // A slice is this share of the frame, between the limits.
        private const double ScanShare = 0.05;
        private const double MinScanMilliseconds = 1.0;
        private const double MaxScanMilliseconds = 8.0;
        private const long PassMilliseconds = 300;
        private const int WatchLimit = 64;

        private sealed class Entry
        {
            public required ActorID Actor;
            public required string Id;
            public required string Parent;
            public string Text = string.Empty;
            // The name and active flag, only read when the actor tree changed.
            public ulong Label;
            public ulong Hash;
            // Captured on every check: prefab instances and archetype drivers also save what's below them or in their asset.
            public bool Always;
            // The actors its fields refer to; their scene ids are part of the text.
            public ulong[] References = [];
        }

        private readonly EditorScene _scene;
        private readonly List<ActorID> _roots = new();
        private readonly List<List<ActorID>> _levels = new();
        private readonly List<object> _components = new();
        private readonly List<ulong> _references = new();
        private readonly HashSet<ulong> _watched = new();
        private Dictionary<ulong, Entry> _byActor = new();
        private List<Entry> _entries = new();
        private List<Entry> _previous = new();
        private string _shell = string.Empty;
        private string? _text;
        private (ulong Tree, int Flags, int Prefabs, int Revision) _seen;
        private int _scanned;
        private long _passStarted;
        private long _scannedAt;

        public SceneContent(EditorScene scene) => _scene = scene;

        // How many full checks were made; members may have been added or removed since the last one.
        public int Refreshes { get; private set; }

        private (ulong, int, int, int) Versions => (ActorTree.Version, ActorEditorState.Version, PrefabInstances.Version, _scene.Revision);

        private bool IsStructureStale => Refreshes == 0 || _seen != Versions;

        // The content after checking every actor.
        public string Refresh()
        {
            SceneManager.Prune(_scene);
            if (IsStructureStale)
                Walk();
            else
                foreach (Entry entry in _entries)
                    Check(entry, false);
            _scanned = _entries.Count;
            _passStarted = Environment.TickCount64;
            _seen = Versions;
            Refreshes++;
            return Text();
        }

        private void Walk()
        {
            (_previous, _entries) = (_entries, _previous);
            _entries.Clear();
            ActorTree.GetRoots(_roots);
            foreach (ActorID root in _roots)
                Visit(root, string.Empty, 0);
            bool same = _entries.Count == _previous.Count;
            for (int i = 0; same && i < _entries.Count; i++)
                same = ReferenceEquals(_entries[i], _previous[i]);
            if (!same)
            {
                _text = null;
                _byActor = _entries.ToDictionary(e => (ulong)e.Actor.Value);
            }
            _previous.Clear();
        }

        // The content after checking what is likely to have changed.
        public string Latest()
        {
            if (IsStructureStale)
                return Refresh();
            CheckWatched();
            return Text();
        }

        // True when an actor was found changed since the text was last put together. Cheaper than Latest during a drag.
        public bool HasChanges()
        {
            if (!IsStructureStale)
                CheckWatched();
            return _text is null;
        }

        // Once a frame: checks the next actors.
        public void Scan()
        {
            long started = Stopwatch.GetTimestamp();
            double budget = Math.Clamp(Stopwatch.GetElapsedTime(_scannedAt, started).TotalMilliseconds * ScanShare, MinScanMilliseconds, MaxScanMilliseconds);
            _scannedAt = started;
            if (IsStructureStale)
                return;
            if (_scanned >= _entries.Count)
            {
                long now = Environment.TickCount64;
                if (now - _passStarted < PassMilliseconds)
                    return;
                _passStarted = now;
                _scanned = 0;
            }
            while (_scanned < _entries.Count && Stopwatch.GetElapsedTime(started).TotalMilliseconds < budget)
                Check(_entries[_scanned++], false);
        }

        // Same walk as SceneManager.CaptureTree.
        private void Visit(ActorID actor, string parent, int depth)
        {
            if (_scene.IdOf(actor) is string id && !ArchetypeDriver.IsCompositionActor(actor))
            {
                if (!_byActor.TryGetValue(actor.Value, out Entry? entry) || entry.Id != id || entry.Parent != parent)
                    entry = new Entry { Actor = actor, Id = id, Parent = parent };
                Check(entry, true);
                _entries.Add(entry);
                if (PrefabInstances.OfRoot(actor) is { } instance && instance.Scene == _scene)
                    return;
                parent = id;
            }
            if (_levels.Count <= depth)
                _levels.Add(new List<ActorID>());
            List<ActorID> children = _levels[depth];
            ActorTree.GetChildren(actor, children);
            foreach (ActorID child in children)
                Visit(child, parent, depth + 1);
        }

        private void CheckWatched()
        {
            foreach (ulong actor in _watched)
                CheckOwner(new ActorID(actor));
            _watched.Clear();
            foreach (ActorID actor in Selection.Actors)
            {
                if (_watched.Count >= WatchLimit)
                    break;
                if (_watched.Add(actor.Value))
                    CheckOwner(actor);
            }
        }

        // The actor's own entry, or the prefab instance or archetype driver above it that saves it.
        private void CheckOwner(ActorID actor)
        {
            ActorID? current = actor;
            for (int guard = 0; guard < 256 && current is { } a && a.Value != 0; guard++, current = ActorTree.GetParent(a))
                if (_byActor.TryGetValue(a.Value, out Entry? entry))
                {
                    Check(entry, false);
                    return;
                }
        }

        private void Check(Entry entry, bool label)
        {
            if (!entry.Always && entry.Text.Length > 0 && (!label || LabelOf(ActorTree.GetName(entry.Actor), ActorTree.IsActiveSelf(entry.Actor), ActorTree.GetTraits(entry.Actor), ActorTree.GetLayer(entry.Actor)) == entry.Label)
                && TryHash(entry, out ulong hash) && hash == entry.Hash)
                return;
            _references.Clear();
            SceneActorAsset saved = SceneManager.CaptureActor(_scene, entry.Actor, entry.Id, entry.Parent, _references);
            PrefabInstance? instance = PrefabInstances.OfRoot(entry.Actor) is { } found && found.Scene == _scene ? found : null;
            if (instance is not null)
                PrefabInstances.WriteLink(instance, saved);
            entry.Always = instance is not null || saved.Components.Any(c => c.Type.StartsWith("xg.ArchetypeDriver,", StringComparison.Ordinal));
            entry.References = _references.Count > 0 ? _references.ToArray() : [];
            entry.Label = LabelOf(ActorTree.GetName(entry.Actor), saved.Active, ActorTree.GetTraits(entry.Actor), ActorTree.GetLayer(entry.Actor));
            entry.Hash = !entry.Always && TryHash(entry, out hash) ? hash : 0;
            string text = SceneAsset.ActorText(saved);
            if (text == entry.Text)
                return;
            entry.Text = text;
            _text = null;
        }

        private static ulong LabelOf(string name, bool active, NodeTraits traits, uint layer) =>
            ValueHash.Add(ValueHash.Add(ValueHash.Add(ValueHash.Seed, name), active ? 1UL : 0), (uint)(traits & ActorTree.Settable) | (ulong)layer << 32);

        // Everything CaptureActor reads except the label. False while a component has no id yet (it was just added or recreated).
        private bool TryHash(Entry entry, out ulong hash)
        {
            ActorID actor = entry.Actor;
            hash = ValueHash.Add(ValueHash.Seed, _scene.GroupIdOf(actor));
            hash = ValueHash.Add(hash, _scene.Order.TryGetValue(actor.Value, out int order) ? (uint)order : ulong.MaxValue);
            hash = ValueHash.Add(hash, (ActorEditorState.IsHidden(actor) ? 1UL : 0) | (ActorEditorState.IsLocked(actor) ? 2UL : 0));
            if (ActorEditorState.GetIcon(actor) is { } icon)
                hash = ValueHash.Add(ValueHash.Add(hash, icon.Name), icon.Color);
            if (_scene.ActorExtra.TryGetValue(actor.Value, out JsonObject? extra))
                hash = ValueHash.Add(hash, extra.ToJsonString());

            ActorTree.GetComponents(actor, _components);
            foreach (object component in _components)
            {
                if (component is Transform transform)
                {
                    hash = ValueHash.Add(hash, transform.Local);
                    continue;
                }
                if (ComponentOrder.IsTransform(component))
                    continue;
                if (ComponentIds.Get(component) is not string id)
                    return false;
                hash = ValueHash.Add(hash, id);
                hash = ValueHash.AddFields(hash, component);
                int count = SceneManager.DataCount(component);
                for (int i = 0; i < count; i++)
                    if (SceneManager.GetData(component, i) is object data)
                        hash = ValueHash.AddFields(hash, data);
            }
            if (_scene.ComponentOrder.TryGetValue(actor.Value, out List<(string Type, string Id)>? known))
                foreach ((_, string id) in known)
                    hash = ValueHash.Add(hash, id);
            foreach (ulong reference in entry.References)
                hash = ValueHash.Add(hash, _scene.IdOf(new ActorID(reference)));
            return true;
        }

        private string Text()
        {
            string shell = SceneManager.CaptureShell(_scene).ContentJSON();
            if (_text is null || shell != _shell)
            {
                _shell = shell;
                _text = SceneAsset.WithActors(shell, _entries.Select(e => e.Text).ToList());
            }
            return _text;
        }
    }
}
