using xg;
using xg.math;

namespace SampleGame
{
    // Sends its Nav Agent from one child of Route to the next, for ever. The agent finds the way: around walls and moving
    // carts, over Nav Links, and round the mud when that is cheaper. See Guard in Scenes/Navigation.
    [ComponentIcon("Move", Color = "#7FD1A8")]
    [ComponentDescription("Walks its Nav Agent along the children of Route during play.")]
    [RequireComponent(typeof(NavAgent))]
    public sealed class Patrol : Component, IComponentUpdate<Patrol>
    {
        [Tooltip("The actor whose children are the points (drag it here from the Hierarchy)")]
        public ComponentRef<Transform> Route = new();

        [NotchTags("s")]
        [Tooltip("How long it stays at each point")]
        public float Rest = 1.0f;

        private readonly List<ActorID> _points = new();
        private int _point = -1;
        private float _rested;

        public static void OnUpdate(Patrol component, float deltaTime) => component.Walk(deltaTime);

        private void Walk(float deltaTime)
        {
            if (GetComponent<NavAgent>() is not { } agent || agent.IsMoving)
                return;
            _rested += deltaTime;
            if (_point >= 0 && _rested < Rest)
                return;
            _rested = 0.0f;
            if (!FindPoints())
                return;
            _point = (_point + 1) % _points.Count;
            agent.MoveTo(Transform.Of(_points[_point]).Position);
        }

        private bool FindPoints()
        {
            _points.Clear();
            if (Route.Value is not { IsValid: true } parent)
                return false;
            ActorTree.GetChildren(parent.ActorID, _points);
            _points.RemoveAll(point => !Transform.Exists(point));
            return _points.Count > 0;
        }
    }
}
