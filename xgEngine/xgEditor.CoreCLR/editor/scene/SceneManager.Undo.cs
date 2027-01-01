// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Undo support: brings a scene back to a captured state (SceneUndoSource).
    public static partial class SceneManager
    {
        // True while a scene's capture isn't settled: instance overrides waiting after a load or a reload, or a drag
        // previewing an edit.
        internal static bool IsSettling(EditorScene scene) =>
            scene.SettleFrames > 0 || HoldDirtyCheck || _pendingOverrides.Keys.Any(k => !_duplicated.Contains(k.Driver) && scene.Contains(new ActorID(k.Driver)));

        // Restores a scene to a captured state. When the scene has the same shape (actors, parents, groups, components,
        // prefab links and composition overrides) only names, flags, order, transforms and field values are set, in
        // place, so actors keep their ids. Otherwise the scene's actors are destroyed and created again from the state.
        internal static void RestoreContent(EditorScene scene, SceneAsset target)
        {
            if (Blocked("undo scene changes"))
                return;
            SceneAsset current = Capture(scene);
            bool patched = false;
            if (Shape(current) == Shape(target))
            {
                try
                {
                    patched = Patch(scene, current, target);
                }
                catch (Exception e) when (e is InvalidOperationException or ArgumentException or System.Reflection.TargetInvocationException)
                {
                    Debug.LogWarning($"[Scenes] In-place restore of {scene.Name} failed ({e.Message}); reloading it");
                }
            }
            if (!patched)
                Reload(scene, target);
            Touch(scene);
            Debug.Log($"[Scenes] Restored {scene.Name} {(patched ? "in place" : "by reload")}: {target.Actors.Count} actor(s)");
        }

        private static string Shape(SceneAsset asset)
        {
            SceneAsset shape = asset.Clone();
            shape.Hidden = false;
            shape.Locked = false;
            shape.Settings = new SceneSettingsAsset();
            foreach (SceneGroupAsset group in shape.Groups)
            {
                group.Name = group.Note = group.Icon = group.IconColor = string.Empty;
                group.Hidden = group.Locked = false;
                group.Order = null;
            }
            foreach (SceneActorAsset actor in shape.Actors)
            {
                actor.Name = actor.Icon = actor.IconColor = string.Empty;
                actor.Active = true;
                actor.Traits = NodeTraits.None;
                actor.Layer = 0;
                actor.Hidden = actor.Locked = false;
                actor.Order = null;
                actor.Position = new[] { 0.0f, 0.0f, 0.0f };
                actor.Rotation = new[] { 0.0f, 0.0f, 0.0f, 1.0f };
                actor.Scale = new[] { 1.0f, 1.0f, 1.0f };
                foreach (SceneComponentAsset component in actor.Components)
                {
                    component.Fields = new JsonObject();
                    for (int i = 0; i < component.Data.Count; i++)
                        component.Data[i] = new JsonObject();
                }
            }
            return shape.ContentJSON();
        }

        private static bool Patch(EditorScene scene, SceneAsset current, SceneAsset target)
        {
            Dictionary<string, ActorID> byId = new(StringComparer.OrdinalIgnoreCase);
            foreach ((ulong runtime, string id) in scene.Members)
                byId[id] = new ActorID(runtime);
            if (target.Actors.Any(a => !byId.ContainsKey(a.Id)) || current.Actors.Count != target.Actors.Count)
                return false;

            bool containers = scene.Hidden != target.Hidden || scene.Locked != target.Locked;
            scene.Settings = target.Settings.Clone();
            scene.Hidden = target.Hidden;
            scene.Locked = target.Locked;
            foreach (SceneGroupAsset saved in target.Groups)
            {
                if (scene.FindGroup(saved.Id) is not { } group)
                    return false;
                containers |= group.Hidden != saved.Hidden || group.Locked != saved.Locked;
                group.Name = saved.Name;
                group.Note = saved.Note;
                group.Order = saved.Order;
                group.Hidden = saved.Hidden;
                group.Locked = saved.Locked;
                group.Icon = IconOf(saved.Icon, saved.IconColor);
            }

            for (int i = 0; i < target.Actors.Count; i++)
            {
                SceneActorAsset want = target.Actors[i];
                SceneActorAsset have = current.Actors[i];
                ActorID actor = byId[want.Id];
                if (!ActorRegistry.TryGet(actor, out Actor? owned))
                    return false;
                if (have.Name != want.Name)
                    owned.Name = want.Name;
                if (have.Active != want.Active)
                    owned.SetActive(want.Active);
                if (have.Traits != want.Traits || have.Layer != want.Layer)
                    ActorTree.RestoreTraits(actor, want.Traits, want.Layer);
                if (have.Hidden != want.Hidden || have.Locked != want.Locked)
                    ActorEditorState.Restore(actor, want.Hidden, want.Locked);
                if (have.Icon != want.Icon || have.IconColor != want.IconColor)
                    ActorEditorState.RestoreIcon(actor, IconOf(want.Icon, want.IconColor));
                if (want.Order is int order)
                    scene.Order[actor.Value] = order;
                else
                    scene.Order.Remove(actor.Value);
                if (want.HasTransform && (!have.Position.SequenceEqual(want.Position) || !have.Rotation.SequenceEqual(want.Rotation) || !have.Scale.SequenceEqual(want.Scale)))
                    Transform.Of(actor).Local = LocalOf(want);
                for (int c = 0; c < want.Components.Count; c++)
                {
                    SceneComponentAsset wanted = want.Components[c];
                    if (SceneAsset.ComponentJSON(wanted).ToJsonString() == SceneAsset.ComponentJSON(have.Components[c]).ToJsonString())
                        continue;
                    object? live = ComponentsOf(actor).FirstOrDefault(x => string.Equals(ComponentIds.Get(x), wanted.Id, StringComparison.OrdinalIgnoreCase));
                    if (live is null)
                        return false;
                    SceneComponentAsset values = wanted.Clone();
                    ActorRef.MapIds(values.Fields, value => value.TryGetValue(out string? local) && byId.TryGetValue(local, out ActorID referenced)
                        ? JsonValue.Create((ulong)referenced) : null);
                    ApplyComponent(actor, live, values);
                }
            }
            if (containers)
                ActorEditorState.ContainersChanged();
            return true;
        }

        private static TransformData LocalOf(SceneActorAsset saved)
        {
            TransformData local = TransformData.Identity;
            local.Position = new xg.math.Vector3(saved.Position[0], saved.Position[1], saved.Position[2]);
            local.RotationX = saved.Rotation[0];
            local.RotationY = saved.Rotation[1];
            local.RotationZ = saved.Rotation[2];
            local.RotationW = saved.Rotation[3];
            local.ScaleX = saved.Scale[0];
            local.ScaleY = saved.Scale[1];
            local.ScaleZ = saved.Scale[2];
            return local;
        }

        private static void Reload(EditorScene scene, SceneAsset target)
        {
            List<string> errors = new();
            List<SceneActorAsset> ordered = target.Ordered(errors);
            if (errors.Count > 0)
            {
                Debug.LogError($"[Scenes] {scene.Name} can't be restored: {string.Join("; ", errors)}");
                return;
            }
            DestroyMembers(scene);
            scene.Groups.Clear();
            scene.Order.Clear();
            foreach (var key in _pendingOverrides.Keys.Where(k => !ActorRegistry.TryGet(new ActorID(k.Driver), out _)).ToArray())
                _pendingOverrides.Remove(key);
            Populate(scene, target, ordered, scene.Path ?? scene.Name);
            ActorEditorState.ContainersChanged();
        }
    }
}
