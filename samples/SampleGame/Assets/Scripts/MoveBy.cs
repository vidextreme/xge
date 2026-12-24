using xg;
using xg.math;

namespace SampleGame
{
    // The Steps of the Choreo Graph sample. Open Choreo/GateShow.xcg by double-click, and Scenes/ChoreoGraph.xcs to see
    // it play. The graph decides which Steps run and when; the code here only does the work:
    // - MoveBy is a Step class: OnStart and OnUpdate, and End when it is done. It acts on the actor in its slot, which has
    //   to have a Transform because of Step<Transform>. Its public fields show in the Inspector of the node.
    // - Gate.Open is a function used as a Step ([Step] on an async method), Gate.IsOpen a [Condition] a Pick can ask.
    // - ShowSignal is the graph's [Signal] enum: MoveBy sends Halfway, and a node that shows it gets an extra way out.
    // - Preview = true lets a Step really run while the graph is previewed in edit mode.
    [Signal]
    public enum ShowSignal
    {
        Halfway,
    }

    [Step("Move By", Category = "Sample", Note = "Moves the slot's actor", Preview = true)]
    public sealed class MoveBy : Step<Transform>
    {
        [NotchTags("m")]
        public Vector3 Offset = new(0.0f, 1.0f, 0.0f);

        [NotchTags("s")]
        public float Duration = 1.0f;

        [LiveValue]
        public float Progress;

        private Transform? _transform;
        private Vector3 _from;
        private bool _halfway;

        protected override void OnStart(SlotRef<Transform> slot)
        {
            _transform = slot.Object;
            _from = _transform.LocalPosition;
            _halfway = false;
            Progress = 0.0f;
        }

        protected override void OnUpdate(float deltaTime)
        {
            Progress = Duration > 0.0f ? MathF.Min(ElapsedTime / Duration, 1.0f) : 1.0f;
            float eased = Progress * Progress * (3.0f - 2.0f * Progress);
            if (_transform is not null)
                _transform.LocalPosition = new Vector3(_from.x + Offset.x * eased, _from.y + Offset.y * eased, _from.z + Offset.z * eased);
            if (!_halfway && Progress >= 0.5f)
            {
                _halfway = true;
                Choreo.SendSignal(ShowSignal.Halfway);
            }
            if (Progress >= 1.0f)
                End();
        }
    }
}
