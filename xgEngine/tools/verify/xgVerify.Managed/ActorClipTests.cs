// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.

using System.Text.Json.Nodes;
using xg;
using xg.editor;

internal static partial class Program
{
    private static void TestActorClip()
    {
        string outside = SceneAsset.NewActorId(), top = AssetMeta.NewGuid(), inner = AssetMeta.NewGuid();
        SceneActorAsset crate = new() { Id = SceneAsset.NewActorId(), Name = "Crate \"A\"", Parent = outside, HasTransform = true, Position = new[] { 1.0f, 2.0f, 3.0f } };
        SceneActorAsset lid = new() { Id = SceneAsset.NewActorId(), Name = "Lid", Parent = crate.Id };
        SceneActorAsset lamp = new() { Id = SceneAsset.NewActorId(), Name = "Lamp", Group = inner };
        lid.Components.Add(new SceneComponentAsset { Id = SceneAsset.NewComponentId(), Type = "Game.Hinge, Game",
            Fields = new JsonObject { ["Target"] = new JsonObject { ["type"] = "xg.ActorRef", ["value"] = new JsonObject { ["$actorRef"] = crate.Id } } } });
        lamp.Extra[PrefabLink.Key] = new JsonObject { ["guid"] = AssetMeta.NewGuid(), ["overrides"] = new JsonArray() };
        ActorClip clip = new();
        clip.Roots.AddRange(new[] { crate.Id, top });
        clip.Content.Actors.AddRange(new[] { crate, lid, lamp });
        clip.Content.Groups.Add(new SceneGroupAsset { Id = inner, Name = "Inner", Parent = top });
        clip.Content.Groups.Add(new SceneGroupAsset { Id = top, Name = "Top", Note = "note" });
        TransformData world = TransformData.Identity;
        (world.PositionX, world.ScaleY) = (12.5f, 2.0f);
        clip.Worlds[crate.Id] = world;
        clip.Instances[lamp.Id] = new ActorClip.Instance(new() { ("aa", "bulb") }, new() { ("bb", "x/y") });

        string json = ActorClip.ToJSON(new[] { clip });
        List<string> errors = new();
        List<ActorClip>? read = ActorClip.FromJSON(json, errors);
        Check(read is [var same] && errors.Count == 0 && same.Content.SameAs(clip.Content) && same.Roots.SequenceEqual(clip.Roots), "clip JSON round trip");
        Check(read is [var posed] && posed.Worlds[crate.Id].PositionX == 12.5f && posed.Worlds[crate.Id].ScaleY == 2.0f && posed.Content.Find(crate.Id)!.Parent == outside,
            "clip keeps world poses and the parent that wasn't copied");
        Check(read is [var linked] && linked.Instances[lamp.Id].Members[0] == ("aa", "bulb") && linked.Instances[lamp.Id].Nested[0] == ("bb", "x/y"), "clip keeps prefab members");
        Check(ActorClip.FromJSON(json.Replace("\r\n", "\n"), errors) is { Count: 1 } && ActorClip.ToJSON(read!) == json, "clip JSON with other line ends, stable when written again");

        Check(ActorClip.FromJSON("hello", errors) is null && ActorClip.FromJSON(clip.Content.ToJSON(), errors) is null && ActorClip.FromJSON("", errors) is null
            && ActorClip.FromJSON("see \"xge.actors\"", errors) is null && errors.Count == 0, "other text isn't a clip and isn't an error");

        string Clip(string scene) => "{\"format\":\"xge.actors\",\"scenes\":[" + scene + "]}";
        bool Fails(string text)
        {
            List<string> why = new();
            return ActorClip.FromJSON(text, why) is null && why.Count > 0;
        }
        string a = new('a', 32), b = new('b', 32);
        Check(ActorClip.FromJSON(Clip($"{{\"actors\":[{{\"id\":\"{b}\",\"name\":\"B\",\"parent\":\"{a}\",\"components\":[{{\"type\":\"X\"}}]}},{{\"id\":\"{a}\",\"name\":\"A\"}}]}}"), errors) is [var hand]
            && hand.Roots.SequenceEqual(new[] { a }) && hand.Content.Actors[0].Id == a && hand.Content.Actors[1].Components[0].Id.Length == 16, "a hand-written clip needs only its actors");
        Check(Fails(json[..^20]) && Fails(Clip("")) && Fails(Clip("{}")), "cut off and empty clips are refused");
        Check(Fails(Clip($"{{\"actors\":[{{\"id\":\"{a}\"}},{{\"id\":\"{a}\"}}]}}")) && Fails(Clip("{\"actors\":[{\"id\":\"1\"}]}")), "duplicate and bad ids are refused");
        Check(Fails(Clip($"{{\"actors\":[{{\"id\":\"{a}\",\"parent\":\"{b}\"}},{{\"id\":\"{b}\",\"parent\":\"{a}\"}}]}}"))
            && Fails(Clip($"{{\"groups\":[{{\"id\":\"{a}\",\"parent\":\"{b}\"}},{{\"id\":\"{b}\",\"parent\":\"{a}\"}}]}}"))
            && Fails(Clip($"{{\"groups\":[{{\"id\":\"{a}\",\"owner\":\"{b}\"}}],\"actors\":[{{\"id\":\"{b}\",\"group\":\"{a}\"}}]}}")), "loops are refused");
        Check(Fails("{\"format\":\"xge.actors\",\"version\":99,\"scenes\":[]}"), "a newer version is refused");
    }
}
