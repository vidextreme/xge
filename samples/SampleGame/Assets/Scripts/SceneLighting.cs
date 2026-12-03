using xg;
using xg.math;

namespace SampleGame
{
    // The showcase's lighting, set up from code when the scripts load: a sun that casts shadows, a warm and a cool
    // point light by the Mesh Renderers and the scene environment (sky colour, ambient light, a light fog). Both the Scene
    // and the Game panel are lit by them. The actors belong to no scene, so saving Showcase.xcs never stores them, and
    // they go away when the scripts unload (a hot reload makes them again).
    public static class SceneLighting
    {
        private static readonly List<Actor> _actors = new();

        [GameInit]
        public static void Init()
        {
            Light sun = AddLight("Sunlight", LightType.Directional, new Color(1.0f, 0.94f, 0.82f), 1.1f, 0.0f, new Vector3(0.0f, 10.0f, 0.0f), new Vector3(48.0f, -35.0f, 0.0f));
            sun.CastShadows = true;
            AddLight("Warm Light", LightType.Point, new Color(1.0f, 0.55f, 0.25f), 3.0f, 6.0f, new Vector3(-3.0f, 1.5f, -2.0f), default);
            AddLight("Cool Light", LightType.Point, new Color(0.3f, 0.55f, 1.0f), 3.0f, 6.0f, new Vector3(3.0f, 1.5f, -2.0f), default);

            Actor environmentActor = Track(Actor.Create("Environment"));
            SceneEnvironment environment = environmentActor.AddComponent<SceneEnvironment>();
            environment.Sun = sun;
            environment.Ambient = new Color(0.55f, 0.62f, 0.75f, 1.0f);
            environment.AmbientIntensity = 0.3f;
            environment.SkyColor = new Color(0.42f, 0.56f, 0.74f, 1.0f);
            environment.Fog = true;
            environment.FogColor = new Color(0.62f, 0.7f, 0.8f, 1.0f);
            environment.FogStart = 15.0f;
            environment.FogDensity = 0.03f;
            Debug.Log($"[Project] SampleGame lighting: {_actors.Count} actors");
        }

        [GameShutdown]
        public static void Shutdown()
        {
            foreach (Actor actor in _actors)
                actor.Destroy();
            _actors.Clear();
        }

        private static Light AddLight(string name, LightType type, Color color, float intensity, float range, Vector3 position, Vector3 euler)
        {
            Actor actor = Track(Actor.Create(name));
            Transform transform = actor.AddTransform();
            transform.LocalPosition = position;
            transform.LocalRotation = Transform.FromEuler(euler);
            Light light = actor.AddComponent<Light>();
            light.Type = type;
            light.Color = color;
            light.Intensity = intensity;
            if (range > 0.0f)
                light.Range = range;
            return light;
        }

        private static Actor Track(Actor actor)
        {
            _actors.Add(actor);
            return actor;
        }
    }
}
