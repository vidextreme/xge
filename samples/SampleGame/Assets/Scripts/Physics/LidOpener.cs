using xg;

namespace SampleGame
{
    // Opens and closes the Lid of the Chest archetype by driving its Hinge Jointer's motor. The chest needs no RigidBody:
    // its bodies, colliders and joints are authored on its elements in the Archetype Editor. See Chest in Scenes/Physics.
    [RequireComponent(typeof(ArchetypeDriver))]
    public sealed class LidOpener : Component, IComponentFixedUpdate<LidOpener>
    {
        public string Element = "Lid";
        public float OpenAngle = 100.0f;
        // Seconds between opening and closing.
        public float Interval = 2.0f;

        private float _wait;
        private bool _open;

        public static void OnFixedUpdate(LidOpener self, float fixedDeltaTime)
        {
            self._wait += fixedDeltaTime;
            if (self._wait < self.Interval)
                return;
            self._wait = 0.0f;
            self._open = !self._open;
            if (self.GetComponent<ArchetypeDriver>()?.SetMotor(self.Element, PhysicsMotorMode.Position, self._open ? self.OpenAngle : 0.0f) != true)
                Debug.LogWarning($"[Project] {self.Element} has no Hinge or Slider Jointer to drive");
        }
    }
}
