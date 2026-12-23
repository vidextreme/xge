// Copyright (c) 2026 John David Uy
// Licensed under the MIT License. See LICENSE for details.
//
// Added to a copy of SampleGame by run.sh. Prints what a running game restored and can do, one "PROBE" line per fact, so
// the same game built for CoreCLR and for NativeAOT can be compared. Lines must not depend on time or on the machine.

using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using xg;
using xg.math;

namespace PlayerProbe
{
    public enum Mood { Calm, Angry, Sleepy }

    public struct Inner
    {
        public int Count;
        public Vector3 Offset;
    }

    public sealed class Extra : ISerializedValue
    {
        public int Number;
        public JsonNode WriteJSON() => new JsonObject { ["n"] = Number };
        public void ReadJSON(JsonNode node) => Number = node["n"]!.GetValue<int>();
    }

    public class Rich : Component
    {
        public int Number = 1;
        public string Text = "x";
        public Mood Mood;
        public Inner Inner;
        public Extra? Extra;
        public FloatCurve Curve = new();
        [SerializeField] private float _hidden = 2.0f;
        [FormerlyNamed("OldName")] public float NewName;

        public void Fill()
        {
            Number = 5;
            Text = "hey";
            Mood = Mood.Angry;
            Inner = new Inner { Count = 3, Offset = new Vector3(1, 2, 3) };
            Extra = new Extra { Number = 9 };
            _hidden = 4.0f;
            NewName = 6.0f;
        }

        public override string ToString() => $"{Number} {Text} {Mood} {Inner.Count} {Inner.Offset.y} {Extra?.Number} {Curve is not null} {_hidden} {NewName}";
    }

    public struct Stock : IComponentData
    {
        public int Count;
        public float Weight;
    }

    public class Shop : ComponentDataSet<Stock>
    {
        public string Owner = string.Empty;
    }

    [RequireComponent(typeof(Rich))]
    public class Needy : Component
    {
    }

    // Named nowhere but in a string: exactly what a trimmer removes.
    public class OnlyByName : Component
    {
        public int Value = 7;
    }

    public class Note
    {
        public int Value { get; set; }
    }

    public static class Probe
    {
        private const int Frame = 20;
        // Fields the sample's components change every frame.
        private static readonly string[] _animated = ["Phase"];
        private static int _frames;

        [GameUpdate]
        private static void Update(float deltaTime)
        {
            if (++_frames != Frame)
                return;
            Scene();
            Features();
            Console.WriteLine("PROBE done");
            Console.WriteLine($"RUNTIME {(RuntimeFeature.IsDynamicCodeSupported ? "CoreCLR" : "NativeAOT")}");
        }

        private static void Scene()
        {
            List<ActorID> open = new();
            List<ActorID> children = new();
            List<string> lines = new();
            ActorTree.GetRoots(open);
            int actors = 0;
            while (open.Count > 0)
            {
                ActorID id = open[^1];
                open.RemoveAt(open.Count - 1);
                children.Clear();
                ActorTree.GetChildren(id, children);
                open.AddRange(children);
                actors++;
                if (!ActorRegistry.TryGet(id, out Actor? actor))
                    continue;
                foreach (object component in actor.Components)
                {
                    JsonObject fields = ReloadState.CaptureFields(component);
                    foreach (string name in _animated)
                        if (fields.ContainsKey(name))
                            fields[name] = "(changes)";
                    lines.Add($"PROBE actor {ActorTree.GetName(id)}: {component.GetType().FullName} {fields.ToJsonString()}");
                }
            }
            lines.Sort(StringComparer.Ordinal);
            lines.ForEach(Console.WriteLine);
            Console.WriteLine($"PROBE {actors} actors, {lines.Count} components");
            Fact("mesh renderer models", () => string.Join(",", Models().Order()));
            Fact("body masses", () => Masses().Sum());
        }

        private static List<ulong> Models()
        {
            List<ulong> models = new();
            foreach (MeshRendererData data in ComponentData.All<MeshRendererData>(out _))
                models.Add(data.Model.Guid.Lo);
            return models;
        }

        private static List<float> Masses()
        {
            List<float> masses = new();
            foreach (RigidBodyData data in ComponentData.All<RigidBodyData>(out _))
                masses.Add(data.Mass);
            return masses;
        }

        private static void Features()
        {
            Actor source = Actor.Create("probe");
            source.AddComponent<Rich>().Fill();
            Rich rich = source.GetComponent<Rich>()!;
            Fact("fields", () => ReloadState.CaptureFields(rich).ToJsonString());
            Fact("clone", () => source.Clone().GetComponent<Rich>());
            Fact("copy component", () => source.CopyComponent<Rich>(Actor.Create("copy")));
            Fact("prefab through JSON", () => Prefab.FromJSON(Prefab.Capture(source).ToJSON()).Spawn().GetComponent<Rich>());
            Fact("renamed field", () =>
            {
                Rich target = Actor.Create("renamed").AddComponent<Rich>();
                ReloadState.ApplyFields(target, new JsonObject { ["OldName"] = new JsonObject { ["type"] = "System.Single", ["value"] = 8.0f } });
                return target.NewName;
            });
            Fact("component data through JSON", () =>
            {
                Shop shop = Actor.Create("shop").AddComponent<Shop>();
                shop.Owner = "me";
                shop.Data1 = new Stock { Count = 12, Weight = 1.5f };
                Shop copy = Prefab.FromJSON(Prefab.Capture(shop.Actor!).ToJSON()).Spawn().GetComponent<Shop>()!;
                return $"{copy.Owner} {copy.Data1.Count} {copy.Data1.Weight}";
            });
            Fact("required component", () =>
            {
                Actor actor = Actor.Create("needy");
                actor.AddComponent<Needy>();
                return actor.GetComponent<Rich>() is not null;
            });
            Fact("component by name", () =>
            {
                Actor actor = Actor.Create("named");
                bool added = ActorTree.AddComponent(actor.ID, "PlayerProbe.OnlyByName, SampleGame.CoreCLR");
                List<object> components = new();
                ActorTree.GetComponents(actor.ID, components);
                return $"{added} {components.Count} {ReloadState.CaptureFields(components.Single()).ToJsonString()}";
            });
            Fact("send message", () =>
            {
                ScriptRuntime.SendMessage("Note", new Note { Value = 3 });
                return "sent";
            });
            Fact("read message", () => MessageCodec.Decode("Note", "{\"Value\":3}"u8.ToArray()));
            Fact("enum names", () => string.Join(",", Enum.GetNames<Mood>()) + " " + Enum.Parse<Mood>("Sleepy"));
            Fact("render feature types", () => string.Join(",", RenderFeatures.GetTypes().Select(t => t.Id).Order(StringComparer.Ordinal)));
            Fact("unknown component", () => ActorTree.AddComponent(Actor.Create("unknown").ID, "No.Such, SampleGame.CoreCLR"));
        }

        private static void Fact(string name, Func<object?> value)
        {
            string text;
            try
            {
                text = value()?.ToString() ?? "null";
            }
            catch (Exception e)
            {
                text = $"threw {e.GetType().Name}: {e.Message}";
            }
            Console.WriteLine($"PROBE {name}: {text}");
        }
    }
}
