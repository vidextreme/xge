// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;

namespace xgEditor.CoreCLR
{
    internal enum AssetDropKind
    {
        None,
        Prefab,
        Archetype,
        Model,
        Material,
    }

    // Assets that can be dropped into a scene: prefabs, archetypes and models make actors (placeables); materials go
    // onto mesh actors.
    internal static class AssetPlacement
    {
        public static AssetDropKind KindOf(string path)
        {
            if (PrefabAsset.IsPrefab(path))
                return AssetDropKind.Prefab;
            if (ArchetypeAsset.IsArchetype(path))
                return AssetDropKind.Archetype;
            if (ModelEditorPanel.IsModel(path) || path.EndsWith(".xcp", StringComparison.OrdinalIgnoreCase))
                return AssetDropKind.Model;
            if (MaterialAsset.IsMaterial(path))
                return AssetDropKind.Material;
            return AssetDropKind.None;
        }

        public static bool IsPlaceable(AssetDropKind kind) => kind is AssetDropKind.Prefab or AssetDropKind.Archetype or AssetDropKind.Model;

        public static string? GuidOf(string path) => ProjectService.Assets?.GuidOf(path) ?? EngineAssets.GuidOf(path);

        // Why the asset can't be placed there (null = it can).
        public static string? BlockedReason(string path, ActorPlace place)
        {
            AssetDropKind kind = KindOf(path);
            if (!IsPlaceable(kind))
                return kind == AssetDropKind.Material ? "Drop a material on a mesh actor" : "Only prefabs, archetypes and models can be placed";
            if (PlayMode.IsActive)
                return "Stop play mode first";
            if (EngineAssets.IsInternal(path))
                return "Internal engine assets can't be placed";
            if (GuidOf(path) is not string guid)
                return $"{AssetNames.DisplayName(path)} isn't imported yet";
            if (place.IsLocked)
                return $"{place.Path} is locked";
            if (place.Parent is { } parent && ArchetypeDriver.IsCompositionActor(parent))
                return "Composition Actors don't take children here";
            if (kind == AssetDropKind.Prefab && PrefabInstances.PlaceBlockedReason(guid, place) is string why)
                return why;
            return null;
        }

        public static Actor? Create(string path, ActorPlace place) => KindOf(path) switch
        {
            AssetDropKind.Prefab => PrefabInstances.Place(path, place),
            AssetDropKind.Archetype => SceneManager.CreateFromArchetype(path, place),
            AssetDropKind.Model => SceneManager.CreateFromModel(path, place),
            _ => null,
        };
    }
}
