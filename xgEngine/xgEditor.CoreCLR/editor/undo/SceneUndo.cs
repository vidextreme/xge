// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    // Wires the undo system to the editor: registers UndoSystem as Tools.Undo, adds the scene source and the selection
    // resolver, and suspends undo in play mode.
    public static class SceneUndo
    {
        public static UndoSystem? System => Subsystem.Get<UndoSystem>();

        public static void Initialize()
        {
            UndoSystem undo = Subsystem.Register<UndoSystem>();
            SceneUndoResolver resolver = new();
            undo.Resolver = resolver;
            undo.Suspended = () => PlayMode.IsActive;
            undo.Busy = () => TransformTool.IsDragging || SceneManager.HoldDirtyCheck;
            undo.AddSource(new SceneUndoSource(resolver));
            undo.AddSource(new MaterialUndoSource());
            undo.AddSource(new ArchetypeUndoSource());
            undo.AddSource(new ChoreoUndoSource());
            undo.AddSource(new UIUndoSource());
            if (Subsystem.Get<Tools>() is { } tools)
            {
                tools.Undo = undo;
                undo.Changed += tools.Invalidate;
            }
        }

        public static void Update()
        {
            System?.Tick();
            ChoreoUndoSource.Update();
            UndoTest.Update();
        }

        internal static UndoScope ScopeOf(EditorScene scene) => new(UndoScopeKind.Scene, scene.Guid, $"Scene: {scene.Name}");
    }

    // Every loaded scene as its content JSON (SceneContent, the same text the dirty check compares).
    internal sealed class SceneUndoSource : IUndoSource
    {
        private readonly SceneUndoResolver _resolver;
        private int _remembered;

        public SceneUndoSource(SceneUndoResolver resolver) => _resolver = resolver;

        public void Collect(List<(UndoScope Scope, string State)> states, bool poll)
        {
            HashCode members = new();
            foreach (EditorScene scene in SceneManager.Scenes)
            {
                states.Add((SceneUndo.ScopeOf(scene), poll ? scene.Content.Latest() : scene.Content.Refresh()));
                members.Add(scene.Guid);
                members.Add(scene.Content.Refreshes);
            }
            int version = members.ToHashCode();
            if (_remembered == version)
                return;
            _remembered = version;
            _resolver.Remember();
        }

        public bool IsBusy(UndoScope scope) => PlayMode.IsActive || ChoreoPlays.IsPreviewing || Find(scope) is not { } scene || SceneManager.IsSettling(scene);

        public void Restore(UndoScope scope, string state)
        {
            if (Find(scope) is { } scene)
                SceneManager.RestoreContent(scene, SceneAsset.Parse(state));
        }

        public string Describe(UndoScope scope, string before, string after) =>
            SceneDiff.Describe(SceneAsset.Parse(before), SceneAsset.Parse(after));

        private static EditorScene? Find(UndoScope scope) => SceneManager.Scenes.FirstOrDefault(s => s.Guid == scope.Key);
    }

    // A scene actor by scene GUID and scene-local id: it survives the actor being destroyed and created again.
    internal readonly record struct SceneActorKey(string Scene, string Actor);

    internal sealed class SceneUndoResolver : IUndoItemResolver
    {
        private readonly Dictionary<ulong, SceneActorKey> _known = new();

        // Keeps every member's key as of the last capture, so an actor removed since can still be referenced.
        public void Remember()
        {
            _known.Clear();
            foreach (EditorScene scene in SceneManager.Scenes)
                foreach ((ulong runtime, string id) in scene.Members)
                    _known[runtime] = new SceneActorKey(scene.Guid, id);
        }

        public object Stabilize(object item)
        {
            if (item is not ActorID actor)
                return item;
            if (SceneManager.SceneOf(actor) is { } scene && scene.IdOf(actor) is string id)
                return new SceneActorKey(scene.Guid, id);
            return _known.TryGetValue(actor.Value, out SceneActorKey known) ? known : item;
        }

        public object? Resolve(object stable) => stable switch
        {
            SceneActorKey key => SceneManager.Scenes.FirstOrDefault(s => s.Guid == key.Scene) is { } scene
                && scene.Members.FirstOrDefault(m => string.Equals(m.Value, key.Actor, StringComparison.OrdinalIgnoreCase)) is { Key: not 0 } member
                    ? new ActorID(member.Key)
                    : null,
            ActorID actor => ActorTree.GetName(actor).Length > 0 ? actor : null,
            GroupRef group => SceneManager.Resolve(group) is not null ? group : null,
            SceneRef scene => SceneManager.Resolve(scene) is not null ? scene : null,
            _ => stable,
        };

        public string NameOf(object item) => item switch
        {
            ActorID actor => ActorTree.GetName(actor) is { Length: > 0 } name ? name : "Actor",
            SceneActorKey key => Resolve(key) is ActorID actor ? NameOf(actor) : "Actor",
            AssetRef asset => asset.DisplayName,
            GroupRef group => SceneManager.Resolve(group)?.Group.Name ?? "Group",
            SceneRef scene => SceneManager.Resolve(scene)?.Name ?? "Scene",
            _ => item.ToString() ?? "Item",
        };
    }
}
