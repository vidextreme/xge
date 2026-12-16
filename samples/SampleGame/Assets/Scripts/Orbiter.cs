using xg;
using xg.math;

namespace SampleGame
{
    // Orbits its actor around its parent: the position is local, so a child orbits wherever the parent goes (the Moon
    // orbits the Planet, which orbits the Sun). Also shows the Inspector extensions game code can use:
    // - [InspectorButton] on a parameterless method draws a button that calls it, in edit and play mode. The attribute
    //   is metadata only and is compiled out of player builds.
    // - [Angle] on Phase picks the custom drawer in Editor/AngleDrawer.cs.
    // - Editor/OrbiterPreview.cs adds a card under this component (IComponentPreview). Game code never references it.
    // - IDrawGizmos draws its orbit in the Scene view (OnDrawGizmos below); a player build never calls it.
    // - Face is a ComponentRef<Transform>: drag an actor from the Hierarchy onto the field, and the orbiter turns
    //   to face it (around the vertical axis) while it moves.
    [ComponentIcon("Globe", Color = "#4FA3E0")]
    [ComponentDescription("Moves its actor on a circle around its parent during play. Radius and Height are in the parent's space; Speed is in degrees per second.")]
    [RequireComponent(typeof(Transform))]
    public sealed class Orbiter : Component, IComponentUpdate<Orbiter>, IDrawGizmos
    {
        [NotchTags("m")]
        [Tooltip("Distance from the parent")]
        public float Radius = 3.0f;

        [NotchTags("m")]
        [Tooltip("Height above the parent")]
        public float Height = 0.0f;

        [NotchTags("deg/s")]
        [Tooltip("Degrees per second; negative orbits the other way")]
        public float Speed = 30.0f;

        [Angle]
        [Tooltip("Current angle on the orbit")]
        public float Phase = 0.0f;

        [Tooltip("Optional: the actor this one keeps facing (drag one here from the Hierarchy)")]
        public ComponentRef<Transform> Face = new();

        public Vector3 OrbitPosition
        {
            get
            {
                float radians = Phase * MathF.PI / 180.0f;
                return new Vector3(MathF.Cos(radians) * Radius, Height, MathF.Sin(radians) * Radius);
            }
        }

        public static void OnUpdate(Orbiter component, float deltaTime)
        {
            component.Phase = SampleMath.Wrap360(component.Phase + component.Speed * deltaTime);
            component.SnapToOrbit();
        }

        // The orbit circle in the parent's space, brighter when selected, with a spoke to the actor's place on it.
        public void OnDrawGizmos(in GizmoContext context)
        {
            if (ActorTree.GetParent(context.Actor) is not ActorID parent || !Transform.Exists(parent))
                return;
            using (Gizmos.Local(Transform.Of(parent).World))
            {
                Vector3 center = new(0.0f, Height, 0.0f);
                Gizmos.Color = new Color(0.08f, 0.37f, 0.75f, context.IsSelected ? 1.0f : 0.35f);
                Gizmos.DrawWireCircle(center, new Vector3(0.0f, 1.0f, 0.0f), Radius, 64);
                if (context.IsSelected)
                    Gizmos.DrawLine(center, OrbitPosition);
            }
        }

        // Back to the start of the orbit.
        [InspectorButton(Tooltip = "Set the phase to 0 and move the actor there")]
        private void ResetPhase()
        {
            Phase = 0.0f;
            SnapToOrbit();
        }

        // Orbit the other way.
        [InspectorButton(Tooltip = "Flip the sign of Speed")]
        private void Reverse() => Speed = -Speed;

        // Puts the actor where Phase says, which is handy in edit mode, where OnUpdate doesn't run.
        [InspectorButton("Snap to Orbit", Tooltip = "Move the actor to its place on the orbit now")]
        public void SnapToOrbit()
        {
            if (Transform is not Transform transform)
                return;
            transform.LocalPosition = OrbitPosition;
            if (Face.Value is Transform target && target.IsValid)
            {
                Vector3 to = target.Position - transform.Position;
                if (MathF.Abs(to.x) + MathF.Abs(to.z) > 1e-4f)
                    transform.Rotation = Transform.FromEuler(new Vector3(0.0f, MathF.Atan2(to.x, to.z) * 180.0f / MathF.PI, 0.0f));
            }
        }
    }
}
