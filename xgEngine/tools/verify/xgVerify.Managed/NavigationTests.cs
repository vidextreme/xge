// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

internal static partial class Program
{
    private static void TestNavigationSettings()
    {
        NavigationProjectSettings defaults = NavigationProjectSettings.FromJSON(null);
        Check(defaults.AgentTypes.Count == 1 && defaults.AgentTypeName(0) == "Humanoid" && defaults.Areas.Count == 3 && defaults.AreaName(2) == "Jump" && defaults.Area(2)!.Cost == 2.0f, "defaults");
        NavigationProjectSettings settings = new();
        settings.AgentTypes.Add(new NavAgentTypeSettings { Id = settings.FreeAgentTypeId(), Name = "Cat", Radius = 0.15f, Height = 0.4f, StepHeight = 0.3f, MaxSlope = 60.0f });
        settings.Areas.Add(new NavAreaSettings { Id = settings.FreeAreaId(), Name = "Mud", Color = "#b07a3c", Cost = 4.0f });
        JsonObject root = new() { ["future"] = 1 };
        settings.WriteTo(root);
        NavigationProjectSettings read = NavigationProjectSettings.FromJSON(JsonNode.Parse(root.ToJsonString())!.AsObject());
        Check(read.AgentTypes.Count == 2 && read.AgentType(1) is { Name: "Cat", Radius: 0.15f, Height: 0.4f, StepHeight: 0.3f, MaxSlope: 60.0f }, "agent types round-trip");
        Check(read.Area(3) is { Name: "Mud", Color: "#b07a3c", Cost: 4.0f } && root["future"] is not null, "areas round-trip, unknown keys stay");
        read.AgentTypes.RemoveAt(0);
        Check(NavigationProjectSettings.FromJSON(read.ToConfigTable()).AgentTypes is [{ Id: 1 }] && read.FreeAgentTypeId() == 0, "removing a type keeps the others' IDs");
        JsonObject bad = new()
        {
            ["agentTypes"] = new JsonArray(new JsonObject { ["id"] = 5, ["radius"] = -2, ["maxSlope"] = 200 }, new JsonObject { ["id"] = 5 }, new JsonObject { ["id"] = 99 }, "x"),
            ["areas"] = new JsonArray(new JsonObject { ["id"] = 0, ["name"] = "Renamed", ["cost"] = 0.1 }, new JsonObject { ["id"] = 44 }, new JsonObject { ["id"] = 7, ["color"] = "red" }),
        };
        NavigationProjectSettings clamped = NavigationProjectSettings.FromJSON(bad);
        Check(clamped.AgentTypes is [{ Id: 5, Radius: 0.01f, MaxSlope: 89.0f, Name: "Agent Type 5" }], "bad agent types clamp, double and unknown IDs are left out");
        Check(clamped.Areas.Count == 4 && clamped.Area(0) is { Name: "Walkable", Cost: 1.0f } && clamped.Area(7) is { Name: "Area 7", Color: "#8f6fd8" }, "bad areas clamp, built-in names stay");
        Check(NavigationProjectSettings.NameProblem(" ", []) == "Enter a name." && NavigationProjectSettings.NameProblem("mud", ["Mud"]) == "This name is already used." && NavigationProjectSettings.NameProblem("Ice", ["Mud"]) is null, "names");
        Check(NavigationProjectSettings.Problem(new NavAgentTypeSettings { Name = "Tall", StepHeight = 2.0f }) == "Tall: Step must be lower than Height."
            && NavigationProjectSettings.Problem(new NavAreaSettings { Id = 4, Name = "Ice", Cost = 0.5f }) == "Ice: Cost must be 1 or more." && NavigationProjectSettings.Problem(new NavAreaSettings { Id = 1, Cost = 0.0f }) is null, "limits");
        for (int i = settings.FreeAreaId(); i >= 0; i = settings.FreeAreaId())
            settings.Areas.Add(new NavAreaSettings { Id = i, Name = "Area " + i });
        Check(settings.Areas.Count == NavigationProjectSettings.MaxAreas, "sixteen areas at most");
        GameSettingsData game = new() { NavigationJSON = read.ToConfigTable().ToJsonString() };
        Check(GameSettingsFile.Parse(GameSettingsFile.ToBytes(game)) == game && GameSettingsFile.Parse(GameSettingsFile.ToBytes(new GameSettingsData())).NavigationJSON.Length == 0, "the player's settings file keeps them");
    }

    private static void TestNavmeshAsset()
    {
        byte[] bytes = new byte[NavmeshAssets.HeaderSize + 16];
        BitConverter.TryWriteBytes(bytes, NavmeshAssets.Magic);
        BitConverter.TryWriteBytes(bytes.AsSpan(4), NavmeshAssets.Layout);
        bytes[^1] = 7;
        Check(NavmeshAssets.Problem(bytes) is null && NavmeshAssets.Problem(bytes.AsSpan(0, 20)) is not null && NavmeshAssets.Problem(new byte[200]) is not null, "the header is checked");
        bytes[4] = 9;
        Check(NavmeshAssets.Problem(bytes)!.StartsWith("Another version"), "another layout is named");
        bytes[4] = (byte)NavmeshAssets.Layout;
        string folder = Path.Combine(Path.GetTempPath(), "xgVerify.Navmesh." + Environment.ProcessId);
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "Level Navmesh.xnm");
            File.WriteAllBytes(path, bytes);
            AssetPipeline pipeline = new(folder);
            NavmeshAssets.Register(pipeline);
            Check(pipeline.CanImport(path) && NavmeshAssets.IsNavmesh("a/B.XNM") && !AssetMetaStore.IsEmbedded(path), "a navmesh imports and has a meta file of its own");
        }
        finally
        {
            Directory.Delete(folder, true);
        }
        Check(new[] { NavmeshAssets.RawExtension, NavmeshAssets.ProcessedExtension }.All(e => e != SceneDataAssets.RawExtension && e != SceneDataAssets.ProcessedExtension && e != MeshAssets.ProcessedExtension), "its data has extensions of its own");
    }

    private static void TestNavGrid()
    {
        NavGrid grid = new(8, 6);
        List<NavCell> path = new();
        Check(grid.FindPath(new(0, 0), new(5, 0), path, out float cost) && path.Count == 6 && cost == 5.0f && path[0] == new NavCell(0, 0) && path[^1] == new NavCell(5, 0), "a straight way");
        Check(grid.FindPath(new(0, 0), new(3, 3), path, out cost) && path.Count == 4 && MathF.Abs(cost - 3.0f * MathF.Sqrt(2.0f)) < 1e-4f, "diagonals cost their length");
        grid.AllowDiagonals = false;
        Check(grid.FindPath(new(0, 0), new(3, 3), path, out cost) && path.Count == 7 && cost == 6.0f, "without diagonals");
        grid.AllowDiagonals = true;
        for (int y = 0; y < 5; y++)
            grid.SetBlocked(4, y);
        Check(grid.FindPath(new(0, 0), new(7, 0), path) && path.Contains(new NavCell(4, 5)) && path.All(c => !grid.IsBlocked(c)), "around a wall");
        Check(!path.Zip(path.Skip(1)).Any(p => p.First.X != p.Second.X && p.First.Y != p.Second.Y && (grid.IsBlocked(new(p.First.X, p.Second.Y)) || grid.IsBlocked(new(p.Second.X, p.First.Y)))), "corners aren't cut");
        grid.SetBlocked(4, 5);
        Check(!grid.FindPath(new(0, 0), new(7, 0), path) && path.Count == 0 && !grid.FindPath(new(0, 0), new(4, 2), path) && !grid.FindPath(new(0, 0), new(9, 9), path), "no way");
        grid.SetBlocked(4, 5, false);
        grid[4, 5] = 10.0f;
        Check(grid.FindPath(new(3, 5), new(5, 5), path, out cost) && cost == 11.0f, "a cell's cost is paid to step on it");
        NavGrid cheap = new(9, 3);
        for (int x = 0; x < 9; x++)
            cheap[x, 0] = 0.1f;
        Check(cheap.FindPath(new(0, 1), new(8, 1), path, out cost) && path.Any(c => c.Y == 0) && cost < 8.0f, "costs below 1 are still the cheapest way");
        Dictionary<NavCell, float> cells = new();
        NavGrid open = new(20, 20) { AllowDiagonals = false };
        open.FindReachable(new(10, 10), 3.0f, cells);
        Check(cells.Count == 25 && cells[new(10, 10)] == 0.0f && cells[new(13, 10)] == 3.0f && !cells.ContainsKey(new(12, 12)), "a unit's moves");
        Random random = new(5);
        int wrong = 0;
        for (int round = 0; round < 200; round++)
        {
            NavGrid map = new(12, 12);
            for (int i = 0; i < 144; i++)
                map[i % 12, i / 12] = random.Next(4) == 0 ? 0.0f : 0.5f + random.NextSingle() * 4.0f;
            NavCell from = new(random.Next(12), random.Next(12)), to = new(random.Next(12), random.Next(12));
            bool found = map.FindPath(from, to, path, out cost);
            map.FindReachable(from, 1.0e6f, cells);
            bool reachable = cells.TryGetValue(to, out float least);
            wrong += found != reachable || found && MathF.Abs(cost - least) > 1e-3f ? 1 : 0;
        }
        Check(wrong == 0, $"FindPath is as cheap as a full search on 200 random maps ({wrong} differ)");
    }
}
