using xg;

namespace SampleGame
{
    // OnUpdate example. A class component implements IComponentUpdate<T> and a static OnUpdate(component, deltaTime);
    // the engine calls it once per frame for every instance, during play only. Public fields (or [SerializeField] ones)
    // show in the Inspector and are saved with the scene; [Tooltip] and [NotchTags] decorate them.
    // [RequireComponent] adds a Transform when the component is added. See "Spinning Cube" in Scenes/Showcase.
    [ComponentIcon("Rotate")]
    [ComponentDescription("Spins its actor around its own Y axis during play. Speed is in degrees per second; negative turns the other way.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Spinner : Component, IComponentUpdate<Spinner>
    {
        [NotchTags("deg/s")]
        [Tooltip("Degrees per second around the local Y axis")]
        public float Speed = 45.0f;

        public static void OnUpdate(Spinner component, float deltaTime)
        {
            if (component.Transform is Transform transform)
                transform.LocalRotation = SampleMath.TurnY(transform.LocalRotation, component.Speed * deltaTime);
        }
    }
}
