using xg;
using xg.math;

namespace SampleGame
{
    // Makes a light burn like a fire: its strength goes up and down, and it moves a little, so the shadows around it
    // dance. LightData lives in a native pool, and ComponentData.Get gives it by reference, so writing to it changes the
    // light at once. See Campfire in Scenes/LightsAndShadows.
    [ComponentIcon("Light", Color = "#F09030")]
    [ComponentDescription("Makes its actor's light flicker during play. Sway moves the light, which makes the shadows dance.")]
    [RequireComponent(typeof(Transform))]
    [RequireComponent(typeof(Light))]
    public sealed class LightFlicker : Component, IComponentUpdate<LightFlicker>
    {
        [Tooltip("How much of the light's strength comes and goes: 0 is steady, 1 goes dark")]
        public float Amount = 0.35f;

        [Tooltip("How fast it flickers")]
        public float Speed = 1.0f;

        [NotchTags("m")]
        [Tooltip("How far the light moves from its place")]
        public float Sway = 0.06f;

        private float _intensity;
        private Vector3 _place;
        private bool _started;
        private float _time;

        public static void OnUpdate(LightFlicker component, float deltaTime)
        {
            if (component.Transform is not { } transform)
                return;
            ref LightData light = ref ComponentData.Get<LightData>(component.ActorID);
            if (!component._started)
            {
                component._started = true;
                component._intensity = light.Intensity;
                component._place = transform.LocalPosition;
            }
            component._time += deltaTime * component.Speed;
            float time = component._time;
            light.Intensity = component._intensity * (1.0f - component.Amount * (0.5f + 0.5f * Noise(time * 9.0f)));
            transform.LocalPosition = component._place + new Vector3(Noise(time * 5.0f), Noise(time * 6.0f + 20.0f), Noise(time * 4.0f + 40.0f)) * component.Sway;
        }

        private static float Noise(float t) => (MathF.Sin(t) + MathF.Sin(t * 2.3f + 1.0f) + MathF.Sin(t * 4.1f + 2.0f)) / 3.0f;
    }
}
