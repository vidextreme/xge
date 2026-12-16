// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Where a new actor goes: under Parent, or at the root of Scene, inside Group when there is one (Parent is then the
    // group's owner). A null Scene is the active one (an Untitled scene is made when none is open).
    public readonly record struct ActorPlace(EditorScene? Scene, SceneGroup? Group, ActorID? Parent)
    {
        public static ActorPlace Root(EditorScene? scene) => new(scene, null, null);

        public static ActorPlace In(EditorScene scene, SceneGroup group) => new(scene, group, OwnerActor(scene.OwnerOf(group)));

        public static ActorPlace Under(ActorID parent) => new(SceneManager.SceneOf(parent), null, parent);

        // Next to a group: in its parent group, or loose under its owner (the scene's root when it has none).
        public static ActorPlace Beside(EditorScene scene, SceneGroup group) => new(scene, scene.FindGroup(group.Parent), OwnerActor(scene.OwnerOf(group)));

        private static ActorID? OwnerActor(ulong owner) => owner != 0 ? new ActorID(owner) : null;

        // Next to a scene actor: under its parent, or in its scene and group. Actors no scene owns and Composition Actors
        // give the root of the active scene.
        public static ActorPlace Beside(ActorID actor)
        {
            if (actor.Value == 0 || ArchetypeDriver.IsCompositionActor(actor) || SceneManager.SceneOf(actor) is not { } scene)
                return Root(SceneManager.Active);
            if (ActorTree.GetParent(actor) is { } parent && parent.Value != 0)
                return new(SceneManager.SceneOf(parent) ?? scene, scene.FindGroup(scene.GroupIdOf(actor)), parent);
            return new(scene, scene.FindGroup(scene.GroupIdOf(actor)), null);
        }

        public bool IsLocked
        {
            get
            {
                if (Parent is { } parent && ActorEditorState.IsLockedInHierarchy(parent))
                    return true;
                return (Scene ?? SceneManager.Active) is { } scene && SceneManager.IsGroupLocked(scene, Group?.Id);
            }
        }

        // "Forest / Enemies", "Forest / Player / Weapons": the scene, the parent actors, then the group.
        public string Path
        {
            get
            {
                List<string> names = new();
                EditorScene? scene = Scene ?? SceneManager.Active;
                for (ActorID? parent = Parent; parent is { } p && p.Value != 0 && names.Count < 64; parent = ActorTree.GetParent(p))
                    names.Insert(0, ActorTree.GetName(p));
                if (scene is not null && Group is { } group)
                    names.Add(VisibilityContextMenu.GroupPath(scene, group));
                names.Insert(0, scene?.Name ?? "Untitled");
                return string.Join(" / ", names);
            }
        }
    }
}
