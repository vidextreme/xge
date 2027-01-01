// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

internal static partial class Program
{
    private static JsonObject PrefabValue(string type, JsonNode? value) => new() { ["type"] = type, ["value"] = value };

    private static PrefabAsset PrefabWithRoot(string name, out string guid, out SceneActorAsset root)
    {
        guid = AssetMeta.NewGuid();
        root = new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = name, HasTransform = true };
        PrefabAsset prefab = new() { Meta = new JsonObject { ["guid"] = guid, ["tags"] = new JsonArray() }, Root = root.Id };
        prefab.Actors.Add(root);
        return prefab;
    }

    private static PrefabInstanceAsset Nest(PrefabAsset owner, string parent, string prefab, string name = "")
    {
        PrefabInstanceAsset instance = new() { Id = AssetMeta.NewGuid(), Prefab = prefab, Parent = parent, Name = name };
        owner.Instances.Add(instance);
        return instance;
    }

    private static void TestPrefabAsset()
    {
        PrefabAsset barrel = PrefabWithRoot("Barrel", out string barrelGuid, out SceneActorAsset barrelRoot);
        SceneComponentAsset gun = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Gun, Game" };
        gun.Fields["Damage"] = PrefabValue("System.Single", 5);
        gun.Fields["Offset"] = PrefabValue("xg.Vector2", new JsonObject { ["x"] = 0, ["y"] = 1 });
        barrelRoot.Components.Add(gun);

        PrefabAsset turret = PrefabWithRoot("Turret", out string turretGuid, out SceneActorAsset turretRoot);
        SceneComponentAsset health = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Health, Game" };
        health.Fields["MaxHealth"] = PrefabValue("System.Single", 100);
        health.Fields["Team"] = PrefabValue("System.String", "red");
        turretRoot.Components.Add(health);
        SceneActorAsset head = new() { Id = SceneAsset.NewActorId(), Name = "Head", Parent = turretRoot.Id };
        SceneActorAsset antenna = new() { Id = SceneAsset.NewActorId(), Name = "Antenna", Parent = head.Id };
        turret.Actors.Add(antenna);
        turret.Actors.Add(head);
        PrefabInstanceAsset barrelL = Nest(turret, head.Id, barrelGuid, "Barrel L");
        barrelL.HasTransform = true;
        barrelL.Position = new[] { -0.5f, 0.0f, 1.0f };
        barrelL.Overrides.Add(PrefabOverride.SetField(barrelRoot.Id, gun.Id, "Damage", PrefabValue("System.Single", 7)));
        turret.Parameters.Add(new PrefabFieldRef { Target = turretRoot.Id, Component = health.Id, Field = "MaxHealth" });
        turret.Locked.Add(new PrefabFieldRef { Target = turretRoot.Id, Component = health.Id, Field = "Team" });
        turret.Extra["future"] = new JsonObject { ["x"] = 1 };

        string json = turret.ToJSON();
        PrefabAsset parsed = PrefabAsset.Parse(json);
        Check(parsed.SameAs(turret) && json.EndsWith("\r\n") && json.Contains("\"meta\"") && parsed.Guid == turretGuid, "prefab JSON round trip with the embedded meta");
        Check(parsed.Extra["future"] is not null && parsed.Instances[0].Overrides[0].Field == "Damage" && parsed.Instances[0].Position[0] == -0.5f, "unknown keys, nested instances and their overrides round trip");
        Check(parsed.Validate().Count == 0, "a well-formed prefab validates");
        Check(turret.Dependencies().SequenceEqual(new[] { barrelGuid }), "nested instances are dependencies");

        PrefabAsset broken = turret.Clone();
        broken.Find(turretRoot.Id)!.Parent = head.Id;
        Check(broken.Validate().Any(e => e.Contains("root actor has a parent")), "a root with a parent fails validation");
        broken = turret.Clone();
        broken.Actors.Add(new SceneActorAsset { Id = head.Id, Name = "Copy", Parent = turretRoot.Id });
        Check(broken.Validate().Any(e => e.Contains("used twice")), "duplicate actor ids fail validation");

        PrefabLibrary library = new();
        library.Add(barrelGuid, "Barrel", barrel);
        library.Add(turretGuid, "Turret", turret);

        string barrelPath = barrelL.Id + "/" + barrelRoot.Id;
        SceneComponentAsset spot = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Spotlight, Game" };
        List<PrefabOverride> placed = new()
        {
            PrefabOverride.SetField(turretRoot.Id, health.Id, "MaxHealth", PrefabValue("System.Single", 150)),
            PrefabOverride.SetField(turretRoot.Id, health.Id, "Team", PrefabValue("System.String", "blue")),
            PrefabOverride.SetField(barrelPath, gun.Id, "Damage", PrefabValue("System.Single", 9)),
            PrefabOverride.SetField(barrelPath, gun.Id, "Offset.y", 2),
            PrefabOverride.SetField(turretRoot.Id, "ffffffffffffffff", "MaxHealth", PrefabValue("System.Single", 1)),
            new() { Op = PrefabOps.RemoveActor, Target = antenna.Id },
            new() { Op = PrefabOps.Add, Target = head.Id, NewComponent = spot },
            new() { Op = PrefabOps.RemoveActor, Target = turretRoot.Id },
            new() { Op = PrefabOps.Rename, Target = head.Id, Name = "Dome" },
        };
        PrefabResolved resolved = PrefabResolver.Resolve(turretGuid, library, placed);
        Check(resolved.Errors.Count == 0 && resolved.Root == turretRoot.Id, "a resolve without problems");
        List<string> order = resolved.Actors.Select(a => a.Path).ToList();
        Check(order.IndexOf(turretRoot.Id) < order.IndexOf(head.Id) && order.IndexOf(head.Id) < order.IndexOf(antenna.Id) && order.IndexOf(head.Id) < order.IndexOf(barrelPath), "resolved actors come parents first");
        PrefabResolvedActor barrelActor = resolved.Find(barrelPath)!;
        Check(barrelActor.Name == "Barrel L" && barrelActor.Parent == head.Id && barrelActor.Actor.Position[0] == -0.5f && barrelActor.Instance == barrelL.Id, "a nested root takes the instance's name, parent and transform");
        Check(resolved.Chain(turretRoot.Id, health.Id, "MaxHealth").Select(v => (v.Layer, v.Value?["value"]?.GetValue<int>())).SequenceEqual(new (PrefabLayer, int?)[] { (PrefabLayer.Base, 100), (PrefabLayer.Instance, 150) }), "an instance override keeps the base value in its chain");
        Check(resolved.Chain(barrelPath, gun.Id, "Damage").Select(v => v.Layer).SequenceEqual(new[] { PrefabLayer.Base, PrefabLayer.Nested, PrefabLayer.Instance })
            && resolved.Chain(barrelPath, gun.Id, "Damage")[1].Prefab == turretGuid, "nested and instance layers stack on a nested field");
        Check(barrelActor.Component(gun.Id)!.Fields["Offset"]!["value"]!["y"]!.GetValue<int>() == 2 && resolved.LayerOf(barrelPath, gun.Id, "Offset.y") == PrefabLayer.Instance, "a sub-field path sets inside the value");
        Check(resolved.LayerOf(turretRoot.Id, health.Id, "Team") is null && resolved.Find(turretRoot.Id)!.Component(health.Id)!.Fields["Team"]!["value"]!.GetValue<string>() == "red", "a locked field keeps its value");
        Check(resolved.Refused.Count == 2 && resolved.Refused.Any(r => r.Reason == "locked") && resolved.Refused.Any(r => r.Reason.Contains("root")), "locked fields and removing the root are refused");
        Check(resolved.Orphaned.Count == 1 && resolved.Orphaned[0].Reason == "missing component", "an override of a missing component is orphaned");
        Check(resolved.Find(antenna.Id)!.Removed && resolved.Find(antenna.Id)!.RemovedBy == PrefabLayer.Instance && resolved.Live.All(a => a.Path != antenna.Id), "a removed actor stays as a ghost");
        Check(resolved.Find(head.Id)!.Name == "Dome" && resolved.Find(head.Id)!.ComponentOrigins[spot.Id].Layer == PrefabLayer.Instance, "rename and added components");
        Check(resolved.IsParameter(turretRoot.Id, health.Id, "MaxHealth") && resolved.IsLocked(turretRoot.Id, health.Id, "Team"), "parameters and locks carry through");

        static string TreeText(IEnumerable<SceneActorAsset> actors)
        {
            SceneAsset tree = new();
            tree.Actors.AddRange(actors.OrderBy(a => a.Id, StringComparer.Ordinal));
            return tree.ContentJSON();
        }
        PrefabResolved baseline = PrefabResolver.Resolve(turretGuid, library);
        List<PrefabOverride> diff = PrefabDiff.Compute(baseline, PrefabDiff.LiveTree(resolved));
        Check(TreeText(PrefabDiff.LiveTree(PrefabResolver.Resolve(turretGuid, library, diff))) == TreeText(PrefabDiff.LiveTree(resolved)), "the diff of a resolved instance rebuilds the same tree");
        Check(diff.Count(o => o.Op == PrefabOps.Set) == 3 && diff.Any(o => o.Op == PrefabOps.RemoveActor) && diff.Any(o => o.Op == PrefabOps.Add) && diff.Any(o => o.Op == PrefabOps.Rename), "the diff holds only what changed");
        Check(PrefabDiff.Compute(baseline, PrefabDiff.LiveTree(baseline)).Count == 0, "an untouched instance has no overrides");

        List<SceneActorAsset> hidden = PrefabDiff.LiveTree(baseline);
        hidden.First(a => a.Id == antenna.Id).Active = false;
        List<PrefabOverride> activeDiff = PrefabDiff.Compute(baseline, hidden);
        Check(activeDiff.Count == 1 && activeDiff[0].Op == PrefabOps.Active && PrefabOverride.ActiveValue(activeDiff[0]) == false, "an inactive actor diffs as one active override");
        PrefabOverride activeRound = PrefabOverride.Parse(JsonNode.Parse(activeDiff[0].ToJSON().ToJsonString())!.AsObject());
        Check(activeRound.Op == PrefabOps.Active && PrefabOverride.ActiveValue(activeRound) == false, "the active override round trips");
        Check(!PrefabResolver.Resolve(turretGuid, library, activeDiff).Find(antenna.Id)!.Actor.Active, "the active override applies");

        SceneActorAsset sleeper = new() { Id = SceneAsset.NewActorId(), Name = "Sleeper", Active = false };
        SceneAsset activeScene = new();
        activeScene.Actors.Add(sleeper);
        activeScene.Actors.Add(new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = "Awake" });
        string activeJSON = activeScene.ContentJSON();
        SceneAsset activeParsed = SceneAsset.Parse(activeJSON);
        Check(activeJSON.Split("\"active\"").Length == 2 && !activeParsed.Actors[0].Active && activeParsed.Actors[1].Active, "scenes save active only when false and read it back");

        const NodeTraits first = (NodeTraits)(1u << 8);
        const NodeTraits last = (NodeTraits)(1u << 31);
        List<SceneActorAsset> marked = PrefabDiff.LiveTree(baseline);
        SceneActorAsset markedAntenna = marked.First(a => a.Id == antenna.Id);
        markedAntenna.Traits = first | NodeTraits.IgnoreNavigation;
        markedAntenna.Layer = 5;
        marked.First(a => a.Id == turretRoot.Id).Traits = last;
        marked.First(a => a.Id == turretRoot.Id).Layer = 2;
        List<PrefabOverride> markedDiff = PrefabDiff.Compute(baseline, marked);
        Check(markedDiff.Count(o => o.Op == PrefabOps.Trait) == 3 && markedDiff.Count(o => o.Op == PrefabOps.Layer) == 2 && markedDiff.Count == 5, "each trait is one override and the layer one, the root's too");
        List<PrefabOverride> markedRound = PrefabOverride.ParseList(JsonNode.Parse(PrefabOverride.ListJSON(markedDiff).ToJsonString()));
        PrefabResolved markedResolved = PrefabResolver.Resolve(turretGuid, library, markedRound);
        Check(TreeText(PrefabDiff.LiveTree(markedResolved)) == TreeText(marked) && markedResolved.Find(turretRoot.Id)!.Actor is { Traits: last, Layer: 2 }, "trait and layer overrides round trip and apply");
        PrefabOverride flipped = PrefabOverride.SetTrait(antenna.Id, 8, false);
        PrefabApply.Merge(markedRound, flipped);
        Check(markedRound.Count == 5 && PrefabResolver.Resolve(turretGuid, library, markedRound).Find(antenna.Id)!.Actor is { Traits: NodeTraits.IgnoreNavigation, Layer: 5 }, "a later override of one trait replaces only that one");
        PrefabAsset markedTurret = PrefabAsset.Parse(turret.ToJSON());
        Check(markedDiff.All(o => PrefabApply.Apply(markedTurret, o) is null) && markedTurret.Find(antenna.Id) is { Traits: first | NodeTraits.IgnoreNavigation, Layer: 5 } && markedTurret.Find(turretRoot.Id) is { Traits: last, Layer: 2 }, "they apply to the prefab");
        List<PrefabOverride> bad = new() { PrefabOverride.SetTrait(antenna.Id, 0, true), PrefabOverride.SetTrait(antenna.Id, 1, true), PrefabOverride.SetTrait(antenna.Id, 3, true), new() { Op = PrefabOps.Trait, Target = antenna.Id, Field = "x", Value = JsonValue.Create(true) }, PrefabOverride.SetLayer(antenna.Id, 32) };
        PrefabResolved badResolved = PrefabResolver.Resolve(turretGuid, library, bad);
        Check(badResolved.Orphaned.Count == 5 && badResolved.Find(antenna.Id)!.Actor is { Traits: NodeTraits.None, Layer: 0 }, "overrides of the engine's own bits and unknown layers don't apply");

        SceneAsset traitScene = new();
        traitScene.Actors.Add(new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = "Marked", Traits = first | last, Layer = 31 });
        traitScene.Actors.Add(new SceneActorAsset { Id = SceneAsset.NewActorId(), Name = "Plain" });
        string traitJSON = traitScene.ContentJSON();
        SceneAsset traitParsed = SceneAsset.Parse(traitJSON);
        Check(traitJSON.Split("\"traits\"").Length == 2 && traitJSON.Split("\"layer\"").Length == 2 && traitParsed.Actors[0] is { Traits: first | last, Layer: 31, Extra.Count: 0 }
            && traitParsed.Actors[1] is { Traits: NodeTraits.None, Layer: 0 } && traitParsed.ContentJSON() == traitJSON, "scenes save traits and the layer only when set and read them back");
        JsonArray runtime = Prefab.FromJSON(new JsonArray(SceneData.FromActors(traitScene.Actors).Actors.Select(a => (JsonNode)a.DeepClone()).ToArray())).ToJSON();
        Check(runtime[0]!["traits"]!.GetValue<uint>() == (uint)(first | last) && runtime[0]!["layer"]!.GetValue<uint>() == 31 && runtime[1]!["traits"] is null && runtime[1]!["layer"] is null, "built scenes and prefabs carry them");

        static JsonObject OldCollider(string type, uint layer) => new() { ["id"] = SceneAsset.NewComponentId(), ["type"] = $"xg.{type}, xgSharedKit.Managed", ["fields"] = new JsonObject(),
            ["data"] = new JsonArray(new JsonObject { ["Radius"] = PrefabValue("System.Single", 1), ["Layer"] = PrefabValue("System.UInt32", layer) }) };
        static JsonObject OldActor(params JsonObject[] components) => new() { ["id"] = SceneAsset.NewActorId(), ["name"] = "Old", ["components"] = new JsonArray(components) };
        SceneActorAsset oldBoth = SceneAsset.ParseActor(OldActor(OldCollider("ColliderMesh", 4), OldCollider("ColliderShape", 3)));
        Check(oldBoth.Layer == 3 && oldBoth.Components.All(c => !c.Data[0].ContainsKey("Layer") && c.Data[0].ContainsKey("Radius")), "a collider's layer in an older file becomes the actor's, the shape's first");
        Check(SceneAsset.ParseActor(OldActor(OldCollider("ColliderMesh", 4))).Layer == 4 && SceneAsset.ParseActor(OldActor(OldCollider("ColliderMesh", 4), OldCollider("ColliderShape", 0))).Layer == 0, "the mesh's counts only without a shape");
        JsonObject oldNewer = OldActor(OldCollider("ColliderShape", 3));
        oldNewer["layer"] = 7;
        Check(SceneAsset.ParseActor(oldNewer).Layer == 7 && SceneAsset.ActorJSON(oldBoth)["layer"]!.GetValue<uint>() == 3, "the actor's own layer wins");
        oldBoth.Layer = 0;
        Check(SceneAsset.ParseActor(SceneAsset.ActorJSON(oldBoth)).Layer == 0, "back on Default it stays there");
        Check(Prefab.FromJSON(new JsonArray(OldActor(OldCollider("ColliderShape", 3)))).ToJSON()[0]!["layer"]!.GetValue<uint>() == 3, "older built files give it too");
        PrefabAsset oldPrefab = PrefabWithRoot("Crate", out string oldGuid, out SceneActorAsset oldRoot);
        oldRoot.Components.Add(SceneAsset.ParseComponent(OldCollider("ColliderShape", 2)));
        oldPrefab = PrefabAsset.Parse(oldPrefab.ToJSON());
        library.Add(oldGuid, "Crate", oldPrefab);
        PrefabOverride oldSet = PrefabOverride.SetField(oldRoot.Id, oldRoot.Components[0].Id, "data[0].Layer", PrefabValue("System.UInt32", 6));
        PrefabResolved oldPlaced = PrefabResolver.Resolve(oldGuid, library, new List<PrefabOverride> { oldSet });
        List<PrefabOverride> oldDiff = PrefabDiff.Compute(PrefabResolver.Resolve(oldGuid, library), PrefabDiff.LiveTree(oldPlaced));
        Check(oldPrefab.Actors[0].Layer == 2 && oldPlaced.Orphaned.Count == 0 && oldPlaced.Find(oldRoot.Id)!.Actor.Layer == 6 && oldDiff.Count == 1 && oldDiff[0].Op == PrefabOps.Layer, "an older override of a collider's layer becomes a layer override");

        List<SceneActorAsset> edited = PrefabDiff.LiveTree(baseline);
        SceneActorAsset liveHead = edited.First(a => a.Id == head.Id);
        liveHead.HasTransform = true;
        liveHead.Position = new[] { 0.0f, 2.0f, 0.0f };
        edited.First(a => a.Id == antenna.Id).Parent = turretRoot.Id;
        SceneComponentAsset renderer = new() { Id = SceneAsset.NewComponentId(), Type = "xg.MeshRenderer, xgSharedKit.Managed" };
        renderer.Data.Add(new JsonObject { ["Material"] = PrefabValue("xg.AssetReference", "a") });
        SceneActorAsset extra = new() { Id = SceneAsset.NewActorId(), Name = "Light", Parent = head.Id };
        extra.Components.Add(renderer);
        edited.Add(extra);
        List<PrefabOverride> moved = PrefabDiff.Compute(baseline, edited);
        Check(moved.Any(o => o.Op == PrefabOps.Reparent) && moved.Any(o => o.Component == PrefabResolved.TransformComponent && o.Field == "position") && moved.Any(o => o.Op == PrefabOps.AddActor),
            "moves, transforms and added actors are found");
        Check(TreeText(PrefabDiff.LiveTree(PrefabResolver.Resolve(turretGuid, library, moved))) == TreeText(edited), "they rebuild the edited tree");
        string extraPath = extra.Id;
        renderer.Data[0]["Material"] = PrefabValue("xg.AssetReference", "b");
        PrefabResolved withExtra = PrefabResolver.Resolve(turretGuid, library, moved);
        List<SceneActorAsset> again = PrefabDiff.LiveTree(withExtra);
        again.First(a => a.Id == extraPath).Components[0].Data[0]["Material"] = PrefabValue("xg.AssetReference", "c");
        List<PrefabOverride> dataDiff = PrefabDiff.Compute(withExtra, again);
        Check(dataDiff.Count == 1 && dataDiff[0].Field == "data[0].Material", "data elements diff per field");
        Check(PrefabResolver.Resolve(turretGuid, library, moved.Concat(dataDiff).ToList()).Find(extraPath)!.Component(renderer.Id)!.Data[0]["Material"]!["value"]!.GetValue<string>() == "c", "a data field override applies");

        PrefabLibrary applyLibrary = new();
        applyLibrary.Add(barrelGuid, "Barrel", barrel);
        PrefabAsset appliedTurret = turret.Clone();
        Check(diff.Concat(moved).All(o => PrefabApply.Apply(appliedTurret, o) is null || o.Op == PrefabOps.Reparent), "an instance's overrides apply to its prefab");
        applyLibrary.Add(turretGuid, "Turret", appliedTurret);
        PrefabResolved afterApply = PrefabResolver.Resolve(turretGuid, applyLibrary);
        Check(afterApply.Find(barrelPath)!.Component(gun.Id)!.Fields["Damage"]!["value"]!.GetValue<int>() == 9 && appliedTurret.Instances[0].Overrides.Count(o => o.Field == "Damage") == 1,
            "a nested field applies into the nested instance's overrides, replacing the older one");
        Check(afterApply.Find(antenna.Id) is null && afterApply.Find(head.Id)!.Name == "Dome" && afterApply.Find(extra.Id)?.Parent == head.Id
            && afterApply.Find(head.Id)!.Actor.Position[1] == 2.0f && afterApply.Find(turretRoot.Id)!.Component(health.Id)!.Fields["MaxHealth"]!["value"]!.GetValue<int>() == 150,
            "own-content overrides change the prefab's actors");
        Check(PrefabApply.Apply(appliedTurret, new PrefabOverride { Op = PrefabOps.RemoveActor, Target = turretRoot.Id }) is not null, "the root can't be removed by an apply");

        PrefabAsset heavy = new() { Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid() }, Base = turretGuid };
        string heavyGuid = heavy.Guid;
        SceneActorAsset shield = new() { Id = SceneAsset.NewActorId(), Name = "Shield" };
        heavy.Overrides.Add(PrefabOverride.SetField(turretRoot.Id, health.Id, "MaxHealth", PrefabValue("System.Single", 140)));
        heavy.Overrides.Add(new PrefabOverride { Op = PrefabOps.AddActor, Parent = turretRoot.Id, Actor = shield });
        heavy.Overrides.Add(new PrefabOverride { Op = PrefabOps.Reparent, Target = turretRoot.Id, Parent = head.Id });
        string heavyJSON = heavy.ToJSON();
        Check(PrefabAsset.Parse(heavyJSON).SameAs(heavy) && heavyJSON.Contains("\"base\"") && heavy.Validate().Count == 0, "a variant round trips and validates");
        Check(heavy.Dependencies().SequenceEqual(new[] { turretGuid }), "a variant depends on its base");
        library.Add(heavyGuid, "Turret_Heavy", heavy);
        PrefabResolved variant = PrefabResolver.Resolve(heavyGuid, library, new[] { PrefabOverride.SetField(turretRoot.Id, health.Id, "MaxHealth", PrefabValue("System.Single", 200)) });
        Check(variant.Chain(turretRoot.Id, health.Id, "MaxHealth").Select(v => v.Layer).SequenceEqual(new[] { PrefabLayer.Base, PrefabLayer.Variant, PrefabLayer.Instance }), "a variant chain is base, variant, instance");
        Check(variant.Find(shield.Id) is { Layer: PrefabLayer.Variant } added && added.Parent == turretRoot.Id && added.Prefab == heavyGuid, "a variant's added actor is in the Variant layer");
        Check(variant.Refused.Count == 1 && variant.Root == turretRoot.Id, "a variant can't move the base's root");

        SceneActorAsset instanceActor = new() { Id = SceneAsset.NewActorId(), Name = "Turret (2)", HasTransform = true };
        PrefabLink link = new() { Guid = turretGuid };
        link.Overrides.AddRange(placed);
        link.WriteTo(instanceActor);
        SceneAsset scene = new();
        scene.Actors.Add(instanceActor);
        PrefabLink? reread = PrefabLink.Of(SceneAsset.Parse(scene.ToJSON()).Actors[0]);
        Check(reread is not null && reread.Guid == turretGuid && reread.Overrides.Count == placed.Count && reread.Overrides[6].NewComponent?.Id == spot.Id, "a scene instance keeps its link and overrides");
        string member = PrefabLink.MemberId(instanceActor.Id, barrelPath);
        Check(member.Length == 32 && AssetMeta.IsValidGuid(member) && member == PrefabLink.MemberId(instanceActor.Id.ToUpperInvariant(), barrelPath)
            && member != PrefabLink.MemberId(instanceActor.Id, head.Id), "member ids are stable 32-hex hashes of instance and path");
    }

    private static float Num(JsonNode? node) => float.Parse(node!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<int> AwaitTwice(xg.Operation<int> first, xg.Operation<int> second) => await first + await second;

    private static void TestOperations()
    {
        xg.Operation<int> ready = xg.Operation.FromResult(4);
        Check(ready.IsDone && ready.Status == xg.OperationStatus.Succeeded && ready.Progress == 1.0f && ready.GetAwaiter().GetResult() == 4, "a finished operation");
        Task<int> sum = AwaitTwice(ready, xg.Operation.FromResult(5));
        Check(sum.IsCompleted && sum.Result == 9, "awaiting finished operations continues at once");

        xg.Operation<int> failed = xg.Operation.FromError<int>("no file");
        bool threw = false;
        try
        {
            failed.GetAwaiter().GetResult();
        }
        catch (InvalidOperationException e)
        {
            threw = e.Message == "no file";
        }
        Check(threw && failed.Error == "no file", "awaiting a failed operation throws its error");

        xg.Operation<int> pending = (xg.Operation<int>)Activator.CreateInstance(typeof(xg.Operation<int>), nonPublic: true)!;
        int completed = 0;
        pending.Completed += _ => completed++;
        Task<int> waiting = AwaitTwice(pending, xg.Operation.FromResult(1));
        Check(!waiting.IsCompleted && !pending.IsDone, "an await waits for a running operation");
        pending.Cancel();
        Check(pending.Status == xg.OperationStatus.Canceled && pending.CancellationToken.IsCancellationRequested && waiting.IsCanceled && completed == 1,
            "cancel ends it, resumes the awaiter with OperationCanceledException and raises Completed");
        pending.Cancel();
        Check(completed == 1, "a finished operation ignores Cancel");

        xg.Operation<int> dropped = (xg.Operation<int>)Activator.CreateInstance(typeof(xg.Operation<int>), nonPublic: true)!;
        bool resumed = false;
        dropped.Completed += _ => resumed = true;
        Task<int> orphan = AwaitTwice(dropped, xg.Operation.FromResult(1));
        typeof(xg.Operation).GetMethod("DropAll", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.Invoke(null, null);
        Check(dropped.Status == xg.OperationStatus.Canceled && !resumed && !orphan.IsCompleted, "a module shutdown cancels running operations without resuming their awaiters");

        xg.Operation<xg.Prefab> none = xg.Prefab.LoadAsync(default(xg.ResourceGUID));
        Check(none.Status == xg.OperationStatus.Failed, "LoadAsync of no prefab fails");
    }

    private struct HiddenData
    {
        public float Speed;

        [xg.HideInInspector]
        public float Time;
    }

    private static void TestHiddenFields()
    {
        HiddenData data = new() { Speed = 2.0f, Time = 5.0f };
        JsonObject captured = xg.ReloadState.CaptureFields(data);
        Check(captured.ContainsKey("Speed") && !captured.ContainsKey("Time"), "hidden fields are not captured");
        captured["Time"] = PrefabValue("System.Single", 9);
        captured["Gone"] = PrefabValue("System.Single", 1);
        object boxed = new HiddenData();
        List<string> skipped = xg.ReloadState.ApplyFields(boxed, captured);
        HiddenData read = (HiddenData)boxed;
        Check(read.Speed == 2.0f && read.Time == 0.0f, "a saved hidden field is not applied");
        Check(skipped.Count == 1 && skipped[0].StartsWith("HiddenData.Gone"), "only removed fields are reported, not hidden ones");
    }

    private static JsonObject RefValue(string id) => PrefabValue("xg.ActorRef", new JsonObject { ["$actorRef"] = id });

    private static string? RefOf(JsonObject actor, int component, string field) =>
        (actor["components"]?[component]?["fields"]?[field]?["value"]?["$actorRef"] as JsonValue)?.ToString();

    private static void TestPrefabData()
    {
        PrefabAsset barrel = PrefabWithRoot("Barrel", out string barrelGuid, out SceneActorAsset barrelRoot);
        SceneComponentAsset gun = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Gun, Game" };
        gun.Fields["Damage"] = PrefabValue("System.Single", 5);
        gun.Fields["Owner"] = RefValue(barrelRoot.Id);
        barrelRoot.Components.Add(gun);

        PrefabAsset turret = PrefabWithRoot("Turret", out string turretGuid, out SceneActorAsset turretRoot);
        turretRoot.Position = new[] { 3.0f, 4.0f, 5.0f };
        SceneActorAsset head = new() { Id = SceneAsset.NewActorId(), Name = "Head", Parent = turretRoot.Id };
        turret.Actors.Add(head);
        SceneComponentAsset health = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Health, Game" };
        health.Fields["MaxHealth"] = PrefabValue("System.Single", 100);
        health.Fields["Aim"] = RefValue(head.Id);
        turretRoot.Components.Add(health);
        PrefabInstanceAsset barrelL = Nest(turret, head.Id, barrelGuid, "Barrel L");
        barrelL.Overrides.Add(PrefabOverride.SetField(barrelRoot.Id, gun.Id, "Damage", PrefabValue("System.Single", 7)));

        PrefabLibrary library = new();
        library.Add(barrelGuid, "Barrel", barrel);
        library.Add(turretGuid, "Turret", turret);
        SceneData built = PrefabFlatten.Build(turretGuid, library);
        List<JsonObject> actors = built.Actors;
        Check(actors.Count == 3 && actors[0]["name"]!.ToString() == "Turret" && actors[1]["name"]!.ToString() == "Head" && actors[2]["name"]!.ToString() == "Barrel L",
            "a prefab builds flattened, root first, nested prefabs included");
        Check((int)Num(actors[0]["parent"]!) == -1 && (int)Num(actors[1]["parent"]!) == 0 && (int)Num(actors[2]["parent"]!) == 1, "parents are indices of earlier actors");
        Check(Num(actors[0]["transform"]!["position"]![0]!) == 0.0f, "the built root sits at the origin");
        Check(RefOf(actors[0], 0, "Aim") == "#1" && RefOf(actors[2], 0, "Owner") == "#2", "references inside the prefab and its nested prefabs become indices");
        Check(Num(actors[2]["components"]![0]!["fields"]!["Damage"]!["value"]!) == 7.0f, "nested overrides are applied");

        PrefabAsset heavy = new() { Meta = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["tags"] = new JsonArray() }, Base = turretGuid };
        heavy.Overrides.Add(PrefabOverride.SetField(turretRoot.Id, health.Id, "MaxHealth", PrefabValue("System.Single", 200)));
        library.Add(heavy.Guid, "Heavy", heavy);
        SceneData variant = PrefabFlatten.Build(heavy.Guid, library);
        Check(variant.Actors.Count == 3 && Num(variant.Actors[0]["components"]![0]!["fields"]!["MaxHealth"]!["value"]) == 200.0f, "a variant builds with its base and its overrides");

        SceneAsset scene = new();
        SceneActorAsset instance = new() { Id = SceneAsset.NewActorId(), Name = "Turret (2)", HasTransform = true, Position = new[] { 9.0f, 0.0f, 0.0f } };
        PrefabLink link = new() { Guid = turretGuid };
        link.Overrides.Add(PrefabOverride.SetField(turretRoot.Id, health.Id, "MaxHealth", PrefabValue("System.Single", 150)));
        link.WriteTo(instance);
        SceneActorAsset watcher = new() { Id = SceneAsset.NewActorId(), Name = "Watcher" };
        SceneComponentAsset look = new() { Id = SceneAsset.NewComponentId(), Type = "Game.Look, Game" };
        look.Fields["At"] = RefValue(PrefabLink.MemberId(instance.Id, head.Id));
        watcher.Components.Add(look);
        scene.Actors.Add(instance);
        scene.Actors.Add(watcher);
        SceneData expanded = SceneData.FromAsset(scene, library);
        List<JsonObject> sceneActors = expanded.Actors;
        Check(sceneActors.Count == 4 && sceneActors[0]["name"]!.ToString() == "Turret (2)" && Num(sceneActors[0]["transform"]!["position"]![0]!) == 9.0f,
            "a scene instance becomes its actors; the root keeps the entry's name and transform");
        Check(Num(sceneActors[0]["components"]![0]!["fields"]!["MaxHealth"]!["value"]!) == 150.0f, "the instance's overrides are applied");
        Check(RefOf(sceneActors[3], 0, "At") == "#1" && RefOf(sceneActors[0], 0, "Aim") == "#1", "scene references to instance members and the members' own references map to indices");
        Check(sceneActors.All(a => a["prefab"] is null), "the built scene carries no prefab links");

        bool threw = false;
        try
        {
            SceneData.FromAsset(scene, null);
        }
        catch (InvalidDataException)
        {
            threw = true;
        }
        Check(threw, "a scene with instances can't build without its prefabs");

        threw = false;
        Nest(barrel, barrelRoot.Id, turretGuid);
        try
        {
            PrefabFlatten.Build(turretGuid, library);
        }
        catch (InvalidDataException e)
        {
            threw = e.Message.Contains("Cycle");
        }
        Check(threw, "a prefab in a loop fails its build");

        Check(PrefabFlatten.InstanceGuids(scene).SequenceEqual(new[] { turretGuid }), "a scene's prefabs are its instances' GUIDs");
    }

    private static void TestPrefabCycles()
    {
        PrefabGraph graph = new();
        graph.Set("A", new[] { "A" });
        Check(graph.Cycles().Count == 1 && graph.Cycles()[0].SequenceEqual(new[] { "A" }) && graph.CanContain("B", "B") is not null, "a prefab containing itself");

        graph.Clear();
        graph.Set("A", new[] { "B" });
        graph.Set("B", new[] { "A" });
        Check(graph.Cycles().Count == 1 && graph.InCycles().SetEquals(new[] { "A", "B" }) && PrefabGraph.LoopText(graph.LoopThrough("A")!) == "A -> B -> A", "a two-prefab loop");

        graph.Clear();
        graph.Set("A", new[] { "B" });
        graph.Set("B", new[] { "C" });
        Check(graph.Cycles().Count == 0 && graph.CanContain("C", "A") == "A already contains C", "closing a three-prefab loop is refused while authoring");
        graph.Set("C", new[] { "A" });
        Check(PrefabGraph.LoopText(graph.LoopThrough("A")!) == "A -> B -> C -> A" && graph.InCycles().Count == 3, "a three-prefab loop");

        graph.Clear();
        graph.Set("Turret", new[] { "Barrel" });
        graph.Set("Heavy", new[] { "Turret" });
        graph.Set("Elite", new[] { "Heavy" });
        Check(graph.CanContain("Turret", "Heavy") is { } reason && reason.Contains("already contains Turret"), "a base can't nest its variant");
        Check(graph.CanContain("Heavy", "Elite") is not null, "a variant can't nest a variant of itself");
        Check(graph.CanContain("Barrel", "Elite") is not null, "a nested prefab can't nest what contains it");
        Check(graph.CanContain("Heavy", "Barrel") is null, "a variant may nest its base's nested prefab again");

        graph.Clear();
        for (int i = 0; i < PrefabAsset.MaxDepth; i++)
            graph.Set($"P{i}", new[] { $"P{i + 1}" });
        Check(graph.Depth("P0") == PrefabAsset.MaxDepth && graph.Height($"P{PrefabAsset.MaxDepth}") == PrefabAsset.MaxDepth, "depth and height count edges");
        Check(graph.CanContain($"P{PrefabAsset.MaxDepth}", "Q") is { } deep && deep.Contains("levels deep") && graph.CanContain("Q", "P0") is not null, "a chain past the limit is refused");

        graph.Clear();
        graph.Set("A", new[] { "B", "C" });
        graph.Set("B", new[] { "D" });
        graph.Set("C", new[] { "D" });
        Check(graph.Cycles().Count == 0 && graph.CanContain("A", "D") is null && graph.LoopThrough("A") is null, "a diamond is not a loop");

        PrefabLibrary library = new();
        PrefabAsset a = PrefabWithRoot("A", out string aGuid, out SceneActorAsset aRoot);
        PrefabAsset b = PrefabWithRoot("B", out string bGuid, out SceneActorAsset bRoot);
        Nest(a, aRoot.Id, bGuid);
        PrefabInstanceAsset back = Nest(b, bRoot.Id, aGuid);
        library.Add(aGuid, "A", a);
        library.Add(bGuid, "B", b);
        PrefabResolved loop = PrefabResolver.Resolve(aGuid, library);
        Check(loop.Errors.Contains("Cycle: A -> B -> A") && loop.Actors.Count(x => x.Placeholder == PrefabPlaceholder.Cycle) == 1, "a resolve through a loop stops with a placeholder");
        PrefabGraph built = new();
        built.Set(aGuid, a);
        built.Set(bGuid, b);
        Check(built.InCycles().SetEquals(new[] { aGuid, bGuid }), "the graph is built from the prefabs' dependencies");

        back.Prefab = AssetMeta.NewGuid();
        PrefabResolved missing = PrefabResolver.Resolve(aGuid, library);
        Check(missing.Actors.Any(x => x.Placeholder == PrefabPlaceholder.Missing && x.Name.StartsWith("Missing prefab: ")) && missing.Errors.Count == 1, "a missing nested prefab becomes a placeholder");

        PrefabLibrary chain = new();
        string next = string.Empty;
        string first = string.Empty;
        for (int i = PrefabAsset.MaxDepth + 2; i >= 0; i--)
        {
            PrefabAsset link = PrefabWithRoot($"L{i}", out string guid, out SceneActorAsset root);
            if (next.Length > 0)
                Nest(link, root.Id, next);
            chain.Add(guid, $"L{i}", link);
            next = first = guid;
        }
        PrefabResolved tooDeep = PrefabResolver.Resolve(first, chain);
        Check(tooDeep.Actors.Count(x => x.Placeholder == PrefabPlaceholder.TooDeep) == 1 && tooDeep.Actors.Count == PrefabAsset.MaxDepth + 2, "a chain past the limit stops with a placeholder");

        PrefabLibrary diamond = new();
        PrefabAsset d = PrefabWithRoot("D", out string dGuid, out _);
        PrefabAsset left = PrefabWithRoot("B", out string leftGuid, out SceneActorAsset leftRoot);
        PrefabAsset right = PrefabWithRoot("C", out string rightGuid, out SceneActorAsset rightRoot);
        PrefabAsset top = PrefabWithRoot("A", out string topGuid, out SceneActorAsset topRoot);
        Nest(left, leftRoot.Id, dGuid);
        Nest(right, rightRoot.Id, dGuid);
        Nest(top, topRoot.Id, leftGuid);
        Nest(top, topRoot.Id, rightGuid);
        diamond.Add(dGuid, "D", d);
        diamond.Add(leftGuid, "B", left);
        diamond.Add(rightGuid, "C", right);
        diamond.Add(topGuid, "A", top);
        PrefabResolved both = PrefabResolver.Resolve(topGuid, diamond);
        Check(both.Errors.Count == 0 && both.Actors.Count == 5 && both.Actors.Count(x => x.Name == "D") == 2, "a diamond resolves both copies");
    }
}
