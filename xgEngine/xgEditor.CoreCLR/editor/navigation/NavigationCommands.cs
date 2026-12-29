// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using xg;
using xg.editor;
using xg.imui;
using xg.math;

[assembly: ToolCategory("Navigation", Icon = "SceneGrid", Priority = 21, Tooltip = "Ground that agents find their way on")]
[assembly: ToolGroup("Navigation", "Navmesh", Width = 170.0f, Priority = 0, Tooltip = "Bake the ground agents walk on")]
[assembly: ToolGroup("Navigation", "Show", Width = 170.0f, Priority = 1, Tooltip = "What navigation draws in the Scene view")]
[assembly: ToolGroup("Navigation", "Create", Width = 170.0f, Priority = 2, Tooltip = "Add navigation to the scene")]

namespace xgEditor.CoreCLR
{
    // Tools ribbon > Navigation.
    public static class NavigationCommands
    {
        [ToolButton("Bake", Category = "Navigation", Group = "Navmesh", Icon = nameof(Icon.SceneGrid), Priority = 0, Validate = nameof(CanBake),
            Tooltip = "Bakes the Nav Surfaces of the open scenes")]
        public static void Bake()
        {
            foreach (ActorID surface in NavigationBaker.Surfaces())
                NavigationBaker.Start(surface);
        }

        [ToolButton("Clear", Category = "Navigation", Group = "Navmesh", Icon = nameof(Icon.Trash), Priority = 1, Validate = nameof(CanBake),
            Tooltip = "Takes the navmeshes off the Nav Surfaces of the open scenes. Their files stay")]
        public static void Clear()
        {
            foreach (ActorID surface in NavigationBaker.Surfaces())
                NavigationBaker.Clear(surface);
        }

        [ToolButton("Navigation Settings...", Category = "Navigation", Group = "Navmesh", Icon = nameof(Icon.Settings), Priority = 2, Tooltip = "Agent types and areas, in Project Settings")]
        public static void Settings() => ProjectSettingsDialog.Open("Navigation");

        [ToolToggle("Show Navmesh", Category = "Navigation", Group = "Show", Icon = nameof(Icon.SceneGrid), Priority = 0, State = nameof(ShowsNavmesh), Tooltip = "The ground agents walk on, in the colours of its areas")]
        public static bool Navmesh(bool on) => Show(NavigationOverlays.Navmesh, on);

        [ToolToggle("Show Tiles", Category = "Navigation", Group = "Show", Icon = nameof(Icon.Blocks), Priority = 1, State = nameof(ShowsTiles), Tooltip = "The squares a navmesh is baked in")]
        public static bool Tiles(bool on) => Show(NavigationOverlays.Tiles, on);

        [ToolToggle("Show Links", Category = "Navigation", Group = "Show", Icon = nameof(Icon.Link), Priority = 2, State = nameof(ShowsLinks), Tooltip = "Every Nav Link. A red one has an end that isn't on the navmesh")]
        public static bool Links(bool on) => Show(NavigationOverlays.Links, on);

        [ToolToggle("Show Paths", Category = "Navigation", Group = "Show", Icon = nameof(Icon.Move), Priority = 3, State = nameof(ShowsPaths), Tooltip = "The path of each selected agent")]
        public static bool Paths(bool on) => Show(NavigationOverlays.Paths, on);

        [ToolButton("Create Nav Surface", Category = "Navigation", Group = "Create", Icon = nameof(Icon.SceneGrid), Priority = 0, Tooltip = "Ground for one agent type, baked from the colliders")]
        public static void CreateSurface() => Create<NavSurface>("Nav Surface");

        [ToolButton("Create Nav Agent", Category = "Navigation", Group = "Create", Icon = nameof(Icon.Actor), Priority = 1, Tooltip = "An actor that finds its way over the navmesh")]
        public static void CreateAgent() => Create<NavAgent>("Nav Agent");

        [ToolButton("Create Nav Link", Category = "Navigation", Group = "Create", Icon = nameof(Icon.Link), Priority = 2, Tooltip = "A jump, a drop or a ladder between two points")]
        public static void CreateLink() => Create<NavLink>("Nav Link");

        [ToolButton("Create Nav Obstacle", Category = "Navigation", Group = "Create", Icon = nameof(Icon.Blocks), Priority = 3, Tooltip = "Cuts a hole in the navmesh while the game runs")]
        public static void CreateObstacle() => Create<NavObstacle>("Nav Obstacle");

        [ToolButton("Create Nav Area", Category = "Navigation", Group = "Create", Icon = nameof(Icon.Rect), Priority = 4, Tooltip = "Ground that costs more, or that agents never enter")]
        public static void CreateArea() => Create<NavArea>("Nav Area");

        [ToolValidator]
        public static ToolUsability CanBake() => NavigationBaker.Blocked is null && !NavigationBaker.IsAnyBaking && NavigationBaker.Surfaces().Any() ? ToolUsability.Usable : ToolUsability.Unusable;

        public static bool ShowsNavmesh() => NavigationGizmos.Shows(NavigationOverlays.Navmesh);
        public static bool ShowsTiles() => NavigationGizmos.Shows(NavigationOverlays.Tiles);
        public static bool ShowsLinks() => NavigationGizmos.Shows(NavigationOverlays.Links);
        public static bool ShowsPaths() => NavigationGizmos.Shows(NavigationOverlays.Paths);

        private static bool Show(NavigationOverlays overlay, bool on)
        {
            NavigationGizmos.Shown = on ? NavigationGizmos.Shown | overlay : NavigationGizmos.Shown & ~overlay;
            return on;
        }

        private static void Create<T>(string name) where T : Component, new()
        {
            if (SceneManager.CreateActor(name, SceneManager.CurrentPlace()) is not { } actor)
                return;
            actor.AddTransform();
            actor.AddComponent<T>();
            SceneManager.Touch(SceneManager.SceneOf(actor.ID));
            SceneCommands.Select(actor);
        }
    }
}
