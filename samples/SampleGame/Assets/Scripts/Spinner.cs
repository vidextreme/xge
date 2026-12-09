using xg;
using xg.math;

namespace SampleGame
{
    // OnUpdate example. A class component implements IComponentUpdate<T> and a static OnUpdate(component, deltaTime);
    // the engine calls it once per frame for every instance, during play only. Public fields (or [SerializeField] ones)
    // show in the Inspector and are saved with the scene; [Tooltip] and [NotchTags] decorate them.
    // [RequireComponent] adds a Transform when the component is added. A FloatCurve field gets the curve editor in the
    // Inspector and is saved with the scene too. See "Spinning Cube" in Scenes/Showcase.
    [ComponentIcon("Rotate")]
    [ComponentDescription("Spins its actor around its own Y axis during play. Speed is in degrees per second; negative turns the other way.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Spinner : Component, IComponentUpdate<Spinner>
    {
        [NotchTags("deg/s")]
        [Tooltip("Degrees per second around the local Y axis")]
        public float Speed = 45.0f;

        [Tooltip("Multiplies Speed over time (seconds); the curve loops")]
        public FloatCurve SpeedCurve = Pulse();

        private float _time;

        public static void OnUpdate(Spinner component, float deltaTime)
        {
            component._time += deltaTime;
            float scale = component.SpeedCurve?.Evaluate(component._time) ?? 1.0f;
            if (component.Transform is Transform transform)
                transform.LocalRotation = SampleMath.TurnY(transform.LocalRotation, component.Speed * scale * deltaTime);
        }

        private static FloatCurve Pulse()
        {
            FloatCurve curve = new(new CurveKey(0.0f, 1.0f), new CurveKey(1.0f, 2.0f), new CurveKey(2.0f, 1.0f)) { postWrap = CurveWrapMode.Loop };
            curve.SmoothTangents();
            return curve;
        }
    }
}
