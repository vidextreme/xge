// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json;
using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // One .xcf open in the Prefab Editor: the saved prefab, a draft and the draft resolved. Every edit is an override
    // applied with PrefabApply, so a prefab's own actors change in place, a variant records overrides and edits inside a
    // nested prefab go to that nested instance's overrides, exactly like Apply from a scene instance.
    public sealed class PrefabEditorDriver : IToolDriver
    {
        public PrefabEditorDriver(string path)
        {
            Path = path;
            Guid = ProjectService.Assets?.GuidOf(path) ?? string.Empty;
            try
            {
                Saved = ProjectService.Assets is { } assets ? PrefabAsset.Read(assets.FullPath(path)) : new PrefabAsset();
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                Error = $"Can't read {path}: {e.Message}";
                Saved = new PrefabAsset();
            }
            if (Guid.Length == 0)
                Guid = Saved.Guid;
            Draft = Saved.Clone();
            Resolve();
        }

        public string Path { get; private set; }
        public string Guid { get; }
        public string Name => AssetNames.DisplayName(Path);
        public string? Error { get; }
        public PrefabAsset Saved { get; private set; }
        public PrefabAsset Draft { get; private set; }
        public PrefabResolved Resolved { get; private set; } = new();
        public int Version { get; private set; }
        public string? LastRefused { get; private set; }

        // The layer this prefab's own edits land on: Variant for a variant, else Base.
        public PrefabLayer OwnLayer => Draft.IsVariant ? PrefabLayer.Variant : PrefabLayer.Base;

        public bool HasPendingChanges => Error is null && !Draft.SameAs(Saved);

        public void Resolve()
        {
            Resolved = PrefabResolver.Resolve(Draft, Guid, PrefabCache.Library);
            PrefabInstances.Normalize(Resolved);
            Version++;
        }

        // Applies an edit to the draft; returns why it was refused, or null.
        public string? Edit(PrefabOverride entry)
        {
            PrefabAsset next = Draft.Clone();
            if (PrefabApply.Apply(next, entry) is string why)
            {
                LastRefused = why;
                Debug.LogWarning($"[Prefabs] {Name}: {why}");
                return why;
            }
            Draft = next;
            LastRefused = null;
            Resolve();
            return null;
        }

        public string? SetField(string path, string component, string field, JsonNode? value) =>
            Edit(PrefabOverride.SetField(path, component, field, value));

        public string? Rename(string path, string name) => Edit(new PrefabOverride { Op = PrefabOps.Rename, Target = path, Name = name });

        public string? AddActor(string parent, string name, out string id)
        {
            id = SceneAsset.NewActorId();
            SceneActorAsset actor = new() { Id = id, Name = name, Parent = parent, HasTransform = true };
            return Edit(new PrefabOverride { Op = PrefabOps.AddActor, Parent = parent, Actor = actor });
        }

        // Why a prefab can't be nested here: a loop through the draft, too deep, or unreadable.
        public string? AddPrefabBlockedReason(string prefabGuid)
        {
            if (PrefabCache.Get(prefabGuid) is null)
                return $"{PrefabCache.NameOf(prefabGuid)} can't be read";
            return DraftGraph().CanContain(Guid, prefabGuid, PrefabCache.NameOf);
        }

        public string? AddPrefab(string parent, string prefabGuid, out string id)
        {
            id = SceneAsset.NewActorId();
            if (AddPrefabBlockedReason(prefabGuid) is string why)
            {
                LastRefused = why;
                Debug.LogWarning($"[Prefabs] {Name}: can't add {PrefabCache.NameOf(prefabGuid)}: {why}");
                return why;
            }
            PrefabInstanceAsset nested = new() { Id = id, Prefab = prefabGuid, Parent = parent, Name = PrefabCache.NameOf(prefabGuid), HasTransform = true };
            return Edit(new PrefabOverride { Op = PrefabOps.AddInstance, Parent = parent, Instance = nested });
        }

        public string? Remove(string path) => Edit(new PrefabOverride { Op = PrefabOps.RemoveActor, Target = path });

        public string? AddComponent(string path, string typeKey, JsonObject fields) =>
            Edit(new PrefabOverride
            {
                Op = PrefabOps.Add,
                Target = path,
                NewComponent = new SceneComponentAsset { Id = SceneAsset.NewComponentId(), Type = typeKey, Fields = fields },
            });

        public string? RemoveComponent(string path, string componentId) =>
            Edit(new PrefabOverride { Op = PrefabOps.Remove, Target = path, Component = componentId });

        // The draft's own overrides that match (a variant's list, or a nested instance's); removing them reverts the
        // values to the layer below.
        public int Revert(Func<PrefabOverride, string, bool> match)
        {
            int removed = Draft.Overrides.RemoveAll(o => match(o, string.Empty));
            foreach (PrefabInstanceAsset nested in Draft.Instances)
                removed += nested.Overrides.RemoveAll(o => match(o, nested.Id + "/"));
            if (removed > 0)
                Resolve();
            return removed;
        }

        // Whether the draft itself sets this field (a variant or nested-instance override; a plain prefab's own values
        // are its content, so they are never "overrides").
        public bool Overrides(string path, string component, string field) =>
            Draft.Overrides.Any(o => FieldMatch(o, string.Empty, path, component, field))
            || Draft.Instances.Any(n => n.Overrides.Any(o => FieldMatch(o, n.Id + "/", path, component, field)));

        public static bool FieldMatch(PrefabOverride o, string prefix, string path, string component, string field) =>
            o.Op == PrefabOps.Set && string.Equals(prefix + o.Target, path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(o.Component, component, StringComparison.OrdinalIgnoreCase) && (o.Field == field || o.Field.StartsWith(field + ".", StringComparison.Ordinal));

        public int RevertField(string path, string component, string field) => Revert((o, prefix) => FieldMatch(o, prefix, path, component, field));

        // Restores an actor a variant (or a nested override) removed.
        public int Restore(string path) => Revert((o, prefix) => o.Op == PrefabOps.RemoveActor && string.Equals(prefix + o.Target, path, StringComparison.OrdinalIgnoreCase));

        public bool IsParameter(string path, string component, string field) => Draft.Parameters.Any(p => Same(p, path, component, field));

        public bool IsLocked(string path, string component, string field) => Draft.Locked.Any(p => Same(p, path, component, field));

        private static bool Same(PrefabFieldRef p, string path, string component, string field) =>
            string.Equals(p.Target, path, StringComparison.OrdinalIgnoreCase) && string.Equals(p.Component, component, StringComparison.OrdinalIgnoreCase) && p.Field == field;

        public void SetParameter(string path, string component, string field, bool on) => Toggle(Draft.Parameters, path, component, field, on);

        public void SetLocked(string path, string component, string field, bool on) => Toggle(Draft.Locked, path, component, field, on);

        private void Toggle(List<PrefabFieldRef> list, string path, string component, string field, bool on)
        {
            list.RemoveAll(p => Same(p, path, component, field));
            if (on)
                list.Add(new PrefabFieldRef { Target = path, Component = component, Field = field });
            Resolve();
        }

        // The project's prefab graph with this draft in place of the saved prefab.
        public PrefabGraph DraftGraph()
        {
            PrefabGraph graph = new();
            PrefabGraph project = PrefabCache.Graph();
            foreach (string guid in project.Prefabs)
                graph.Set(guid, project.DependenciesOf(guid));
            graph.Set(Guid, Draft);
            return graph;
        }

        // Why the variant can't take another base, or null.
        public string? RebaseBlockedReason(string baseGuid)
        {
            if (!Draft.IsVariant)
                return "Only a variant has a base";
            if (string.Equals(baseGuid, Draft.Base, StringComparison.OrdinalIgnoreCase))
                return "It's already the base";
            if (PrefabCache.Get(baseGuid) is null)
                return $"{PrefabCache.NameOf(baseGuid)} can't be read";
            PrefabGraph graph = DraftGraph();
            PrefabAsset next = Draft.Clone();
            next.Base = baseGuid;
            graph.Set(Guid, next);
            if (graph.LoopThrough(Guid) is { Count: > 0 } loop)
                return "It would make a loop: " + PrefabGraph.LoopText(loop, PrefabCache.NameOf);
            if (graph.Depth(Guid) > PrefabAsset.MaxDepth)
                return $"The chain would be {graph.Depth(Guid)} levels deep (at most {PrefabAsset.MaxDepth})";
            return null;
        }

        public string? Rebase(string baseGuid)
        {
            if (RebaseBlockedReason(baseGuid) is string why)
                return why;
            Draft.Base = baseGuid;
            Resolve();
            Debug.Log($"[Prefabs] {Name}: base set to {PrefabCache.NameOf(baseGuid)} ({Resolved.Orphaned.Count} override(s) don't apply to it)");
            return null;
        }

        // Bakes the base and nested prefabs into a plain prefab (actor ids = their paths).
        public void Flatten()
        {
            PrefabAsset flat = new() { Meta = Draft.Meta?.DeepClone().AsObject(), Root = Resolved.Root, Extra = Draft.Extra.DeepClone().AsObject() };
            foreach (PrefabResolvedActor actor in Resolved.Live.Where(a => a.Placeholder == PrefabPlaceholder.None))
            {
                SceneActorAsset copy = actor.Actor.Clone();
                copy.Id = actor.Path;
                copy.Parent = string.Equals(actor.Path, Resolved.Root, StringComparison.OrdinalIgnoreCase) ? string.Empty : actor.Parent;
                flat.Actors.Add(copy);
            }
            flat.Parameters.AddRange(Resolved.Parameters.Select(p => p.Clone()));
            flat.Locked.AddRange(Resolved.Locked.Select(p => p.Clone()));
            Draft = flat;
            Resolve();
            Debug.Log($"[Prefabs] Flattened {Name}: {flat.Actors.Count} actor(s)");
        }

        public List<string> Problems()
        {
            List<string> problems = new(Draft.Validate());
            problems.AddRange(Resolved.Errors);
            if (DraftGraph().LoopThrough(Guid) is { Count: > 0 } loop)
                problems.Add("Loop: " + PrefabGraph.LoopText(loop, PrefabCache.NameOf));
            foreach (PrefabAppliedOverride lost in Resolved.Orphaned)
                problems.Add($"Doesn't apply: {PrefabApply.Describe(lost.Override, p => p)}");
            return problems;
        }

        public void Apply()
        {
            if (Error is not null || !HasPendingChanges)
                return;
            List<string> errors = Draft.Validate();
            if (DraftGraph().LoopThrough(Guid) is { Count: > 0 } loop)
                errors.Add("it would make a loop: " + PrefabGraph.LoopText(loop, PrefabCache.NameOf));
            if (errors.Count > 0)
            {
                Debug.LogError($"[Prefabs] Not saved {Path}: {string.Join("; ", errors)}");
                return;
            }
            if (!PrefabFiles.Write(Draft, Path))
                return;
            Saved = Draft.Clone();
            PrefabCache.Invalidate(Guid);
            Debug.Log($"[Prefabs] Saved {Path}");
        }

        public void Revert()
        {
            Draft = Saved.Clone();
            Resolve();
        }

        public void Dispose()
        {
        }
    }
}
