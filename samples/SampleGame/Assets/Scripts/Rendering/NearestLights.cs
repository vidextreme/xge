using xg;
using xg.math;

namespace SampleGame
{
    // A view is lit by the first 8 lights of the scene. This keeps the ones that matter on: every sun, and the point and
    // spot lights closest to the ball (to the main camera when there is no ball), Count in all.
    [ComponentIcon("Light", Color = "#F0D03C")]
    [ComponentDescription("Keeps the lights closest to the ball on and the others off, for scenes with more lights than a view can use.")]
    public sealed class NearestLights : Component, IComponentUpdate<NearestLights>
    {
        [Tooltip("How many lights are on at once, suns included")]
        public int Count = 8;

        [NotchTags("s")]
        [Tooltip("How often it looks for closer ones")]
        public float Interval = 0.2f;

        private readonly List<(float Distance, ActorID Actor)> _near = new();
        private float _wait;

        public static void OnUpdate(NearestLights self, float deltaTime)
        {
            if ((self._wait -= deltaTime) > 0.0f)
                return;
            self._wait = self.Interval;
            self.Choose();
        }

        private void Choose()
        {
            ActorID eye = StickyBall.Current?.ActorID ?? Camera.Main;
            if (!Transform.Exists(eye))
                return;
            Vector3 center = Transform.Of(eye).Position;
            _near.Clear();
            Span<LightData> lights = ComponentData.AllActive<LightData>(out ReadOnlySpan<ActorID> owners);
            int left = Count;
            for (int i = 0; i < lights.Length; i++)
            {
                if (lights[i].Type == LightType.Directional)
                    left--;
                else if (lights[i].Type != LightType.Ambient && Transform.Exists(owners[i]))
                    _near.Add(((Transform.Of(owners[i]).Position - center).Length(), owners[i]));
            }
            _near.Sort((a, b) => a.Distance.CompareTo(b.Distance));
            for (int i = 0; i < _near.Count; i++)
            {
                ref LightData light = ref ComponentData.Get<LightData>(_near[i].Actor);
                light.Flags = i < left ? light.Flags & ~LightFlags.Disabled : light.Flags | LightFlags.Disabled;
            }
        }
    }
}
